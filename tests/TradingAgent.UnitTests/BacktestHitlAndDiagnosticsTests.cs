using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
using TradingAgent.Execution;
using TradingAgent.MarketData;
using TradingAgent.MarketData.Universal;
using TradingAgent.Scanners;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class BacktestHitlAndDiagnosticsTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 29, 6, 0, 0, DateTimeKind.Utc);

    private static IClock FixedClock()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(FixedUtc);
        return clock;
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }

    [Fact]
    public async Task NseMcpClient_GetIndexHistoryAsync_MapsNiftyAndParsesDailyCandles()
    {
        Assert.Equal("NIFTY 50", NseMcpClient.MapNseIndexName("NIFTY"));
        Assert.Equal("NIFTY BANK", NseMcpClient.MapNseIndexName("BANKNIFTY"));
        Assert.Equal("INDIA VIX", NseMcpClient.MapNseIndexName("INDIAVIX"));

        var handler = new StubHttpHandler(req =>
        {
            var body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            if (body.Contains("\"initialize\""))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2025-03-26"}}""", Encoding.UTF8, "application/json")
                };
            }

            Assert.Contains("get_index_history", body);
            Assert.Contains("NIFTY 50", body);

            var payload = """
                {"jsonrpc":"2.0","id":2,"result":{"content":[{"type":"text","text":"{\"history\":[{\"date\":\"2026-12-26\",\"open\":24100,\"high\":24250,\"low\":24050,\"close\":24200,\"volume\":0},{\"date\":\"2026-12-29\",\"open\":24210,\"high\":24320,\"low\":24180,\"close\":24300,\"volume\":0}]}"}]}}
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            };
        });

        var client = new NseMcpClient(
            new HttpClient(handler),
            Options.Create(new NseMcpOptions { Enabled = true, MinRequestIntervalMs = 0 }),
            FixedClock(),
            NullLogger<NseMcpClient>.Instance);

        var candles = await client.GetIndexHistoryAsync("NIFTY", 30, new DateOnly(2026, 12, 29));

        Assert.Equal(2, candles.Count);
        Assert.All(candles, c => Assert.Equal("NSE_MCP_BHAVCOPY", c.Provider));
        Assert.Equal(24200m, candles[0].Close);
        Assert.Equal(24300m, candles[1].Close);
    }

    [Fact]
    public async Task DhanVixProvider_FallsBackToNseMcpHistoryWhenDhanFails()
    {
        var dhan = Substitute.For<IDhanRestClient>();
        dhan.GetDailyHistoricalAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>(),
                Arg.Any<DateOnly>(), Arg.Any<DateOnly>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns<IReadOnlyList<Candle>>(_ => throw new HttpRequestException("401 Unauthorized"));

        var mcp = Substitute.For<INseMcpClient>();
        mcp.IsEnabled.Returns(true);
        var vixBars = new List<NormalizedCandle>();
        var baseDate = new DateTimeOffset(2026, 12, 18, 3, 45, 0, TimeSpan.Zero);
        decimal[] closes = [12.0m, 12.5m, 13.0m, 13.2m, 13.8m, 14.5m];
        for (var i = 0; i < closes.Length; i++)
        {
            vixBars.Add(new NormalizedCandle("INDIAVIX", "INDIA VIX", "1d", baseDate.AddDays(i), baseDate.AddDays(i).AddHours(6),
                closes[i], closes[i] + 0.2m, closes[i] - 0.2m, closes[i], 0, "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid));
        }
        mcp.GetIndexHistoryAsync("INDIA VIX", 20, Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>()).Returns(vixBars);

        var provider = new DhanVixProvider(
            dhan,
            Options.Create(new TradingOptions()),
            Options.Create(new StrategyOptions()),
            FixedClock(),
            NullLogger<DhanVixProvider>.Instance,
            mcp);

        await provider.RefreshAsync();

        Assert.Equal(14.5m, provider.CurrentVix);
        Assert.Equal(2.5m, provider.Vix5DaySlope);
    }

    [Fact]
    public async Task BacktestEngine_VSqueezeAndEod_ReturnDetailedTradesEquityAndSource()
    {
        var data = Substitute.For<IScannerDataAccessor>();
        var repo = Substitute.For<IUniversalRepository>();

        // 5m unavailable -> VSQUEEZE cleanly falls back to real 1d NSE Bhavcopy series.
        data.GetHistoricalCandlesAsync("NIFTY", "5m", Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Array.Empty<NormalizedCandle>());

        var bars = new List<NormalizedCandle>();
        var start = new DateTimeOffset(2026, 8, 1, 3, 45, 0, TimeSpan.Zero);
        decimal px = 24000m;
        for (var i = 0; i < 65; i++)
        {
            // Steady tight range then sharp upward expansion to trigger both SMA20/breakout & TTM squeeze
            decimal open = px;
            decimal close = i is >= 25 and <= 31 ? px + 2m : (i == 32 ? px + 110m : (i > 32 && i < 40 ? px + 25m : px + (i % 3 == 0 ? 18m : -10m)));
            decimal high = Math.Max(open, close) + (i is >= 25 and <= 31 ? 8m : 30m);
            decimal low = Math.Min(open, close) - (i is >= 25 and <= 31 ? 8m : 25m);
            long vol = i == 32 ? 250000 : 100000;
            bars.Add(new NormalizedCandle("NIFTY", "NIFTY 50", "1d", start.AddDays(i), start.AddDays(i).AddHours(6),
                open, high, low, close, vol, "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid));
            px = close;
        }

        data.GetHistoricalCandlesAsync("NIFTY", "1d", Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(bars);

        var engine = new BacktestEngineService(
            data, repo,
            Options.Create(new RiskOptions { CapitalInr = 200_000m, MaxRiskPerTradePct = 0.015m, BacktestCostPerLotRoundTripInr = 55m }),
            FixedClock());

        var (vsRes, vsErr) = await engine.RunDetailedAsync("VSQUEEZE", "NIFTY", 180);
        Assert.Null(vsErr);
        Assert.NotNull(vsRes);
        Assert.Equal("NSE_MCP_BHAVCOPY", vsRes!.DataSource);
        Assert.Equal("1d", vsRes.Interval);
        Assert.Contains("daily", vsRes.Summary.Assumptions, StringComparison.OrdinalIgnoreCase);

        var (eodRes, eodErr) = await engine.RunDetailedAsync("NSE_EOD", "NIFTY", 180);
        Assert.Null(eodErr);
        Assert.NotNull(eodRes);
        Assert.True(eodRes!.Trades.Count >= 1);
        Assert.Equal(eodRes.Trades.Count, eodRes.EquityCurve.Count);
        Assert.Equal("NSE_MCP_BHAVCOPY", eodRes.DataSource);
    }

    [Fact]
    public void StrikeSelector_And_OptionChainStore_ReturnExactDiagnostics()
    {
        var oiStore = new OptionChainSnapshotStore(FixedClock());
        Assert.Equal(0, oiStore.GetSnapshotCount("NIFTY"));

        var expiry = new DateOnly(2027, 1, 7);
        var strikes = new List<OptionStrikeData>
        {
            new("1001", 24000m, OptionType.Call, 120m, 119m, 121m, 10000, 9000, 500, 118m, 10, 122m, 10, 12m, null), // no Greeks + low OI + wide spread
            new("1002", 24050m, OptionType.Call, 95m, 94m, 96m, 20000, 18000, 500, 0m, 0, 96m, 10, 12m, new OptionGreeks(0.45m, 0.001m, -10m, 8m)) // low OI + one-sided book
        };
        oiStore.RecordSnapshot(new OptionChainSnapshot("NIFTY", "13", "IDX_I", expiry, 24000m, FixedUtc, strikes));
        Assert.Equal(1, oiStore.GetSnapshotCount("NIFTY"));

        var oiEval = oiStore.EvaluateOiUnwinding("NIFTY", 24000m, TradeDirection.LongCE, 15, 1.5m);
        Assert.False(oiEval.IsCatalystPresent);
        Assert.Contains("1/2 snapshots", oiEval.Reason);

        var strategyOpt = Options.Create(new StrategyOptions { MinOptionOpenInterest = 50_000, MaxBidAskSpreadPct = 0.005m });
        var selector = new DynamicStrikeSelector(
            strategyOpt,
            Options.Create(new TradingOptions()),
            new PositionSizingService(Options.Create(new RiskOptions { CapitalInr = 200_000m, MaxRiskPerTradePct = 0.015m }), strategyOpt),
            Substitute.For<IDhanScripMasterService>(),
            NullLogger<DynamicStrikeSelector>.Instance);

        var signal = new SignalEvent(Guid.NewGuid(), "VSqueeze", "NIFTY", "999", TradeDirection.LongCE, 24000m, 23940m,
            23980m, 23970m, 23990m, 23995m, 3, 0.85m, 2.0m, 25m, 14m, 0.5m, "OK", FixedUtc);

        var result = selector.SelectContractWithDiagnostics(signal, oiStore.GetLatest("NIFTY")!, null, new DateOnly(2026, 12, 29));
        Assert.Null(result.Contract);
        Assert.Contains("noGreeks=1", result.FailureReason);
        Assert.Contains("lowOi=1", result.FailureReason);
    }

    [Fact]
    public async Task ScannerSignalExecutor_InLiveWithoutAutoLive_CreatesHitlProposalInsteadOfBrokerOrder()
    {
        var settings = new ExecutionSettingsService(
            Options.Create(new TradingOptions
            {
                ExecutionMode = ExecutionMode.Live,
                AutoExecuteInLiveMode = false,
                AutoExecuteScannerSignals = true
            }),
            FixedClock(),
            NullLogger<ExecutionSettingsService>.Instance);

        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.AllInstruments.Returns([
            new ScripInstrument("1594", "E", "EQUITY", "INFY", "INFY", "INFY", "NSE", null, null, null, 1, 0.05m)
        ]);

        var dhanRest = Substitute.For<IDhanRestClient>();
        var paper = new PaperExecutionAdapter(Substitute.For<IRedisStateService>(), NullLogger<PaperExecutionAdapter>.Instance);
        var adapter = new DynamicExecutionAdapter(settings, paper, new DhanLiveExecutionAdapter(dhanRest, NullLogger<DhanLiveExecutionAdapter>.Instance));

        var proposalRepo = Substitute.For<ITradeProposalRepository>();
        proposalRepo.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<TradeProposal>());
        var telegram = Substitute.For<ITelegramHitlService>();
        telegram.SendTradeProposalAsync(Arg.Any<TradeProposal>(), Arg.Any<decimal>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>())
            .Returns(777L);
        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());

        var executor = new ScannerSignalExecutor(
            settings, adapter, Substitute.For<IPreTradeRiskGate>(), monitor,
            proposalRepo, Substitute.For<IOrderAuditRepository>(), Substitute.For<IRedisStateService>(),
            scripMaster, telegram,
            Options.Create(new RiskOptions { CapitalInr = 200_000m, MaxRiskPerTradePct = 0.015m }),
            FixedClock(), NullLogger<ScannerSignalExecutor>.Instance);

        var now = new DateTimeOffset(FixedUtc, TimeSpan.Zero);
        var candidate = new ScannerCandidateResult(
            Guid.NewGuid(), "1594", "INFY", "LONG", 1500m, 1495m, 1505m, 1470m, 1560m, null, 2.0m,
            new SetupScore(85, 0, 50, 80, 80, 80, 100, 0, 85, 80, "Breakout"),
            null, CandidateLifecycleStage.Breakout, "CONFIRMED_TRADE_CANDIDATE",
            "Breakout", [], [], [], "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid, now);
        var run = new ScannerRunRecord(Guid.NewGuid(), "BREAKOUT_MOMENTUM", "Breakout", new DateOnly(2026, 12, 29),
            "1.0", "v1", ScannerRunStatus.Completed, 1, 0, now, now, "manual", "t1", [], [candidate]);

        var count = await executor.ExecuteConfirmedCandidatesAsync(run);

        Assert.Equal(1, count);
        await dhanRest.DidNotReceive().PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await monitor.DidNotReceive().RegisterPositionAsync(Arg.Any<PositionState>(), Arg.Any<CancellationToken>());
        await proposalRepo.Received(1).CreateAsync(Arg.Is<TradeProposal>(p => p.Underlying == "INFY"), Arg.Any<CancellationToken>());
        await telegram.Received(1).SendTradeProposalAsync(Arg.Is<TradeProposal>(p => p.Underlying == "INFY"), Arg.Any<decimal>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>());
        await proposalRepo.Received(1).UpdateStatusAsync(Arg.Any<Guid>(), ProposalStatus.Notified, Arg.Any<string?>(), Arg.Any<DateTime?>(), 777L, Arg.Any<CancellationToken>());
    }
}
