using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
using TradingAgent.Host.Services;
using TradingAgent.MarketData.Universal;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class NseMcpClientTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public List<string> SessionHeadersSent { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            if (request.Headers.TryGetValues("Mcp-Session-Id", out var vals))
            {
                SessionHeadersSent.Add(vals.First());
            }
            return Task.FromResult(handler(request));
        }
    }

    private static IClock FixedClock()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(new DateTime(2026, 12, 29, 6, 0, 0, DateTimeKind.Utc));
        return clock;
    }

    [Fact]
    public void ExtractJsonFromPossibleSse_ParsesBothJsonAndEventStream()
    {
        var plain = """{"jsonrpc":"2.0","id":1,"result":{"tools":[]}}""";
        Assert.Equal(plain, NseMcpClient.ExtractJsonFromPossibleSse(plain));

        var sse = """
            event: message
            data: {"jsonrpc":"2.0","id":2,"result":{"ok":true}}

            """;
        Assert.Equal("""{"jsonrpc":"2.0","id":2,"result":{"ok":true}}""", NseMcpClient.ExtractJsonFromPossibleSse(sse));
    }

    [Fact]
    public async Task ListToolsAsync_HandlesSseAndPropagatesMcpSessionId()
    {
        var handler = new StubHttpHandler(req =>
        {
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            if (body.Contains("\"initialize\""))
            {
                var initRes = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-03-26"}}""", Encoding.UTF8, "application/json")
                };
                initRes.Headers.Add("Mcp-Session-Id", "sess-abc-123");
                return initRes;
            }

            var ssePayload = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":2,\"result\":{\"tools\":[{\"name\":\"get_stock_history\",\"description\":\"Daily OHLCV\",\"inputSchema\":{\"type\":\"object\"}}]}}\n\n";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(ssePayload, Encoding.UTF8, "text/event-stream")
            };
        });

        var client = new NseMcpClient(
            new HttpClient(handler),
            Options.Create(new NseMcpOptions { Enabled = true, MinRequestIntervalMs = 0 }),
            FixedClock(),
            NullLogger<NseMcpClient>.Instance);

        var tools = await client.ListToolsAsync("bhavcopy");
        var tool = Assert.Single(tools);
        Assert.Equal("get_stock_history", tool.Name);
        Assert.Equal("bhavcopy", tool.Server);
        Assert.Contains("sess-abc-123", handler.SessionHeadersSent);
    }

    [Fact]
    public async Task GetStockHistoryAndBreadth_ParsesNormalizedRecords()
    {
        var handler = new StubHttpHandler(req =>
        {
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            string innerJson;
            if (body.Contains("\"initialize\""))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"jsonrpc":"2.0","id":1,"result":{}}""", Encoding.UTF8, "application/json")
                };
            }
            if (body.Contains("get_stock_history"))
            {
                innerJson = """[{"symbol":"RELIANCE","date":"2026-12-26","open":1300,"high":1325,"low":1295,"close":1318.5,"volume":8450000},{"symbol":"RELIANCE","date":"2026-12-24","open":1290,"high":1305,"low":1285,"close":1301.0,"volume":7120000}]""";
            }
            else if (body.Contains("get_market_breadth"))
            {
                innerJson = """{"date":"2026-12-26","advances":1820,"declines":910,"unchanged":120,"adRatio":2.0}""";
            }
            else
            {
                innerJson = "{}";
            }

            var rpc = System.Text.Json.JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 2,
                result = new { content = new[] { new { type = "text", text = innerJson } } }
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(rpc, Encoding.UTF8, "application/json")
            };
        });

        var client = new NseMcpClient(
            new HttpClient(handler),
            Options.Create(new NseMcpOptions { Enabled = true, MinRequestIntervalMs = 0, CacheTtlSeconds = 0 }),
            FixedClock(),
            NullLogger<NseMcpClient>.Instance);

        var candles = await client.GetStockHistoryAsync("RELIANCE", 30, new DateOnly(2026, 12, 26));
        Assert.Equal(2, candles.Count);
        Assert.Equal("NSE_MCP_BHAVCOPY", candles[0].Provider);
        Assert.Equal(1301.0m, candles[0].Close);
        Assert.Equal(1318.5m, candles[1].Close);

        var breadth = await client.GetMarketBreadthAsync(new DateOnly(2026, 12, 26));
        Assert.NotNull(breadth);
        Assert.Equal(1820, breadth!.Advancers);
        Assert.Equal(910, breadth.Decliners);
        Assert.Equal(2.0m, breadth.AdvanceDeclineRatio);
    }

    [Fact]
    public async Task DhanScannerDataAccessor_FallsBackToNseMcpWhenDhanUnconfigured()
    {
        var nseMcp = Substitute.For<INseMcpClient>();
        nseMcp.IsEnabled.Returns(true);

        var now = new DateTimeOffset(2026, 12, 29, 6, 0, 0, TimeSpan.Zero);
        nseMcp.GetBulkQuotesAsync(Arg.Any<IReadOnlyCollection<string>>(), Arg.Any<CancellationToken>())
            .Returns([
                new NormalizedQuote("TCS", "TCS", "NSE", 4120m, 4100m, 4140m, 4090m, 4080m, 1_500_000, null, null, null, null, null, now, now, "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid)
            ]);
        nseMcp.GetStockHistoryAsync("TCS", 60, Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns([
                new NormalizedCandle("TCS", "TCS", "1d", now.AddDays(-1), now, 4080m, 4130m, 4070m, 4120m, 1_500_000, "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid)
            ]);

        var accessor = new DhanScannerDataAccessor(
            Substitute.For<IDhanRestClient>(),
            Substitute.For<IDhanScripMasterService>(),
            Substitute.For<ICandleFeed>(),
            Substitute.For<IOptionChainSnapshotStore>(),
            Substitute.For<IVixProvider>(),
            Substitute.For<IRedisStateService>(),
            Substitute.For<IFundamentalsProvider>(),
            Substitute.For<IFiiDiiProvider>(),
            Substitute.For<IUniversalRepository>(),
            Options.Create(new TradingOptions()),
            Options.Create(new DhanOptions { ClientId = "", AccessToken = "" }),
            Options.Create(new UniversalEngineOptions { DefaultEquityUniverse = ["TCS"] }),
            FixedClock(),
            nseMcp,
            Options.Create(new NseMcpOptions { Enabled = true, UseAsFallbackForDhan = true }));

        var quotes = await accessor.GetEquityQuotesAsync();
        Assert.Single(quotes);
        Assert.Equal("NSE_MCP_BHAVCOPY", quotes[0].Provider);

        var daily = await accessor.GetHistoricalCandlesAsync("TCS", "1d", 60);
        Assert.Single(daily);
        Assert.Equal(4120m, daily[0].Close);
    }
}
