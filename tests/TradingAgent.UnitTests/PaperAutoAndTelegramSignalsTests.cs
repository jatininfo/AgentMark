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
using TradingAgent.Scanners;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class PaperAutoAndTelegramSignalsTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 29, 4, 30, 0, DateTimeKind.Utc); // 10:00 IST (Tuesday)

    private static IClock FixedClock()
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(FixedUtc);
        return clock;
    }

    private static SignalEvent SampleSignal() => new(
        Guid.NewGuid(), "VSqueezeOptionStrategy", "NIFTY", "50001", TradeDirection.LongCE,
        24500m, 24450m, 24480m, 24470m, 24485m, 24490m, 4, 0.85m, 2.3m, 25m, 13.5m, -0.2m,
        "Call unwinding + Put writing", FixedUtc);

    private static SelectedContract SampleContract() => new(
        "60001", "NIFTY 24500 CE", "NIFTY", new DateOnly(2026, 12, 31), 2, 24500m,
        TradeDirection.LongCE, false, StrikeRegime.StandardBreakout,
        120m, 0.52m, 0.002m, -8m, 10m, 13.5m, 250_000, 0.002m, 65, 1.2m, 1, 20, 0.08m, 0.16m, 2.0m,
        "ATM CE");

    [Fact]
    public async Task ProposalOrchestrator_PaperMode_AutoExecutesTracksPositionAndNotifiesTelegram()
    {
        var tradingOpt = Options.Create(new TradingOptions
        {
            ExecutionMode = ExecutionMode.Paper,
            AutoExecuteInPaperMode = true,
            NotifyTelegramOnAllSignals = true,
            ProposalTtlSeconds = 180
        });
        var tgOpt = Options.Create(new TelegramOptions { OwnerChatId = 12345 });

        var dhanRest = Substitute.For<IDhanRestClient>();
        dhanRest.GetOptionChainAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<DateOnly>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new OptionChainSnapshot("NIFTY", "13", "IDX_I", new DateOnly(2026, 12, 31), 24500m, FixedUtc, []));
        dhanRest.GetFundLimitAsync(Arg.Any<CancellationToken>())
            .Returns(new FundLimitSnapshot(200_000m, 0m, 0m, 200_000m, FixedUtc));

        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.GetUpcomingOptionExpiries("NIFTY", Arg.Any<DateOnly>()).Returns([new DateOnly(2026, 12, 31)]);
        scripMaster.GetCurrentMonthFuture("NIFTY", Arg.Any<DateOnly>()).Returns(
            new ScripInstrument("50001", "NSE", "D", "FUTIDX", "NIFTY", "NIFTY DEC FUT", "NIFTY", new DateOnly(2026, 12, 31), null, null, 65, 0.05m));

        var strikeSelector = Substitute.For<IDynamicStrikeSelector>();
        strikeSelector.SelectContract(Arg.Any<SignalEvent>(), Arg.Any<OptionChainSnapshot>(), Arg.Any<OptionChainSnapshot?>(), Arg.Any<DateOnly>())
            .Returns(SampleContract());

        var ai = Substitute.For<IAiEnrichmentAgent>();
        ai.EnrichAsync(Arg.Any<SignalEvent>(), Arg.Any<SelectedContract>(), Arg.Any<CancellationToken>())
            .Returns(new AiEnrichmentResult(true, 8, ["Strong squeeze release"], false));

        TradeProposal? savedProposal = null;
        var proposalRepo = Substitute.For<ITradeProposalRepository>();
        proposalRepo.CreateAsync(Arg.Do<TradeProposal>(p => savedProposal = p), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        proposalRepo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(ci => savedProposal is null ? null : savedProposal with { Status = ProposalStatus.Notified });

        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync("NIFTY", Arg.Any<CancellationToken>()).Returns(false);
        redis.TryAcquireProposalLockAsync(Arg.Any<Guid>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(true);
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0m);

        var riskGate = Substitute.For<IPreTradeRiskGate>();
        riskGate.ValidateAsync(Arg.Any<TradeProposal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new RiskGateResult(true, "OK", 120m, 0m));

        var exec = Substitute.For<IExecutionAdapter>();
        exec.Mode.Returns(ExecutionMode.Paper);
        exec.PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>())
            .Returns(new OrderResult(true, "corr1", "PAPER-123", BrokerOrderStatus.Traded, 120m, 65));

        var monitor = Substitute.For<IPositionMonitor>();
        var telegram = Substitute.For<ITelegramHitlService>();
        telegram.SendTradeProposalAsync(Arg.Any<TradeProposal>(), Arg.Any<decimal>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>())
            .Returns(99L);

        var orch = new ProposalOrchestrator(
            dhanRest, scripMaster, strikeSelector, new PositionSizingService(Options.Create(new RiskOptions()), Options.Create(new StrategyOptions())),
            ai, proposalRepo, Substitute.For<IOrderAuditRepository>(), Substitute.For<IStrategySignalLogRepository>(),
            redis, riskGate, exec, monitor, telegram, Substitute.For<IMarketFeedSubscriptionManager>(),
            tradingOpt, tgOpt, FixedClock(), NullLogger<ProposalOrchestrator>.Instance);

        await orch.HandleSignalAsync(SampleSignal());

        // Verified: raw signal alert + auto-tracking alert sent, simulated order placed, and position registered for MTM/P&L tracking.
        await telegram.Received().SendAlertAsync(Arg.Is<string>(s => s.Contains("SIGNAL TRIGGERED")), Arg.Any<CancellationToken>());
        await telegram.Received().SendAlertAsync(Arg.Is<string>(s => s.Contains("PAPER AUTO-TRACKING") && s.Contains("Est Profit")), Arg.Any<CancellationToken>());
        await exec.Received(1).PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await monitor.Received(1).RegisterPositionAsync(Arg.Is<PositionState>(p => p.EntryPrice == 120m && p.InitialQuantity == 65), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProposalOrchestrator_LiveMode_NeverAutoExecutesEvenIfFlagEnabled()
    {
        var tradingOpt = Options.Create(new TradingOptions
        {
            ExecutionMode = ExecutionMode.Live,
            AutoExecuteInPaperMode = true,
            NotifyTelegramOnAllSignals = true
        });
        var tgOpt = Options.Create(new TelegramOptions { OwnerChatId = 12345 });

        var dhanRest = Substitute.For<IDhanRestClient>();
        dhanRest.GetOptionChainAsync(Arg.Any<int>(), Arg.Any<string>(), Arg.Any<DateOnly>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new OptionChainSnapshot("NIFTY", "13", "IDX_I", new DateOnly(2026, 12, 31), 24500m, FixedUtc, []));
        dhanRest.GetFundLimitAsync(Arg.Any<CancellationToken>())
            .Returns(new FundLimitSnapshot(200_000m, 0m, 0m, 200_000m, FixedUtc));

        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.GetUpcomingOptionExpiries("NIFTY", Arg.Any<DateOnly>()).Returns([new DateOnly(2026, 12, 31)]);

        var strikeSelector = Substitute.For<IDynamicStrikeSelector>();
        strikeSelector.SelectContract(Arg.Any<SignalEvent>(), Arg.Any<OptionChainSnapshot>(), Arg.Any<OptionChainSnapshot?>(), Arg.Any<DateOnly>())
            .Returns(SampleContract());

        var ai = Substitute.For<IAiEnrichmentAgent>();
        ai.EnrichAsync(Arg.Any<SignalEvent>(), Arg.Any<SelectedContract>(), Arg.Any<CancellationToken>())
            .Returns(new AiEnrichmentResult(true, 8, ["Strong squeeze release"], false));

        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync("NIFTY", Arg.Any<CancellationToken>()).Returns(false);

        var exec = Substitute.For<IExecutionAdapter>();
        exec.Mode.Returns(ExecutionMode.Live);

        var monitor = Substitute.For<IPositionMonitor>();
        var telegram = Substitute.For<ITelegramHitlService>();

        var orch = new ProposalOrchestrator(
            dhanRest, scripMaster, strikeSelector, new PositionSizingService(Options.Create(new RiskOptions()), Options.Create(new StrategyOptions())),
            ai, Substitute.For<ITradeProposalRepository>(), Substitute.For<IOrderAuditRepository>(), Substitute.For<IStrategySignalLogRepository>(),
            redis, Substitute.For<IPreTradeRiskGate>(), exec, monitor, telegram, Substitute.For<IMarketFeedSubscriptionManager>(),
            tradingOpt, tgOpt, FixedClock(), NullLogger<ProposalOrchestrator>.Instance);

        await orch.HandleSignalAsync(SampleSignal());

        await exec.DidNotReceive().PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await monitor.DidNotReceive().RegisterPositionAsync(Arg.Any<PositionState>(), Arg.Any<CancellationToken>());
        await telegram.Received(1).SendTradeProposalAsync(Arg.Any<TradeProposal>(), Arg.Any<decimal>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ScannerOrchestrator_SendsTelegramAndDeduplicatesScheduledAlerts()
    {
        var scanner = Substitute.For<IScanner>();
        scanner.Definition.Returns(new ScannerDefinitionInfo(
            "TEST_SCAN", "Test Scanner", "Core", "Desc", "1.0.0", true, "manual", ["Daily"], true));

        var now = new DateTimeOffset(FixedUtc, TimeSpan.Zero);
        scanner.ExecuteAsync(Arg.Any<ScannerContext>(), Arg.Any<CancellationToken>())
            .Returns(ci =>
            {
                var ctx = ci.Arg<ScannerContext>();
                var c = new ScannerCandidateResult(
                    Guid.NewGuid(), "INFY", "INFY", "LONG", 1500m, 1495m, 1505m, 1470m, 1560m, null, 2.0m,
                    new SetupScore(80, 0, 50, 70, 80, 75, 100, 0, 80, 75, "Test"),
                    null, CandidateLifecycleStage.Breakout, "CONFIRMED_TRADE_CANDIDATE",
                    "Breakout", [], [], [], "DhanHQ", DataQualityStatus.Valid, now);
                return new ScannerRunRecord(ctx.RunId, "TEST_SCAN", "Test Scanner", ctx.SessionDateIst, "1.0.0", "v1",
                    ScannerRunStatus.Completed, 1, 0, now, now, ctx.TriggerSource, ctx.TraceId, [], [c]);
            });

        var cal = Substitute.For<ITradingCalendar>();
        cal.GetLatestCompletedSession(Arg.Any<DateTimeOffset>()).Returns(new DateOnly(2026, 12, 28));
        cal.IsMarketOpen(Arg.Any<DateTimeOffset>()).Returns(true);

        var telegram = Substitute.For<ITelegramHitlService>();
        var orch = new ScannerOrchestrator(
            [scanner], Substitute.For<IUniversalRepository>(), cal,
            Substitute.For<IMarketRealtimePublisher>(), FixedClock(), NullLogger<ScannerOrchestrator>.Instance,
            telegram, Options.Create(new UniversalEngineOptions { NotifyTelegramOnScannerSignals = true, ScannerTelegramCooldownSeconds = 300 }),
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }));

        // 1st scheduled run -> notifies
        await orch.RunScannerAsync("TEST_SCAN", "scheduled");
        // 2nd identical scheduled run inside 5m cooldown -> deduplicated
        await orch.RunScannerAsync("TEST_SCAN", "scheduled");
        // Manual run -> ALWAYS notifies
        await orch.RunScannerAsync("TEST_SCAN", "manual");

        await telegram.Received(2).SendAlertAsync(Arg.Is<string>(s => s.Contains("SCANNER SIGNAL") && s.Contains("INFY")), Arg.Any<CancellationToken>());
    }
}
