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
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class PositionLimitAndLiveUpdateTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 29, 8, 5, 0, DateTimeKind.Utc);

    private static IClock FixedClock()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(FixedUtc);
        return clock;
    }

    private static ScannerCandidateResult MakeCandidate(string symbol, string secId, decimal entry = 1500m) =>
        new(
            Guid.NewGuid(), secId, symbol, "LONG", entry, entry - 5m, entry + 5m, entry - 30m, entry + 60m, null, 2.0m,
            new SetupScore(85, 0, 50, 80, 80, 80, 100, 0, 85, 80, "Breakout"),
            null, CandidateLifecycleStage.Breakout, "CONFIRMED_TRADE_CANDIDATE",
            "Breakout", [], [], [], "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid,
            new DateTimeOffset(FixedUtc, TimeSpan.Zero));

    [Fact]
    public async Task ScannerSignalExecutor_AutoPaper_PassesRealRiskGate_EnforcesMaxOpenPositions_AndSubscribesLiveFeed()
    {
        var settings = new ExecutionSettingsService(
            Options.Create(new TradingOptions
            {
                ExecutionMode = ExecutionMode.Paper,
                AutoExecuteInPaperMode = true,
                AutoExecuteScannerSignals = true
            }),
            FixedClock(),
            NullLogger<ExecutionSettingsService>.Instance);

        var riskOpt = Options.Create(new RiskOptions { CapitalInr = 2_000_000m, MaxRiskPerTradePct = 0.015m, MaxOpenPositions = 2 });
        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        redis.GetConsecutiveLossesAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0);
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0m);

        var openList = new List<PositionState>();
        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(_ => openList);
        monitor.RegisterPositionAsync(Arg.Any<PositionState>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                openList.Add(ci.Arg<PositionState>());
                return Task.CompletedTask;
            });

        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.AllInstruments.Returns([
            new ScripInstrument("1594", "NSE", "E", "EQUITY", "INFY", "INFY", "INFY", null, null, null, 1, 0.05m),
            new ScripInstrument("11536", "NSE", "E", "EQUITY", "TCS", "TCS", "TCS", null, null, null, 1, 0.05m),
            new ScripInstrument("2885", "NSE", "E", "EQUITY", "RELIANCE", "RELIANCE", "RELIANCE", null, null, null, 1, 0.05m)
        ]);

        var realRiskGate = new PreTradeRiskGate(
            riskOpt,
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }),
            redis, monitor, Substitute.For<IDhanRestClient>(), FixedClock(), NullLogger<PreTradeRiskGate>.Instance);

        var subManager = Substitute.For<IMarketFeedSubscriptionManager>();
        var paper = new PaperExecutionAdapter(redis, NullLogger<PaperExecutionAdapter>.Instance);
        var adapter = new DynamicExecutionAdapter(settings, paper, new DhanLiveExecutionAdapter(Substitute.For<IDhanRestClient>(), NullLogger<DhanLiveExecutionAdapter>.Instance));

        var executor = new ScannerSignalExecutor(
            settings, adapter, realRiskGate, monitor,
            Substitute.For<ITradeProposalRepository>(), Substitute.For<IOrderAuditRepository>(),
            redis, scripMaster, Substitute.For<ITelegramHitlService>(),
            riskOpt, FixedClock(), NullLogger<ScannerSignalExecutor>.Instance,
            subManager);

        var now = new DateTimeOffset(FixedUtc, TimeSpan.Zero);
        var run = new ScannerRunRecord(
            Guid.NewGuid(), "NSE_EOD", "EOD", new DateOnly(2026, 12, 29), "1.0", "v1",
            ScannerRunStatus.Completed, 3, 0, now, now, "manual", "t1", [],
            [MakeCandidate("INFY", "1594", 1500m), MakeCandidate("TCS", "11536", 3500m), MakeCandidate("RELIANCE", "2885", 2500m)]);

        var count = await executor.ExecuteConfirmedCandidatesAsync(run);

        // MaxOpenPositions = 2 strictly stops before RELIANCE, and both INFY + TCS passed REAL PreTradeRiskGate (Notified status).
        Assert.Equal(2, count);
        Assert.Equal(2, openList.Count);
        await subManager.Received(1).SubscribeAsync(
            Arg.Is<IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)>>(l => l.Any(x => x.Segment == DhanExchangeSegment.NseEq && x.SecurityId == "1594")),
            Arg.Any<int>(), Arg.Any<CancellationToken>());
        await subManager.Received(1).SubscribeAsync(
            Arg.Is<IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)>>(l => l.Any(x => x.Segment == DhanExchangeSegment.NseEq && x.SecurityId == "11536")),
            Arg.Any<int>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AdaptivePositionMonitor_RehydratesAndResubscribes_AndTracksLiveTickTimestampAndMfe()
    {
        var openEq = new PositionState(
            Guid.NewGuid(), Guid.NewGuid(), "INFY", "1594", "1594", "INFY", TradeDirection.LongCE,
            1500m, 10, 10, 1, 1470m, 1500m, 1470m, 1560m, 0.02m, 60, 0.02m,
            FixedUtc.AddMinutes(-5), null, false, false, false, StrategyName: "NSE_EOD", ExecutionMode: "PAPER");

        var posRepo = Substitute.For<IPositionRepository>();
        posRepo.GetOpenPositionsAsync(Arg.Any<CancellationToken>()).Returns([openEq]);

        var subManager = Substitute.For<IMarketFeedSubscriptionManager>();
        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.GetBySecurityId("1594").Returns(new ScripInstrument("1594", "NSE", "E", "EQUITY", "INFY", "INFY", "INFY", null, null, null, 1, 0.05m));

        var realtime = Substitute.For<IMarketRealtimePublisher>();
        var execAdapter = Substitute.For<IExecutionAdapter>();
        execAdapter.PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci => new OrderResult(true, "PAPER-1", ci.Arg<OrderRequest>().CorrelationId, BrokerOrderStatus.Traded, ci.Arg<OrderRequest>().Price, ci.Arg<OrderRequest>().Quantity, null));

        var monitor = new AdaptivePositionMonitor(
            execAdapter,
            posRepo,
            Substitute.For<IOrderAuditRepository>(),
            Substitute.For<IRedisStateService>(),
            Substitute.For<ITelegramHitlService>(),
            Options.Create(new RiskOptions()),
            Options.Create(new DhanOptions()),
            Options.Create(new TradingOptions()),
            FixedClock(),
            NullLogger<AdaptivePositionMonitor>.Instance,
            subManager,
            scripMaster,
            realtime);

        await monitor.RehydrateAsync();

        await subManager.Received(1).SubscribeAsync(
            Arg.Is<IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)>>(l =>
                l.Any(x => x.Segment == DhanExchangeSegment.NseEq && x.SecurityId == "1594")),
            Arg.Any<int>(), Arg.Any<CancellationToken>());

        Assert.Null(monitor.GetLastTickUtc("1594"));
        Assert.Null(monitor.GetLastLtp("1594"));

        await monitor.OnOptionTickAsync(new Tick("1594", 1530m, 100, FixedUtc, 1529.5m, 1530.5m, 0, DhanExchangeSegment.NseEq));

        Assert.Equal(FixedUtc, monitor.GetLastTickUtc("1594"));
        Assert.Equal(1530m, monitor.GetLastLtp("1594"));
        var updated = monitor.OpenPositions.Single();
        Assert.Equal(2.0m, updated.MaxFavorableExcursionPct);
        await posRepo.Received(1).UpsertAsync(Arg.Is<PositionState>(p => p.MaxFavorableExcursionPct == 2.0m), Arg.Any<CancellationToken>());
        await realtime.Received(1).PublishAsync("Positions", "PositionChanged", Arg.Any<object>(), Arg.Any<CancellationToken>());

        // Closing via SL tick also emits PositionChanged("closed")
        await monitor.OnOptionTickAsync(new Tick("1594", 1465m, 100, FixedUtc.AddSeconds(2), 1464m, 1466m, 0, DhanExchangeSegment.NseEq));
        Assert.Empty(monitor.OpenPositions);
        await realtime.Received(2).PublishAsync("Positions", "PositionChanged", Arg.Any<object>(), Arg.Any<CancellationToken>());
    }
}
