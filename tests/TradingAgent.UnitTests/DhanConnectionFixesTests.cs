using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using NSubstitute.ExceptionExtensions;
using TradingAgent.DhanClient;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Host.Workers;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class DhanConnectionFixesTests
{
    [Theory]
    [InlineData(2026, 12, 26, 10, 0, 1, 120, false)] // Saturday (off-market) -> never trigger watchdog
    [InlineData(2026, 12, 28, 8, 50, 1, 120, false)] // Monday pre-market -> do not trigger watchdog
    [InlineData(2026, 12, 28, 16, 0, 1, 120, false)] // Monday post-market -> do not trigger watchdog
    [InlineData(2026, 12, 28, 10, 0, 0, 120, false)] // Live hours, zero subscriptions -> do not trigger watchdog
    [InlineData(2026, 12, 28, 10, 0, 2, 10, false)]  // Live hours, fresh tick -> do not trigger watchdog
    [InlineData(2026, 12, 28, 10, 0, 2, 45, true)]   // Live hours, subscribed, stale > 30s -> trigger reconnect
    public void ShouldEnforceTickWatchdog_OnlyTriggersDuringLiveMarketHoursWhenSubscribedAndStale(
        int year, int month, int day, int istHour, int istMinute, int subCount, int secondsSinceTick, bool expected)
    {
        var nowUtc = IstTime.ToUtc(new DateTime(year, month, day, istHour, istMinute, 0));
        var lastTickUtc = nowUtc.AddSeconds(-secondsSinceTick);

        var result = DhanMarketFeedWorker.ShouldEnforceTickWatchdog(
            nowUtc, subCount, lastTickUtc, TimeSpan.FromSeconds(30));

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData((short)805, DisconnectAction.LongBackoff)]
    [InlineData((short)806, DisconnectAction.StopReconnecting)]
    [InlineData((short)807, DisconnectAction.StopReconnecting)]
    [InlineData((short)808, DisconnectAction.StopReconnecting)]
    [InlineData((short)809, DisconnectAction.StopReconnecting)]
    [InlineData((short)810, DisconnectAction.StopReconnecting)]
    [InlineData((short)800, DisconnectAction.RetryWithBackoff)]
    public void ClassifyDisconnectCode_HandlesFatalAndRateLimitCodesProperly(short code, DisconnectAction expected)
    {
        var (action, reason) = DhanMarketFeedWorker.ClassifyDisconnectCode(code);
        Assert.Equal(expected, action);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Theory]
    [InlineData(15, 16)]
    [InlineData(17, 18)]
    [InlineData(21, 22)]
    public void GetUnsubscribeRequestCode_MapsSubscriptionModeAccurately(int subCode, int expectedUnsubCode)
    {
        Assert.Equal(expectedUnsubCode, DhanMarketFeedWorker.GetUnsubscribeRequestCode(subCode));
    }

    [Fact]
    public void BuildIntradayChartPayload_UsesStringOiAndIsoDateRange()
    {
        var fromUtc = IstTime.ToUtc(new DateTime(2026, 12, 21, 9, 15, 0));
        var toUtc = IstTime.ToUtc(new DateTime(2026, 12, 26, 14, 0, 0));

        var payload = DhanRestClient.BuildIntradayChartPayload("35001", "NSE_FNO", "FUTIDX", 5, fromUtc, toUtc);
        var json = JsonSerializer.Serialize(payload);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal("35001", root.GetProperty("securityId").GetString());
        Assert.Equal("NSE_FNO", root.GetProperty("exchangeSegment").GetString());
        Assert.Equal("FUTIDX", root.GetProperty("instrument").GetString());
        Assert.Equal("5", root.GetProperty("interval").GetString());
        Assert.Equal(JsonValueKind.String, root.GetProperty("oi").ValueKind);
        Assert.Equal("false", root.GetProperty("oi").GetString());
        Assert.Equal("2026-12-21", root.GetProperty("fromDate").GetString());
        Assert.Equal("2026-12-27", root.GetProperty("toDate").GetString());
    }

    [Fact]
    public async Task DhanRestClient_IncludesDhanErrorBodyInException()
    {
        const string errorJson = """{"errorType":"Invalid_Authentication","errorCode":"DH-901","errorMessage":"Token expired"}""";
        using var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(errorJson, Encoding.UTF8, "application/json")
        });
        using var http = new HttpClient(handler);
        using var limiters = new DhanRateLimiters(Options.Create(new DhanOptions()));
        var client = new DhanRestClient(
            http,
            http,
            limiters,
            Options.Create(new DhanOptions { ClientId = "123", AccessToken = "bad" }),
            SystemClock.Instance,
            NullLogger<DhanRestClient>.Instance);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => client.GetFundLimitAsync());
        Assert.Contains("DH-901", ex.Message);
        Assert.Contains("Token expired", ex.Message);
    }

    [Fact]
    public async Task MarketScheduleWorker_SubscribesFuturesWithCode21AndSpotIndexWithCode15_EvenIfWarmupFails()
    {
        var today = new DateOnly(2026, 12, 26);
        var fut = new ScripInstrument("35001", "NSE", "D", "FUTIDX", "NIFTY", "NIFTY-Dec2026-FUT", "NIFTY", new DateOnly(2026, 12, 31), null, null, 65, 0.05m);

        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.GetCurrentMonthFuture("NIFTY", today).Returns(fut);

        var rest = Substitute.For<IDhanRestClient>();
        rest.GetIntradayHistoricalAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<int>(), Arg.Any<DateTime>(), Arg.Any<DateTime>(), Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("DH-905 chart error"));

        var subs = Substitute.For<IMarketFeedSubscriptionManager>();
        var worker = CreateMarketScheduleWorker(scripMaster, rest, subs);

        var ok = await worker.RunScripMasterAndWarmupAsync(today, CancellationToken.None);

        Assert.True(ok);
        await subs.Received(1).SubscribeAsync(
            Arg.Is<IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)>>(c =>
                c.Count == 1 && c.First().Segment == DhanExchangeSegment.NseFno && c.First().SecurityId == "35001"),
            requestCode: 21,
            Arg.Any<CancellationToken>());
        await subs.Received(1).SubscribeAsync(
            Arg.Is<IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)>>(c =>
                c.Count == 1 && c.First().Segment == DhanExchangeSegment.IdxI && c.First().SecurityId == "13"),
            requestCode: 15,
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MarketScheduleWorker_ReturnsFalseWhenScripSyncFails_EnablingStartupRetry()
    {
        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.SyncAsync(Arg.Any<CancellationToken>())
            .ThrowsAsync(new HttpRequestException("transient network error"));

        var subs = Substitute.For<IMarketFeedSubscriptionManager>();
        var worker = CreateMarketScheduleWorker(scripMaster, Substitute.For<IDhanRestClient>(), subs);

        var ok = await worker.RunScripMasterAndWarmupAsync(new DateOnly(2026, 12, 26), CancellationToken.None);

        Assert.False(ok);
        await subs.DidNotReceive().SubscribeAsync(Arg.Any<IReadOnlyCollection<(DhanExchangeSegment, string)>>(), Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    private static MarketScheduleWorker CreateMarketScheduleWorker(
        IDhanScripMasterService scripMaster,
        IDhanRestClient rest,
        IMarketFeedSubscriptionManager subs) =>
        new(
            scripMaster,
            rest,
            subs,
            Substitute.For<ICandleFeed>(),
            Substitute.For<IOptionChainSnapshotStore>(),
            Substitute.For<IVixProvider>(),
            Substitute.For<IPositionMonitor>(),
            Substitute.For<ITelegramHitlService>(),
            Options.Create(new TradingOptions { PrimaryUnderlying = "NIFTY", PrimarySpotSecurityId = "13" }),
            Options.Create(new DhanOptions { ClientId = "123", AccessToken = "tok" }),
            SystemClock.Instance,
            NullLogger<MarketScheduleWorker>.Instance);

    [Fact]
    public void ParseChartArrays_ParsesScientificNotationTimestamps()
    {
        const string json = """
            {
              "open": [25800.0, 25665.0],
              "high": [25810.0, 25680.0],
              "low": [25639.6, 25650.0],
              "close": [25665.0, 25670.5],
              "volume": [219180.0, 12000.0],
              "timestamp": [1.7978247E9, 1.797825E9]
            }
            """;
        using var doc = JsonDocument.Parse(json);

        var candles = DhanRestClient.ParseChartArrays(doc.RootElement, "58875", CandleTimeframe.FiveMinutes);

        Assert.Equal(2, candles.Count);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797824700).UtcDateTime, candles[0].OpenTimeUtc);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797825000).UtcDateTime, candles[1].OpenTimeUtc);
        Assert.Equal(25665.0m, candles[0].Close);
        Assert.Equal(219180L, candles[0].Volume);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
