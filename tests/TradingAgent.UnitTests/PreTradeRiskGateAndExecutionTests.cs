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

    private static TradeProposal CreateProposal(decimal entry, DateTime expiresUtc)
    {
        var contract = new SelectedContract("42528", "NIFTY 25800 CE", "NIFTY", new DateOnly(2026, 12, 31), 6, 25800m, TradeDirection.LongCE, false, StrikeRegime.StandardBreakout, entry, 0.58m, 0.001m, -12m, 10m, 14m, 200_000, 0.002m, 65, 1.5m, 2, 20, 0.08m, 0.16m, 1.5m, "Test");
        return new TradeProposal(Guid.NewGuid(), Guid.NewGuid(), "NIFTY", TradeDirection.LongCE, contract, 130, 2, entry, entry * 0.84m, entry * 1.24m, 25700m, 2080m, 8, ["b1"], ProposalStatus.Notified, expiresUtc.AddMinutes(-3), expiresUtc);
    }
}
