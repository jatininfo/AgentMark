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

public sealed class PortfolioManagementTests
{
    [Fact]
    public void PortfolioValidation_RejectsInvalidFundingAndNormalizesOwner()
    {
        Assert.Equal("Funding amount must be greater than zero.", PortfolioValidation.ValidateFundingAmount(0m));
        Assert.Equal("Funding amount supports at most two decimal places.", PortfolioValidation.ValidateFundingAmount(10.001m));
        Assert.Equal(string.Empty, PortfolioValidation.ValidateFundingAmount(10.25m));
        Assert.Equal("default", PortfolioValidation.NormalizeOwnerKey(null));
        Assert.Equal("trader", PortfolioValidation.NormalizeOwnerKey(" trader "));
    }

    [Fact]
    public async Task PreTradeRiskGate_RejectsMissingPortfolioWhenPortfolioServiceIsConfigured()
    {
        var now = new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);
        var portfolioService = Substitute.For<IPortfolioService>();
        var redis = CreatePermissiveRedis();
        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());
        var gate = CreateGate(clock, redis, monitor, portfolioService);

        var result = await gate.ValidateAsync(CreateProposal(now) with { PortfolioId = null }, 1);

        Assert.False(result.Allowed);
        Assert.Contains("portfolio", result.Reason, StringComparison.OrdinalIgnoreCase);
        await portfolioService.DidNotReceive().CanOpenPositionAsync(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PreTradeRiskGate_RejectsWhenPortfolioCapDeniesRequiredRisk()
    {
        var now = new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);
        var portfolioId = Guid.NewGuid();
        var portfolioService = Substitute.For<IPortfolioService>();
        portfolioService.CanOpenPositionAsync(portfolioId, "default", Arg.Any<decimal>(), Arg.Any<CancellationToken>()).Returns(false);
        var redis = CreatePermissiveRedis();
        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());
        var gate = CreateGate(clock, redis, monitor, portfolioService);

        var result = await gate.ValidateAsync(CreateProposal(now) with { PortfolioId = portfolioId }, 1);

        Assert.False(result.Allowed);
        Assert.Contains("buying power", result.Reason, StringComparison.OrdinalIgnoreCase);
        await portfolioService.Received(1).CanOpenPositionAsync(portfolioId, "default", Arg.Any<decimal>(), Arg.Any<CancellationToken>());
    }

    private static PreTradeRiskGate CreateGate(IClock clock, IRedisStateService redis, IPositionMonitor monitor, IPortfolioService portfolioService) =>
        new(
            Options.Create(new RiskOptions()),
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }),
            redis,
            monitor,
            Substitute.For<IDhanRestClient>(),
            clock,
            NullLogger<PreTradeRiskGate>.Instance,
            portfolioService);

    private static IRedisStateService CreatePermissiveRedis()
    {
        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        redis.GetConsecutiveLossesAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0);
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0m);
        return redis;
    }

    private static TradeProposal CreateProposal(DateTime now)
    {
        var contract = new SelectedContract("42528", "NIFTY 25800 CE", "NIFTY", new DateOnly(2026, 12, 31), 6, 25800m, TradeDirection.LongCE, false, StrikeRegime.StandardBreakout, 100m, 0.58m, 0.001m, -12m, 10m, 14m, 200_000, 0.002m, 65, 1.5m, 2, 20, 0.08m, 0.16m, 1.5m, "Test");
        return new TradeProposal(Guid.NewGuid(), Guid.NewGuid(), "NIFTY", TradeDirection.LongCE, contract, 130, 1, 100m, 84m, 124m, 25700m, 2080m, 8, ["b1"], ProposalStatus.Notified, now.AddMinutes(-3), now.AddMinutes(2));
    }
}
