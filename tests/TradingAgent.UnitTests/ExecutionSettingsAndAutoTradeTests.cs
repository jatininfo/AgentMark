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

public sealed class ExecutionSettingsAndAutoTradeTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 29, 4, 30, 0, DateTimeKind.Utc); // 10:00 IST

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
    public async Task DynamicExecutionAdapter_PaperMode_NeverCallsBroker()
    {
        var settings = new ExecutionSettingsService(
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }),
            FixedClock(), NullLogger<ExecutionSettingsService>.Instance);

        var redis = Substitute.For<IRedisStateService>();
        redis.GetLtpAsync("60001", Arg.Any<CancellationToken>()).Returns(125m);
        var dhanRest = Substitute.For<IDhanRestClient>();

        var paper = new PaperExecutionAdapter(redis, NullLogger<PaperExecutionAdapter>.Instance);
        var live = new DhanLiveExecutionAdapter(dhanRest, NullLogger<DhanLiveExecutionAdapter>.Instance);
        var adapter = new DynamicExecutionAdapter(settings, paper, live);

        var res = await adapter.PlaceOrderAsync(new OrderRequest("C1", "60001", "NIFTY 24500 CE", DhanExchangeSegment.NseFno, OrderSide.Buy, OrderType.Market, 65, 120m));
        Assert.True(res.Succeeded);
        Assert.StartsWith("PAPER-", res.BrokerOrderId);
        Assert.Equal(125m, res.AverageFillPrice);
        await dhanRest.DidNotReceive().PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());

        // Switching runtime setting to LIVE routes subsequent orders to broker
        dhanRest.PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>())
            .Returns(new OrderResult(true, "C2", "DHAN-777", BrokerOrderStatus.Traded, 126m, 65));
        await settings.UpdateAsync(executionMode: ExecutionMode.Live);

        var liveRes = await adapter.PlaceOrderAsync(new OrderRequest("C2", "60001", "NIFTY 24500 CE", DhanExchangeSegment.NseFno, OrderSide.Buy, OrderType.Market, 65, 126m));
        Assert.True(liveRes.Succeeded);
        Assert.Equal("DHAN-777", liveRes.BrokerOrderId);
        await dhanRest.Received(1).PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProposalOrchestrator_LiveMode_AutoExecutesOnlyWhenSettingEnabled_AndLogsPrices()
    {
        var tradingOpt = Options.Create(new TradingOptions
        {
            ExecutionMode = ExecutionMode.Live,
            AutoExecuteInLiveMode = true,
            NotifyTelegramOnAllSignals = true,
            ProposalTtlSeconds = 180
        });
        var settings = new ExecutionSettingsService(tradingOpt, FixedClock(), NullLogger<ExecutionSettingsService>.Instance);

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
            .Returns(new AiEnrichmentResult(true, 8, ["ok"], false));

        TradeProposal? savedProposal = null;
        var proposalRepo = Substitute.For<ITradeProposalRepository>();
        proposalRepo.CreateAsync(Arg.Do<TradeProposal>(p => savedProposal = p), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        proposalRepo.GetByIdAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(_ => savedProposal is null ? null : savedProposal with { Status = ProposalStatus.Notified });

        StrategySignalLogRecord? loggedSignal = null;
        var signalRepo = Substitute.For<IStrategySignalLogRepository>();
        signalRepo.AddAsync(Arg.Do<StrategySignalLogRecord>(r => loggedSignal = r), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync("NIFTY", Arg.Any<CancellationToken>()).Returns(false);
        redis.TryAcquireProposalLockAsync(Arg.Any<Guid>(), Arg.Any<TimeSpan>(), Arg.Any<CancellationToken>()).Returns(true);
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0m);

        var riskGate = Substitute.For<IPreTradeRiskGate>();
        riskGate.ValidateAsync(Arg.Any<TradeProposal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new RiskGateResult(true, "OK", 120m, 0m));

        var exec = Substitute.For<IExecutionAdapter>();
        exec.Mode.Returns(ExecutionMode.Live);
        exec.PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>())
            .Returns(new OrderResult(true, "c1", "DHAN-LIVE-1", BrokerOrderStatus.Traded, 120m, 65));

        var monitor = Substitute.For<IPositionMonitor>();
        var telegram = Substitute.For<ITelegramHitlService>();
        telegram.SendTradeProposalAsync(Arg.Any<TradeProposal>(), Arg.Any<decimal>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>())
            .Returns(42L);

        var orch = new ProposalOrchestrator(
            dhanRest, scripMaster, strikeSelector,
            new PositionSizingService(Options.Create(new RiskOptions()), Options.Create(new StrategyOptions())),
            ai, proposalRepo, Substitute.For<IOrderAuditRepository>(), signalRepo,
            redis, riskGate, exec, monitor, telegram, Substitute.For<IMarketFeedSubscriptionManager>(),
            tradingOpt, Options.Create(new TelegramOptions { OwnerChatId = 99 }), FixedClock(),
            NullLogger<ProposalOrchestrator>.Instance, settings);

        await orch.HandleSignalAsync(SampleSignal());

        Assert.NotNull(loggedSignal);
        Assert.Equal(120m, loggedSignal!.ExecutePrice);
        Assert.Equal(100.8m, loggedSignal.StopLossPrice);
        Assert.Equal(158.4m, loggedSignal.TargetPrice);
        Assert.Equal(2.0m, loggedSignal.RiskRewardRatio);
        await exec.Received(1).PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await monitor.Received(1).RegisterPositionAsync(Arg.Any<PositionState>(), Arg.Any<CancellationToken>());
        await telegram.Received().SendAlertAsync(Arg.Is<string>(s => s.Contains("LIVE AUTO-EXECUTED")), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ScannerSignalExecutor_PaperMode_SimulatesWithoutBrokerAndRegistersPosition()
    {
        var settings = new ExecutionSettingsService(
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper, AutoExecuteInPaperMode = true, AutoExecuteScannerSignals = true }),
            FixedClock(), NullLogger<ExecutionSettingsService>.Instance);

        var redis = Substitute.For<IRedisStateService>();
        redis.GetLtpAsync("INFY", Arg.Any<CancellationToken>()).Returns(1500m);
        var paper = new PaperExecutionAdapter(redis, NullLogger<PaperExecutionAdapter>.Instance);
        var dhanRest = Substitute.For<IDhanRestClient>();
        var adapter = new DynamicExecutionAdapter(settings, paper, new DhanLiveExecutionAdapter(dhanRest, NullLogger<DhanLiveExecutionAdapter>.Instance));

        var riskGate = Substitute.For<IPreTradeRiskGate>();
        riskGate.ValidateAsync(Arg.Any<TradeProposal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new RiskGateResult(true, "OK", 1500m, 0m));

        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());
        var auditRepo = Substitute.For<IOrderAuditRepository>();

        var executor = new ScannerSignalExecutor(
            settings, adapter, riskGate, monitor,
            Substitute.For<ITradeProposalRepository>(), auditRepo, redis,
            Substitute.For<IDhanScripMasterService>(), Substitute.For<ITelegramHitlService>(),
            Options.Create(new RiskOptions { CapitalInr = 200_000m, MaxRiskPerTradePct = 0.015m }),
            FixedClock(), NullLogger<ScannerSignalExecutor>.Instance);

        var now = new DateTimeOffset(FixedUtc, TimeSpan.Zero);
        var candidate = new ScannerCandidateResult(
            Guid.NewGuid(), "INFY", "INFY", "LONG", 1500m, 1495m, 1505m, 1470m, 1560m, null, 2.0m,
            new SetupScore(85, 0, 50, 80, 80, 80, 100, 0, 85, 80, "Breakout"),
            null, CandidateLifecycleStage.Breakout, "CONFIRMED_TRADE_CANDIDATE",
            "Breakout", [], [], [], "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid, now);
        var run = new ScannerRunRecord(Guid.NewGuid(), "NSE_EOD", "EOD Scanner", new DateOnly(2026, 12, 29),
            "1.0", "v1", ScannerRunStatus.Completed, 1, 0, now, now, "manual", "t1", [], [candidate]);

        var count = await executor.ExecuteConfirmedCandidatesAsync(run);

        Assert.Equal(1, count);
        await dhanRest.DidNotReceive().PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await auditRepo.Received(1).AddAsync(Arg.Is<OrderAuditRecord>(a => a.ExecutionMode == "PAPER" && a.BrokerOrderId!.StartsWith("PAPER-")), Arg.Any<CancellationToken>());
        await monitor.Received(1).RegisterPositionAsync(
            Arg.Is<PositionState>(p => p.StrategyName == "NSE_EOD" && p.ExecutionMode == "PAPER" && p.HardSlPrice == 1470m && p.Target1Price == 1560m),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteOrProposeCandidateAsync_WhenForceApprovalTrue_QueuesHitlTelegramAndDashboardWithoutExecuting()
    {
        var settingsSvc = new ExecutionSettingsService(
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper, AutoExecuteInPaperMode = true, AutoExecuteScannerSignals = true }),
            FixedClock(), NullLogger<ExecutionSettingsService>.Instance);

        var adapter = Substitute.For<IExecutionAdapter>();
        var proposalRepo = Substitute.For<ITradeProposalRepository>();
        proposalRepo.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<TradeProposal>());
        var telegram = Substitute.For<ITelegramHitlService>();
        telegram.SendTradeProposalAsync(Arg.Any<TradeProposal>(), Arg.Any<decimal>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>()).Returns(42L);
        var realtime = Substitute.For<IMarketRealtimePublisher>();
        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());

        var executor = new ScannerSignalExecutor(
            settingsSvc, adapter, Substitute.For<IPreTradeRiskGate>(), monitor,
            proposalRepo, Substitute.For<IOrderAuditRepository>(), Substitute.For<IRedisStateService>(),
            Substitute.For<IDhanScripMasterService>(), telegram,
            Options.Create(new RiskOptions { CapitalInr = 200_000m, MaxRiskPerTradePct = 0.015m, MaxOpenPositions = 5 }),
            FixedClock(), NullLogger<ScannerSignalExecutor>.Instance, realtime: realtime);

        var now = new DateTimeOffset(FixedUtc, TimeSpan.Zero);
        var candidate = new ScannerCandidateResult(
            Guid.NewGuid(), "RELIANCE", "RELIANCE", "LONG", 2900m, 2890m, 2910m, 2850m, 3000m, null, 2.0m,
            new SetupScore(78, 0, 50, 75, 75, 75, 90, 0, 80, 78, "Breakout"),
            null, CandidateLifecycleStage.Watch, "WATCH",
            "Watch candidate", [], [], [], "NSE_MCP_LIVE", DataQualityStatus.Valid, now);

        var res = await executor.ExecuteOrProposeCandidateAsync("VCP_SCAN", candidate, forceApproval: true);

        Assert.True(res.Succeeded);
        Assert.Equal("QueuedForApproval", res.Action);
        Assert.NotNull(res.ProposalId);
        await adapter.DidNotReceive().PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await telegram.Received(1).SendTradeProposalAsync(Arg.Is<TradeProposal>(p => p.Contract.TradingSymbol == "RELIANCE"), 0m, 0m, Arg.Any<CancellationToken>());
        await proposalRepo.Received(1).UpdateStatusAsync(res.ProposalId!.Value, ProposalStatus.Notified, Arg.Any<string>(), telegramMessageId: 42L, ct: Arg.Any<CancellationToken>());
        await realtime.Received(1).PublishAsync("Proposals", "ProposalChanged", Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteOrProposeCandidateAsync_WhenPaperAutoExecuteOn_ExecutesDirectlyInPaperMode()
    {
        var settingsSvc = new ExecutionSettingsService(
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper, AutoExecuteInPaperMode = true, AutoExecuteScannerSignals = true }),
            FixedClock(), NullLogger<ExecutionSettingsService>.Instance);

        var dhanRest = Substitute.For<IDhanRestClient>();
        var redis = Substitute.For<IRedisStateService>();
        redis.GetLtpAsync("TCS", Arg.Any<CancellationToken>()).Returns(4100m);
        var adapter = new DynamicExecutionAdapter(
            settingsSvc,
            new PaperExecutionAdapter(redis, NullLogger<PaperExecutionAdapter>.Instance),
            new DhanLiveExecutionAdapter(dhanRest, NullLogger<DhanLiveExecutionAdapter>.Instance));
        var riskGate = Substitute.For<IPreTradeRiskGate>();
        riskGate.ValidateAsync(Arg.Any<TradeProposal>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(new RiskGateResult(true, "OK", 4100m, 0m));
        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());
        var proposalRepo = Substitute.For<ITradeProposalRepository>();
        proposalRepo.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<TradeProposal>());

        var executor = new ScannerSignalExecutor(
            settingsSvc, adapter, riskGate, monitor,
            proposalRepo, Substitute.For<IOrderAuditRepository>(), redis,
            Substitute.For<IDhanScripMasterService>(), Substitute.For<ITelegramHitlService>(),
            Options.Create(new RiskOptions { CapitalInr = 200_000m, MaxRiskPerTradePct = 0.015m, MaxOpenPositions = 5 }),
            FixedClock(), NullLogger<ScannerSignalExecutor>.Instance);

        var now = new DateTimeOffset(FixedUtc, TimeSpan.Zero);
        var candidate = new ScannerCandidateResult(
            Guid.NewGuid(), "TCS", "TCS", "LONG", 4100m, 4090m, 4110m, 4040m, 4220m, null, 2.0m,
            new SetupScore(84, 0, 50, 80, 80, 80, 95, 0, 84, 82, "ORB"),
            null, CandidateLifecycleStage.Breakout, "CONFIRMED_TRADE_CANDIDATE",
            "ORB Breakout", [], [], [], "DhanHQ", DataQualityStatus.Valid, now);

        var res = await executor.ExecuteOrProposeCandidateAsync("ORB_SCAN", candidate, forceApproval: false);

        Assert.True(res.Succeeded);
        Assert.Equal("AutoExecuted", res.Action);
        await dhanRest.DidNotReceive().PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await monitor.Received(1).RegisterPositionAsync(
            Arg.Is<PositionState>(p => p.TradingSymbol == "TCS" && p.StrategyName == "ORB_SCAN" && p.ExecutionMode == "PAPER"),
            Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ExecuteConfirmedCandidatesAsync_WatchCandidateWithValidPrices_QueuesHitlApproval()
    {
        var settingsSvc = new ExecutionSettingsService(
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper, AutoExecuteInPaperMode = true, AutoExecuteScannerSignals = true }),
            FixedClock(), NullLogger<ExecutionSettingsService>.Instance);

        var adapter = Substitute.For<IExecutionAdapter>();
        var proposalRepo = Substitute.For<ITradeProposalRepository>();
        proposalRepo.GetRecentAsync(Arg.Any<int>(), Arg.Any<CancellationToken>()).Returns(Array.Empty<TradeProposal>());
        var telegram = Substitute.For<ITelegramHitlService>();
        telegram.SendTradeProposalAsync(Arg.Any<TradeProposal>(), Arg.Any<decimal>(), Arg.Any<decimal>(), Arg.Any<CancellationToken>()).Returns(99L);
        var realtime = Substitute.For<IMarketRealtimePublisher>();
        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());

        var executor = new ScannerSignalExecutor(
            settingsSvc, adapter, Substitute.For<IPreTradeRiskGate>(), monitor,
            proposalRepo, Substitute.For<IOrderAuditRepository>(), Substitute.For<IRedisStateService>(),
            Substitute.For<IDhanScripMasterService>(), telegram,
            Options.Create(new RiskOptions { CapitalInr = 200_000m, MaxRiskPerTradePct = 0.015m, MaxOpenPositions = 5 }),
            FixedClock(), NullLogger<ScannerSignalExecutor>.Instance, realtime: realtime);

        var now = new DateTimeOffset(FixedUtc, TimeSpan.Zero);
        var watchCandidate = new ScannerCandidateResult(
            Guid.NewGuid(), "HDFCBANK", "HDFCBANK", "LONG", 1650m, 1645m, 1655m, 1620m, 1710m, null, 2.0m,
            new SetupScore(74, 0, 50, 72, 72, 72, 85, 0, 76, 74, "52W Recovery"),
            null, CandidateLifecycleStage.Discovery, "WATCH",
            "52W recovery", [], [], [], "NSE_MCP_BHAVCOPY", DataQualityStatus.Provisional, now);
        var run = new ScannerRunRecord(Guid.NewGuid(), "RECOVERY_52W", "52W Recovery", new DateOnly(2026, 12, 29),
            "1.0", "v1", ScannerRunStatus.Partial, 1, 0, now, now, "manual", "t1", [], [watchCandidate]);

        var count = await executor.ExecuteConfirmedCandidatesAsync(run);

        Assert.Equal(1, count);
        await adapter.DidNotReceive().PlaceOrderAsync(Arg.Any<OrderRequest>(), Arg.Any<CancellationToken>());
        await telegram.Received(1).SendTradeProposalAsync(Arg.Is<TradeProposal>(p => p.Contract.TradingSymbol == "HDFCBANK"), 0m, 0m, Arg.Any<CancellationToken>());
        await realtime.Received(1).PublishAsync("Proposals", "ProposalChanged", Arg.Any<object>(), Arg.Any<CancellationToken>());
    }
}
