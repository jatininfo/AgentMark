using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Execution;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class PreTradeRiskGateAndExecutionTests
{
    [Fact]
    public async Task PreTradeRiskGate_RejectsSlippageAboveThreePercent()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc));

        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync("NIFTY", Arg.Any<CancellationToken>()).Returns(false);
        redis.GetConsecutiveLossesAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0);
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0m);
        redis.GetLtpAsync("42528", Arg.Any<CancellationToken>()).Returns(105m); // +5% slippage

        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());

        var gate = new PreTradeRiskGate(
            Options.Create(new RiskOptions { MaxSlippagePct = 0.03m }),
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }),
            redis,
            monitor,
            Substitute.For<IDhanRestClient>(),
            clock,
            NullLogger<PreTradeRiskGate>.Instance);

        var proposal = CreateProposal(100m, clock.UtcNow.AddMinutes(2));
        var result = await gate.ValidateAsync(proposal, 2);

        Assert.False(result.Allowed);
        Assert.Contains("slippage", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PreTradeRiskGate_RejectsWhenSystemHaltedOrExpired()
    {
        var now = new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((true, "Manual /kill"));

        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());

        var gate = new PreTradeRiskGate(
            Options.Create(new RiskOptions()),
            Options.Create(new TradingOptions()),
            redis,
            monitor,
            Substitute.For<IDhanRestClient>(),
            clock,
            NullLogger<PreTradeRiskGate>.Instance);

        var expired = CreateProposal(100m, now.AddSeconds(-1));
        Assert.False((await gate.ValidateAsync(expired, 2)).Allowed);

        var valid = CreateProposal(100m, now.AddMinutes(2));
        var haltedRes = await gate.ValidateAsync(valid, 2);
        Assert.False(haltedRes.Allowed);
        Assert.Contains("halted", haltedRes.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DhanLiveExecutionAdapter_ReconcilesOnAmbiguousFailure_WithoutRetryingPost()
    {
        var rest = Substitute.For<IDhanRestClient>();
        rest.PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>())
            .Returns(new OrderResult(false, "CORR1", null, BrokerOrderStatus.Unknown, null, 0, "timeout", RequiresReconciliation: true));
        rest.GetOrderByCorrelationIdAsync("CORR1", Arg.Any<CancellationToken>())
            .Returns(new OrderResult(true, "CORR1", "ORD999", BrokerOrderStatus.Traded, 180.50m, 130));

        var adapter = new DhanLiveExecutionAdapter(rest, NullLogger<DhanLiveExecutionAdapter>.Instance);
        var res = await adapter.PlaceOrderAsync(new OrderRequest("CORR1", "42528", "NIFTY 25800 CE", DhanExchangeSegment.NseFno, OrderSide.Buy, OrderType.Market, 130, 180m));

        Assert.True(res.Succeeded);
        Assert.Equal("ORD999", res.BrokerOrderId);
        await rest.Received(1).PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await rest.Received(1).GetOrderByCorrelationIdAsync("CORR1", Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task AdaptivePositionMonitor_ScalesHalfAtT1_AndMovesSlToBreakeven()
    {
        var now = new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var exec = Substitute.For<IExecutionAdapter>();
        exec.PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var req = ci.Arg<OrderRequest>();
                return new OrderResult(true, req.CorrelationId, "ORD-" + req.OrderType, req.OrderType == OrderType.Market ? BrokerOrderStatus.Traded : BrokerOrderStatus.Pending, req.Price, req.Quantity);
            });
        exec.ModifyOrderAsync(Arg.Any<string>(), Arg.Any<OrderType>(), Arg.Any<int>(), Arg.Any<decimal>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>())
            .Returns(new OrderResult(true, "SL1", "SL1", BrokerOrderStatus.Pending, null, 0));

        var monitor = new AdaptivePositionMonitor(
            exec,
            Substitute.For<IPositionRepository>(),
            Substitute.For<IOrderAuditRepository>(),
            Substitute.For<IRedisStateService>(),
            Substitute.For<ITelegramHitlService>(),
            Options.Create(new RiskOptions()),
            Options.Create(new DhanOptions()),
            Options.Create(new TradingOptions()),
            clock,
            NullLogger<AdaptivePositionMonitor>.Instance);

        var pos = new PositionState(Guid.NewGuid(), Guid.NewGuid(), "NIFTY", "FUT1", "OPT1", "NIFTY 25800 CE", TradeDirection.LongCE, 100m, 130, 130, 65, 25700m, 25700m, 85m, 122.5m, 0.15m, 15, 0.07m, now, null, false, false, false);
        await monitor.RegisterPositionAsync(pos);

        // Tick hits T1 (122.5).
        await monitor.OnOptionTickAsync(new Tick("OPT1", 123m, 1000, now.AddMinutes(5), 122.8m, 123.2m));

        var open = Assert.Single(monitor.OpenPositions);
        Assert.True(open.IsTarget1Hit);
        Assert.True(open.IsBreakevenMoved);
        Assert.Equal(65, open.RemainingQuantity);
        Assert.Equal(100m, open.HardSlPrice);
    }

    [Fact]
    public async Task PreTradeRiskGate_PaperMode_EnforcesSimulatedMarginParity()
    {
        var now = new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync("NIFTY", Arg.Any<CancellationToken>()).Returns(false);
        redis.GetConsecutiveLossesAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0);
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(-2_000m); // Simulated equity = 10,000 - 2,000 = 8,000
        redis.GetLtpAsync("42528", Arg.Any<CancellationToken>()).Returns(100m);

        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());

        var dhanRest = Substitute.For<IDhanRestClient>();
        var gate = new PreTradeRiskGate(
            Options.Create(new RiskOptions { CapitalInr = 60_000m, PerTradeCapitalPct = 0.25m, MaxSlippagePct = 0.03m, MaxDailyDrawdownPct = 0.95m }),
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }),
            redis,
            monitor,
            dhanRest,
            clock,
            NullLogger<PreTradeRiskGate>.Instance);

        // Simulated equity = 60,000 - 52,000 = 8,000; 25% capital cap = 15,000.
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(-52_000m);

        var proposal = CreateProposal(100m, now.AddMinutes(2)); // lotSize 65 * 2 lots * 100 = 13,000 required
        var rejected = await gate.ValidateAsync(proposal, 2);

        Assert.False(rejected.Allowed);
        Assert.Contains("margin", rejected.Reason, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("PAPER", rejected.Reason, StringComparison.OrdinalIgnoreCase);
        await dhanRest.DidNotReceive().GetFundLimitAsync(Arg.Any<CancellationToken>());

        // 1 lot * 65 * 100 = 6,500 <= 8,000 and <= 15,000 -> Allowed
        var allowed = await gate.ValidateAsync(proposal, 1);
        Assert.True(allowed.Allowed);
    }

    [Fact]
    public async Task PreTradeRiskGate_RejectsWhenTradeCapitalExceedsPerTradeCapitalPctCap()
    {
        var now = new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync("NIFTY", Arg.Any<CancellationToken>()).Returns(false);
        redis.GetConsecutiveLossesAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0);
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0m);
        redis.GetLtpAsync("42528", Arg.Any<CancellationToken>()).Returns(100m);

        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());

        // Capital = 200,000; PerTradeCapitalPct = 0.50 -> hard-capped at 25% = 50,000 INR.
        var risk = new RiskOptions { CapitalInr = 200_000m, PerTradeCapitalPct = 0.50m };
        Assert.Equal(0.25m, risk.EffectivePerTradeCapitalPct);
        Assert.Equal(50_000m, risk.EffectiveMaxCapitalPerTradeInr);

        var gate = new PreTradeRiskGate(
            Options.Create(risk),
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }),
            redis,
            monitor,
            Substitute.For<IDhanRestClient>(),
            clock,
            NullLogger<PreTradeRiskGate>.Instance);

        // 8 lots * 65 * 100 = 52,000 > 50,000 (25% cap) -> Rejected
        var proposal = CreateProposal(100m, now.AddMinutes(2));
        var rejected = await gate.ValidateAsync(proposal, 8);
        Assert.False(rejected.Allowed);
        Assert.Contains("per-trade capital cap", rejected.Reason, StringComparison.OrdinalIgnoreCase);

        // 7 lots * 65 * 100 = 45,500 <= 50,000 -> Allowed
        var allowed = await gate.ValidateAsync(proposal, 7);
        Assert.True(allowed.Allowed);
    }

    [Fact]
    public void PositionSizingService_CapsLotsByPerTradeCapitalPctAndNeverExceeds25Pct()
    {
        var risk = new RiskOptions
        {
            CapitalInr = 200_000m,
            MaxRiskPerTradePct = 0.20m, // 40,000 risk budget (high enough not to be the binding constraint)
            PerTradeCapitalPct = 0.15m // 30,000 capital cap per trade
        };
        var sizing = new PositionSizingService(Options.Create(risk), Options.Create(new StrategyOptions()));

        // Cost/lot = 100 * 65 = 6,500; 30,000 / 6,500 = 4 lots (26,000 <= 30,000)
        Assert.Equal(4, sizing.CalculateLots(100m, 0.10m, 65, 14m));

        // Even if 1 lot floor override is true, 1 lot costing 65,000 > 30,000 returns 0 lots
        Assert.Equal(0, sizing.CalculateLots(1000m, 0.10m, 65, 14m));

        // Even if PerTradeCapitalPct is configured > 0.25, it is hard-capped at 25% (50,000) -> 7 lots (45,500)
        risk.PerTradeCapitalPct = 0.60m;
        Assert.Equal(7, sizing.CalculateLots(100m, 0.10m, 65, 14m));
    }

    [Fact]
    public void PositionSizingService_UsesEffectiveMaxLossPerTradeInrOverride()
    {
        var risk = new RiskOptions
        {
            CapitalInr = 200_000m,
            MaxRiskPerTradePct = 0.02m, // 4,000 INR by percentage
            MaximumTotalLossPerTradeInr = 1_500m // Override cap
        };
        var sizing = new PositionSizingService(Options.Create(risk), Options.Create(new StrategyOptions()));

        // Per-lot risk = 100 * 0.16 * 65 = 1,040 INR. With 1,500 cap -> 1 lot (not 3 lots from 4,000 INR).
        var lots = sizing.CalculateLots(optionLtp: 100m, hardSlPct: 0.16m, lotSize: 65, indiaVix: 14m);
        var maxRisk = sizing.CalculateMaxRiskInr(optionLtp: 100m, hardSlPct: 0.16m, lots, lotSize: 65);

        Assert.Equal(1_500m, risk.EffectiveMaxLossPerTradeInr);
        Assert.Equal(1, lots);
        Assert.True(maxRisk <= 1_500m);
    }

    private static TradeProposal CreateProposal(decimal entry, DateTime expiresUtc)
    {
        var contract = new SelectedContract("42528", "NIFTY 25800 CE", "NIFTY", new DateOnly(2026, 12, 31), 6, 25800m, TradeDirection.LongCE, false, StrikeRegime.StandardBreakout, entry, 0.58m, 0.001m, -12m, 10m, 14m, 200_000, 0.002m, 65, 1.5m, 2, 20, 0.08m, 0.16m, 1.5m, "Test");
        return new TradeProposal(Guid.NewGuid(), Guid.NewGuid(), "NIFTY", TradeDirection.LongCE, contract, 130, 2, entry, entry * 0.84m, entry * 1.24m, 25700m, 2080m, 8, ["b1"], ProposalStatus.Notified, expiresUtc.AddMinutes(-3), expiresUtc);
    }
}
