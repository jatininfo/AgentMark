using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Execution;
using TradingAgent.Strategies;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class PerformanceAndSignalAuditTests
{
    private static readonly DateTime MorningUtc = new(2026, 12, 29, 4, 25, 0, DateTimeKind.Utc); // 09:55 IST open -> 10:00 IST close
    private static readonly DateTime DeadZoneUtc = new(2026, 12, 29, 6, 30, 0, DateTimeKind.Utc); // 12:00 IST open -> 12:05 IST close

    [Fact]
    public void VSqueezeStrategy_EvaluateWithDiagnostics_LogsWindowAndWarmupRejections()
    {
        var vix = Substitute.For<IVixProvider>();
        vix.CurrentVix.Returns(14.5m);
        vix.Vix5DaySlope.Returns(-0.2m);
        var oi = Substitute.For<IOptionChainSnapshotStore>();

        var strategy = new VSqueezeOptionStrategy(
            Options.Create(new StrategyOptions()), vix, oi, NullLogger<VSqueezeOptionStrategy>.Instance);

        var deadBar = new Candle("50001", CandleTimeframe.FiveMinutes, 24500m, 24520m, 24490m, 24510m, 1000, DeadZoneUtc, true);
        var windowEval = strategy.EvaluateWithDiagnostics(deadBar, [deadBar], 24505m);
        Assert.Null(windowEval.Signal);
        Assert.NotNull(windowEval.AuditLog);
        Assert.Equal("WINDOW", windowEval.AuditLog!.GateStage);
        Assert.False(windowEval.AuditLog.PassedFilters);

        var openBar = new Candle("50001", CandleTimeframe.FiveMinutes, 24500m, 24520m, 24490m, 24510m, 1000, MorningUtc, true);
        var warmupEval = strategy.EvaluateWithDiagnostics(openBar, [openBar], 24505m);
        Assert.Null(warmupEval.Signal);
        Assert.NotNull(warmupEval.AuditLog);
        Assert.Equal("WARMUP", warmupEval.AuditLog!.GateStage);
        Assert.Equal(24505m, warmupEval.AuditLog.SessionVwap);
    }

    [Fact]
    public void PerformanceEvaluator_ComputesTradeAndStrategyLevelMetrics()
    {
        var sig1Id = Guid.NewGuid();
        var sig2Id = Guid.NewGuid();
        var prop1Id = Guid.NewGuid();
        var prop2Id = Guid.NewGuid();
        var t0 = new DateTime(2026, 12, 29, 4, 30, 0, DateTimeKind.Utc); // 10:00 IST (Morning)
        var t1 = new DateTime(2026, 12, 29, 8, 30, 0, DateTimeKind.Utc); // 14:00 IST (Afternoon)

        var contract = new SelectedContract(
            "60001", "NIFTY 24500 CE", "NIFTY", new DateOnly(2026, 12, 31), 2, 24500m,
            TradeDirection.LongCE, false, StrikeRegime.StandardBreakout,
            100m, 0.55m, 0.002m, -10m, 12m, 14m, 250_000, 0.002m, 65, 1.2m, 2, 20, 0.08m, 0.16m, 2.0m, "ATM");

        var proposals = new List<TradeProposal>
        {
            new(prop1Id, sig1Id, "NIFTY", TradeDirection.LongCE, contract, 130, 2, 100m, 84m, 132m, 24450m, 2080m, 8, ["ok"], ProposalStatus.Filled, t0, t0.AddMinutes(3), t0, "filled"),
            new(prop2Id, sig2Id, "NIFTY", TradeDirection.ShortPE, contract, 65, 1, 100m, 84m, 132m, 24550m, 1040m, 6, ["ok"], ProposalStatus.Filled, t1, t1.AddMinutes(3), t1, "filled")
        };

        var signals = new List<StrategySignalLogRecord>
        {
            new(Guid.NewGuid(), sig1Id, "VSqueezeOptionStrategy", "NIFTY", TradeDirection.LongCE, 24500m, 2.3m, 14m, -0.1m, true, "All 6 gates passed", t0, "PASSED", "PAPER", 24480m, 24470m, 4, 0.85m, 25m, prop1Id),
            new(Guid.NewGuid(), sig2Id, "VSqueezeOptionStrategy", "NIFTY", TradeDirection.ShortPE, 24460m, 1.9m, 14.2m, -0.1m, true, "All 6 gates passed", t1, "PASSED", "PAPER", 24480m, 24475m, 3, 0.2m, 22m, prop2Id),
            new(Guid.NewGuid(), Guid.NewGuid(), "VSqueezeOptionStrategy", "NIFTY", TradeDirection.LongCE, 24490m, 1.2m, 14m, -0.1m, false, "RVOL low", t0.AddMinutes(5), "RVOL", "PAPER"),
            new(Guid.NewGuid(), Guid.NewGuid(), "NSE_EOD", "INFY", TradeDirection.LongCE, 1500m, 80m, 0m, 0m, true, "CONFIRMED_TRADE_CANDIDATE", t1, "SCANNER", "PAPER")
        };

        var positions = new List<PositionState>
        {
            // Trade 1 (Win): 2 lots, gross +3,200, cost 200 -> net +3,000, risk 2,080 -> +1.44R
            new(Guid.NewGuid(), prop1Id, "NIFTY", "50001", "60001", "NIFTY 24500 CE", TradeDirection.LongCE,
                100m, 130, 0, 65, 24450m, 24480m, 84m, 132m, 0.16m, 20, 0.08m, t0, null,
                true, true, true, 3200m, 125m, ExitReason.TargetOnePartial, t0.AddMinutes(12),
                "VSqueezeOptionStrategy", "PAPER", 28.0m, -3.5m, 2080m),
            // Trade 2 (Loss): 1 lot, gross -1,040, cost 100 -> net -1,140, risk 1,040 -> -1.10R
            new(Guid.NewGuid(), prop2Id, "NIFTY", "50001", "60002", "NIFTY 24400 PE", TradeDirection.ShortPE,
                100m, 65, 0, 65, 24550m, 24480m, 84m, 132m, 0.16m, 20, 0.08m, t1, null,
                false, false, true, -1040m, 84m, ExitReason.HardPremiumStopLoss, t1.AddMinutes(8),
                "VSqueezeOptionStrategy", "PAPER", 2.0m, -16.0m, 1040m)
        };

        var report = PerformanceEvaluator.Evaluate(
            positions, proposals, signals, new Dictionary<string, decimal>(),
            capitalInr: 200_000m, costPerLotRoundTripInr: 100m, nowUtc: t1.AddMinutes(15));

        // Portfolio rollup
        Assert.Equal(2, report.Overall.ClosedTrades);
        Assert.Equal(1, report.Overall.Wins);
        Assert.Equal(1, report.Overall.Losses);
        Assert.Equal(50.0m, report.Overall.WinRatePct);
        Assert.Equal(1860m, report.Overall.TotalNetPnlInr);
        Assert.Equal(300m, report.Overall.TotalEstimatedCostInr);
        Assert.Equal(1140m, report.Overall.MaxDrawdownInr);
        Assert.Equal(2.63m, report.Overall.ProfitFactor);
        Assert.Equal(930m, report.Overall.ExpectancyInr);

        // Strategy-level separation
        Assert.Equal(2, report.ByStrategy.Count);
        var vsq = report.ByStrategy.Single(s => s.StrategyName == "VSqueezeOptionStrategy");
        Assert.Equal("STRATEGY", vsq.SourceType);
        Assert.Equal(3, vsq.TotalEvaluations);
        Assert.Equal(2, vsq.SignalsPassed);
        Assert.Equal(1, vsq.SignalsBlocked);
        Assert.Contains(vsq.GateBreakdown, g => g.GateStage == "RVOL" && g.Count == 1);
        Assert.Equal(2, vsq.ByDirection.Count);
        Assert.Equal(2, vsq.ByEntryWindow.Count);

        var scanner = report.ByStrategy.Single(s => s.StrategyName == "NSE_EOD");
        Assert.Equal("SCANNER", scanner.SourceType);
        Assert.Equal(1, scanner.TotalEvaluations);

        // Trade-level enrichment
        var winTrade = report.Trades.Single(t => t.Outcome == "WIN");
        Assert.Equal(3000m, winTrade.NetPnlInr);
        Assert.Equal(1.44m, winTrade.RMultiple);
        Assert.Equal(28.0m, winTrade.MfePct);
        Assert.Equal(-3.5m, winTrade.MaePct);
        Assert.Equal(2.3m, winTrade.SignalRvol);
        Assert.Equal(8, winTrade.AiConfidenceScore);
        Assert.Equal("Morning", winTrade.EntryWindow);
    }

    [Fact]
    public async Task AdaptivePositionMonitor_TracksMfeAndMaeOnTicks()
    {
        var now = new DateTime(2026, 12, 29, 5, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var exec = Substitute.For<IExecutionAdapter>();
        exec.PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var req = ci.Arg<OrderRequest>();
                return new OrderResult(true, req.CorrelationId, "ORD-1", BrokerOrderStatus.Traded, req.Price, req.Quantity);
            });

        var monitor = new AdaptivePositionMonitor(
            exec, Substitute.For<IPositionRepository>(), Substitute.For<IOrderAuditRepository>(),
            Substitute.For<IRedisStateService>(), Substitute.For<ITelegramHitlService>(),
            Options.Create(new RiskOptions()), Options.Create(new DhanOptions()), Options.Create(new TradingOptions()),
            clock, NullLogger<AdaptivePositionMonitor>.Instance);

        var pos = new PositionState(
            Guid.NewGuid(), Guid.NewGuid(), "NIFTY", "FUT1", "OPT1", "NIFTY 24500 CE", TradeDirection.LongCE,
            100m, 65, 65, 65, 24450m, 24480m, 80m, 140m, 0.20m, 20, 0.08m, now, null, false, false, false);
        await monitor.RegisterPositionAsync(pos);

        await monitor.OnOptionTickAsync(new Tick("OPT1", 92m, 100, now.AddMinutes(1), 91.5m, 92.5m));
        await monitor.OnOptionTickAsync(new Tick("OPT1", 118m, 100, now.AddMinutes(2), 117.5m, 118.5m));
        await monitor.OnOptionTickAsync(new Tick("OPT1", 105m, 100, now.AddMinutes(3), 104.5m, 105.5m));

        var open = Assert.Single(monitor.OpenPositions);
        Assert.Equal(18m, open.MaxFavorableExcursionPct);
        Assert.Equal(-8m, open.MaxAdverseExcursionPct);
    }
}
