using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Execution;
using TradingAgent.Infrastructure;
using TradingAgent.Infrastructure.Persistence;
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

    [Fact]
    public async Task AdaptivePositionMonitor_ShortSpotPosition_TriggersTargetOnDropAndComputesPositivePnl()
    {
        var now = new DateTime(2026, 12, 25, 5, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var redis = Substitute.For<IRedisStateService>();
        var exec = Substitute.For<IExecutionAdapter>();
        exec.PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var req = ci.Arg<OrderRequest>();
                return new OrderResult(true, req.CorrelationId, "PAPER-EX1", BrokerOrderStatus.Traded, req.Price, req.Quantity, null, false);
            });

        var posRepo = Substitute.For<IPositionRepository>();
        var monitor = new AdaptivePositionMonitor(
            exec,
            posRepo,
            Substitute.For<IOrderAuditRepository>(),
            redis,
            Substitute.For<ITelegramHitlService>(),
            Options.Create(new RiskOptions()),
            Options.Create(new DhanOptions()),
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }),
            clock,
            NullLogger<AdaptivePositionMonitor>.Instance);

        // Short spot setup: Entry=100, SL=105, Target1=90 (Target1 < HardSl)
        var pos = new PositionState(
            Guid.NewGuid(), Guid.NewGuid(), "RELIANCE", "RELIANCE", "RELIANCE", "RELIANCE",
            TradeDirection.ShortPE, 100m, 10, 10, 10, 105m, 100m, 105m, 90m,
            0.05m, 60, 0.02m, now, null, false, false, false, StrategyName: "ORB_SCAN", ExecutionMode: "PAPER");

        await monitor.RegisterPositionAsync(pos);

        // Price drops to 90 -> hits Target1, closes single-lot position with +100 INR profit
        await monitor.OnOptionTickAsync(new Tick("RELIANCE", 90m, 1000, now.AddSeconds(10), 89.9m, 90.1m));

        Assert.Empty(monitor.OpenPositions);
        await posRepo.Received().UpsertAsync(
            Arg.Is<PositionState>(p => p.IsClosed && p.RealizedPnlInr == 100m && p.ExitReason == ExitReason.TargetOnePartial),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task PortfolioService_CreateDepositWithdrawAndInsufficientFunds()
    {
        var now = new DateTime(2026, 12, 30, 5, 0, 0, DateTimeKind.Utc);
        var (service, _) = CreatePortfolioService(nameof(PortfolioService_CreateDepositWithdrawAndInsufficientFunds), now, capitalInr: 0m);

        var created = await service.CreateAsync("trader1", new CreatePortfolioRequest("Alpha Virtual", PortfolioType.Virtual));
        await service.SetRiskLimitAsync(created.PortfolioId, "trader1", new PortfolioRiskLimitRequest(25_000m));
        Assert.Equal("Alpha Virtual", created.Name);
        Assert.Equal(PortfolioType.Virtual, created.Type);

        var dep = await service.DepositAsync(created.PortfolioId, "trader1", new PortfolioCashMovementRequest(100_000m, "Initial"));
        Assert.Equal(100_000m, dep.BalanceAfterInr);

        var wdr = await service.WithdrawAsync(created.PortfolioId, "trader1", new PortfolioCashMovementRequest(40_000m, "Partial"));
        Assert.Equal(60_000m, wdr.BalanceAfterInr);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.WithdrawAsync(created.PortfolioId, "trader1", new PortfolioCashMovementRequest(60_001m, "Too much")));
    }

    [Fact]
    public async Task PortfolioService_SelectAndAutoSeedExecutionPortfolio()
    {
        var now = new DateTime(2026, 12, 30, 5, 0, 0, DateTimeKind.Utc);
        var (service, _) = CreatePortfolioService(nameof(PortfolioService_SelectAndAutoSeedExecutionPortfolio), now, capitalInr: 150_000m);

        var autoSeeded = await service.GetExecutionPortfolioAsync("default", ExecutionMode.Paper);
        Assert.Equal(PortfolioType.Virtual, autoSeeded.Type);

        var summary = await service.GetSummaryAsync(autoSeeded.PortfolioId, "default");
        Assert.Equal(150_000m, summary.CashBalanceInr);
        Assert.Equal(150_000m, summary.AvailableBuyingPowerInr);

        var second = await service.CreateAsync("default", new CreatePortfolioRequest("Second Virtual", PortfolioType.Virtual));
        var selected = await service.SelectAsync(second.PortfolioId, "default");
        Assert.Equal(second.PortfolioId, selected.PortfolioId);

        var resolved = await service.GetExecutionPortfolioAsync("default", ExecutionMode.Paper);
        Assert.Equal(second.PortfolioId, resolved.PortfolioId);
    }

    [Fact]
    public async Task PortfolioService_SummaryAndCanOpenPositionEnforceBalanceAndRiskCap()
    {
        var now = new DateTime(2026, 12, 30, 5, 0, 0, DateTimeKind.Utc);
        var (service, factory) = CreatePortfolioService(nameof(PortfolioService_SummaryAndCanOpenPositionEnforceBalanceAndRiskCap), now, capitalInr: 50_000m);

        var portfolio = await service.CreateAsync("default", new CreatePortfolioRequest("Capped", PortfolioType.Virtual));
        await service.SetRiskLimitAsync(portfolio.PortfolioId, "default", new PortfolioRiskLimitRequest(10_000m));
        await service.DepositAsync(portfolio.PortfolioId, "default", new PortfolioCashMovementRequest(50_000m, "Seed"));

        // Buying power is 50k, risk cap is 10k
        Assert.True(await service.CanOpenPositionAsync(portfolio.PortfolioId, "default", 8_000m));
        Assert.False(await service.CanOpenPositionAsync(portfolio.PortfolioId, "default", 12_000m));

        // Add an open position consuming 6,000 max risk and 20,000 exposure
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Positions.Add(new PositionEntity
            {
                PositionId = Guid.NewGuid(),
                ProposalId = Guid.NewGuid(),
                PortfolioId = portfolio.PortfolioId,
                Underlying = "NIFTY",
                FuturesSecurityId = "FUT1",
                OptionSecurityId = "OPT1",
                TradingSymbol = "NIFTY26DEC24000CE",
                Direction = TradeDirection.LongCE,
                EntryPrice = 200m,
                InitialQuantity = 100,
                RemainingQuantity = 100,
                LotSize = 50,
                MaxRiskInr = 6_000m,
                IsClosed = false,
                OpenedAtUtc = now
            });
            await db.SaveChangesAsync();
        }

        // Open risk = 6k, cap = 10k -> 4k remaining risk allowed, 5k rejected
        Assert.True(await service.CanOpenPositionAsync(portfolio.PortfolioId, "default", 4_000m));
        Assert.False(await service.CanOpenPositionAsync(portfolio.PortfolioId, "default", 5_000m));

        var summary = await service.GetSummaryAsync(portfolio.PortfolioId, "default");
        Assert.Equal(20_000m, summary.OpenExposureInr);
        Assert.Equal(30_000m, summary.AvailableBuyingPowerInr);
    }

    private static (PortfolioService Service, IDbContextFactory<TradingDbContext> Factory) CreatePortfolioService(
        string dbName, DateTime now, decimal capitalInr)
    {
        var options = new DbContextOptionsBuilder<TradingDbContext>()
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;
        var factory = new InMemoryTradingDbContextFactory(options);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);
        var service = new PortfolioService(
            factory,
            Substitute.For<IPositionRepository>(),
            Substitute.For<IRedisStateService>(),
            clock,
            Options.Create(new RiskOptions { CapitalInr = capitalInr }));
        return (service, factory);
    }

    private sealed class InMemoryTradingDbContextFactory(DbContextOptions<TradingDbContext> options) : IDbContextFactory<TradingDbContext>
    {
        public TradingDbContext CreateDbContext() => new(options);
    }
}
