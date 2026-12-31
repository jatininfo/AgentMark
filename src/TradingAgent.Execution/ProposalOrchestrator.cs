using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Execution;

public sealed class ProposalOrchestrator : IProposalOrchestrator
{
    private readonly IDhanRestClient _dhanRestClient;
    private readonly IDhanScripMasterService _scripMaster;
    private readonly IDynamicStrikeSelector _strikeSelector;
    private readonly PositionSizingService _sizingService;
    private readonly IAiEnrichmentAgent _aiAgent;
    private readonly ITradeProposalRepository _proposalRepo;
    private readonly IOrderAuditRepository _auditRepo;
    private readonly IStrategySignalLogRepository _signalLogRepo;
    private readonly IRedisStateService _redis;
    private readonly IPreTradeRiskGate _riskGate;
    private readonly IExecutionAdapter _executionAdapter;
    private readonly IPositionMonitor _positionMonitor;
    private readonly ITelegramHitlService _telegram;
    private readonly IMarketFeedSubscriptionManager _subscriptionManager;
    private readonly TradingOptions _tradingOptions;
    private readonly TelegramOptions _telegramOptions;
    private readonly IExecutionSettingsService? _executionSettings;
    private readonly IMarketRealtimePublisher? _realtime;
    private readonly IClock _clock;
    private readonly IPortfolioService? _portfolioService;
    private readonly ISignalScoringWorkflow? _scoringWorkflow;
    private readonly RiskOptions _riskOptions;
    private readonly IAiPerformanceFeedbackService? _aiFeedback;
    private readonly IAiGateEvaluator _aiGateEvaluator;
    private readonly ILogger<ProposalOrchestrator> _logger;
    private readonly SemaphoreSlim _slotLock = new(1, 1);

    public ProposalOrchestrator(
        IDhanRestClient dhanRestClient,
        IDhanScripMasterService scripMaster,
        IDynamicStrikeSelector strikeSelector,
        PositionSizingService sizingService,
        IAiEnrichmentAgent aiAgent,
        ITradeProposalRepository proposalRepo,
        IOrderAuditRepository auditRepo,
        IStrategySignalLogRepository signalLogRepo,
        IRedisStateService redis,
        IPreTradeRiskGate riskGate,
        IExecutionAdapter executionAdapter,
        IPositionMonitor positionMonitor,
        ITelegramHitlService telegram,
        IMarketFeedSubscriptionManager subscriptionManager,
        IOptions<TradingOptions> tradingOptions,
        IOptions<TelegramOptions> telegramOptions,
        IClock clock,
        ILogger<ProposalOrchestrator> logger,
        IExecutionSettingsService? executionSettings = null,
        IMarketRealtimePublisher? realtime = null,
        IPortfolioService? portfolioService = null,
        ISignalScoringWorkflow? scoringWorkflow = null,
        IAiPerformanceFeedbackService? aiFeedback = null,
        IAiGateEvaluator? aiGateEvaluator = null,
        IOptions<RiskOptions>? riskOptions = null)
    {
        _dhanRestClient = dhanRestClient;
        _scripMaster = scripMaster;
        _strikeSelector = strikeSelector;
        _sizingService = sizingService;
        _aiAgent = aiAgent;
        _scoringWorkflow = scoringWorkflow;
        _proposalRepo = proposalRepo;
        _auditRepo = auditRepo;
        _signalLogRepo = signalLogRepo;
        _redis = redis;
        _riskGate = riskGate;
        _executionAdapter = executionAdapter;
        _positionMonitor = positionMonitor;
        _telegram = telegram;
        _subscriptionManager = subscriptionManager;
        _tradingOptions = tradingOptions.Value;
        _telegramOptions = telegramOptions.Value;
        _executionSettings = executionSettings;
        _realtime = realtime;
        _clock = clock;
        _portfolioService = portfolioService;
        _riskOptions = riskOptions?.Value ?? new RiskOptions();
        _aiFeedback = aiFeedback;
        _aiGateEvaluator = aiGateEvaluator ?? new AiGateEvaluator();
        _logger = logger;
    }

    private ExecutionMode ActiveMode => _executionSettings?.Current.ExecutionMode ?? _tradingOptions.ExecutionMode;
    private bool AutoPaperEnabled => _executionSettings?.Current.AutoExecuteInPaperMode ?? _tradingOptions.AutoExecuteInPaperMode;
    private bool AutoLiveEnabled => _executionSettings?.Current.AutoExecuteInLiveMode ?? _tradingOptions.AutoExecuteInLiveMode;
    private bool NotifyAllSignals => _executionSettings?.Current.NotifyTelegramOnAllSignals ?? _tradingOptions.NotifyTelegramOnAllSignals;

    public async Task HandleSignalAsync(SignalEvent signal, CancellationToken ct = default)
    {
        var nowUtc = _clock.UtcNow;
        var todayIst = IstTime.TodayIst(nowUtc);
        var mode = ActiveMode;
        var executionPortfolio = _portfolioService is null
            ? null
            : await _portfolioService.GetExecutionPortfolioAsync("default", mode, ct);

        var futRisk = Math.Abs(signal.FuturesPrice - signal.StructuralSlFutures);
        var futTarget = signal.Direction == TradeDirection.LongCE
            ? signal.FuturesPrice + (futRisk * 2.0m)
            : signal.FuturesPrice - (futRisk * 2.0m);

        if (NotifyAllSignals)
        {
            var istStr = IstTime.ToIst(nowUtc).ToString("HH:mm:ss");
            await _telegram.SendAlertAsync(
                $"📡 SIGNAL TRIGGERED [{mode}] — {signal.StrategyName}\n" +
                $"Underlying: {signal.Underlying} | Direction: {signal.Direction}\n" +
                $"Futures Execute: ₹{signal.FuturesPrice:0.00} | Target (2R): ₹{futTarget:0.00} | SL: ₹{signal.StructuralSlFutures:0.00}\n" +
                $"VWAP: ₹{signal.SessionVwap:0.00} | RVOL: {signal.Rvol:0.00}x | VIX: {signal.IndiaVix:0.00} ({signal.Vix5DaySlope:+0.00;-0.00;0.00})\n" +
                $"OI: {signal.OiCatalystReason}\n" +
                $"Time: {istStr} IST",
                ct);
        }

        var (halted, haltReason) = await _redis.GetSystemHaltedAsync(ct);
        if (halted)
        {
            await LogAndNotifySkippedAsync(signal, "SYSTEM_HALT", $"System halted: {haltReason}", ct);
            return;
        }

        if (await _redis.IsInCooldownAsync(signal.Underlying, ct))
        {
            await LogAndNotifySkippedAsync(signal, "COOLDOWN", "Symbol in cooldown", ct);
            return;
        }

        // Fetch active & next weekly option chain from DhanHQ.
        var underlyingScrip = int.TryParse(_tradingOptions.PrimarySpotSecurityId, out var id) ? id : 13;
        var expiries = _scripMaster.GetUpcomingOptionExpiries(signal.Underlying, todayIst);
        if (expiries.Count == 0)
        {
            expiries = await _dhanRestClient.GetOptionExpiryListAsync(underlyingScrip, _tradingOptions.PrimarySpotSegment, ct);
        }

        if (expiries.Count == 0)
        {
            await LogAndNotifySkippedAsync(signal, "EXPIRY", "No upcoming option expiries found", ct);
            return;
        }

        var currentChain = await _dhanRestClient.GetOptionChainAsync(underlyingScrip, _tradingOptions.PrimarySpotSegment, expiries[0], signal.Underlying, ct);
        OptionChainSnapshot? nextChain = null;
        if (expiries.Count > 1 && IstTime.TradingDaysBetween(todayIst, expiries[0]) < 2)
        {
            nextChain = await _dhanRestClient.GetOptionChainAsync(underlyingScrip, _tradingOptions.PrimarySpotSegment, expiries[1], signal.Underlying, ct);
        }

        var selection = _strikeSelector.SelectContractWithDiagnostics(signal, currentChain, nextChain, todayIst);
        if (selection is null)
        {
            var fallback = _strikeSelector.SelectContract(signal, currentChain, nextChain, todayIst);
            selection = new StrikeSelectionResult(fallback, fallback is null ? "No contract passed DynamicStrikeSelector gates" : null);
        }
        if (selection.Contract is null)
        {
            await LogAndNotifySkippedAsync(signal, "STRIKE_SELECTOR", selection.FailureReason ?? "No contract passed DynamicStrikeSelector gates", ct);
            return;
        }
        var contract = selection.Contract;

        // Step 2: AI Scoring Workflow Step (Semantic Kernel LLM with deterministic fallback).
        var aiResult = _scoringWorkflow is not null
            ? await _scoringWorkflow.ScoreStrategySignalAsync(signal, contract, ct)
            : await _aiAgent.EnrichAsync(signal, contract, ct);

        var feedback = _riskOptions.AiHistoricalFeedbackEnabled && _aiFeedback is not null
            ? await _aiFeedback.GetSnapshotAsync(
                aiResult.ConfidenceScore,
                nowUtc,
                _riskOptions.AiHistoricalFeedbackLookbackTrades,
                _riskOptions.AiHistoricalFeedbackMinimumSamples,
                ct)
            : new AiPerformanceSnapshot(0, 0m, 0m, Math.Clamp(aiResult.ConfidenceScore, 1, 10), "Historical AI feedback disabled.");
        var aiGate = _aiGateEvaluator.Evaluate(aiResult, feedback, _riskOptions);
        if (!aiGate.Allowed)
        {
            await LogAndNotifySkippedAsync(signal, "AI_GATE", aiGate.Reason, ct);
            return;
        }

        var entryPrice = contract.Ltp;
        var hardSlPrice = Math.Round(entryPrice * (1m - contract.HardSlPct), 2);
        var target1Price = Math.Round(entryPrice * (1m + contract.HardSlPct * contract.TargetOneRrRatio), 2);
        var qty = contract.RecommendedLots * contract.LotSize;
        var maxRisk = _sizingService.CalculateMaxRiskInr(entryPrice, contract.HardSlPct, contract.RecommendedLots, contract.LotSize);
        var projectedT1Profit = Math.Round((target1Price - entryPrice) * qty, 2);

        var proposal = new TradeProposal(
            Guid.NewGuid(),
            signal.SignalId,
            signal.Underlying,
            signal.Direction,
            contract,
            qty,
            contract.RecommendedLots,
            entryPrice,
            hardSlPrice,
            target1Price,
            signal.StructuralSlFutures,
            maxRisk,
            aiResult.ConfidenceScore,
            aiResult.SummaryRationale,
            ProposalStatus.Created,
            nowUtc,
             nowUtc.AddSeconds(_tradingOptions.ProposalTtlSeconds),
              PortfolioId: executionPortfolio?.PortfolioId,
              AiApprovalMode: aiGate.Mode,
              AiCalibratedScore: aiGate.CalibratedScore,
              AiMinimumScore: aiGate.MinimumScore,
              AiApprovedForExecution: aiGate.AiApproved,
              AiUsedFallback: aiGate.UsedFallback,
              AiAlignment: aiGate.Alignment,
              AiDisagreement: aiGate.Disagreement,
              AiHistoricalSampleCount: aiGate.HistoricalSampleCount,
              AiGateReason: aiGate.Reason,
              AiGateAllowed: aiGate.Allowed);

        await _proposalRepo.CreateAsync(proposal, ct);
        await LogSignalOutcomeAsync(
            signal, true, "PASSED", $"Selected {contract.TradingSymbol} ({contract.Regime}) | AI {aiResult.ConfidenceScore}/10",
            proposal.ProposalId, entryPrice, hardSlPrice, target1Price, contract.TargetOneRrRatio, ct);

        // Subscribe live feed to selected option contract for slippage checks & position monitoring.
        await _subscriptionManager.SubscribeAsync([(DhanExchangeSegment.NseFno, contract.SecurityId)], requestCode: 21, ct);
        await _redis.SetLtpAsync(contract.SecurityId, entryPrice, ct);

        decimal availableMargin = 0m;
        try
        {
            var funds = await _dhanRestClient.GetFundLimitAsync(ct);
            availableMargin = funds.AvailableBalance;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not fetch fundlimit for Telegram card enrichment");
        }

        var dailyPnl = await _redis.GetDailyPnlAsync(todayIst, ct);
        var msgId = await _telegram.SendTradeProposalAsync(proposal, availableMargin, dailyPnl, ct);
        await _proposalRepo.UpdateStatusAsync(proposal.ProposalId, ProposalStatus.Notified, telegramMessageId: msgId, ct: ct);
        if (_realtime is not null)
        {
            try { await _realtime.PublishAsync("Proposals", "ProposalChanged", new { proposal.ProposalId, status = "Notified" }, ct); } catch { }
        }

        // Setting-driven auto-execution:
        // - PAPER mode: executes via PaperExecutionAdapter ONLY (NEVER sends broker orders) when AutoExecuteInPaperMode = true.
        // - LIVE mode: executes via DhanLiveExecutionAdapter (full PreTradeRiskGate) ONLY when AutoExecuteInLiveMode = true.
        var shouldAutoExecutePaper = mode == ExecutionMode.Paper
                                     && _executionAdapter.Mode == ExecutionMode.Paper
                                     && AutoPaperEnabled;
        var shouldAutoExecuteLive = mode == ExecutionMode.Live
                                    && _executionAdapter.Mode == ExecutionMode.Live
                                    && AutoLiveEnabled;

        if (shouldAutoExecutePaper || shouldAutoExecuteLive)
        {
            var tag = shouldAutoExecuteLive ? "LIVE AUTO-EXECUTED" : "PAPER AUTO-TRACKING";
            _logger.LogInformation(
                "[{Tag}] Auto-executing proposal {ProposalId} ({Symbol}, {Qty} qty, Entry ₹{Entry:0.00}, SL ₹{Sl:0.00}, T1 ₹{T1:0.00}, est T1 profit ₹{EstProfit:0.00})",
                tag, proposal.ProposalId, contract.TradingSymbol, qty, entryPrice, hardSlPrice, target1Price, projectedT1Profit);

            await HandleUserDecisionAsync(proposal.ProposalId, approved: true, halfQuantity: false, _telegramOptions.OwnerChatId, ct);

            await _telegram.SendAlertAsync(
                $"🤖 [{tag}] {contract.TradingSymbol}\n" +
                $"Qty: {qty} ({contract.RecommendedLots}L) | Execute: ~₹{entryPrice:0.00}\n" +
                $"Hard SL: ₹{hardSlPrice:0.00} (Risk: -₹{maxRisk:0.00}) | Target 1: ₹{target1Price:0.00} (Est Profit: +₹{projectedT1Profit:0.00})\n" +
                (shouldAutoExecuteLive
                    ? "Order submitted to DhanHQ after PreTradeRiskGate passed. Live MTM & P&L tracking active."
                    : "Simulated order only (NOT sent to broker). Live MTM, realized P&L & statistics tracking active."),
                ct);
        }
    }

    public async Task HandleUserDecisionAsync(Guid proposalId, bool approved, bool halfQuantity, long fromChatId, CancellationToken ct = default)
    {
        if (fromChatId != _telegramOptions.OwnerChatId)
        {
            _logger.LogWarning("Rejected unauthorized Telegram decision from chatId={ChatId}", fromChatId);
            return;
        }

        // Distributed Redis idempotency lock preventing double-tap duplicate orders.
        if (!await _redis.TryAcquireProposalLockAsync(proposalId, TimeSpan.FromSeconds(30), ct))
        {
            _logger.LogInformation("Ignoring duplicate tap for locked proposalId={ProposalId}", proposalId);
            return;
        }

        try
        {
            var proposal = await _proposalRepo.GetByIdAsync(proposalId, ct);
            if (proposal is null) return;

            var nowUtc = _clock.UtcNow;
            if (!approved)
            {
                if (proposal.Status == ProposalStatus.Notified)
                {
                    await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.Rejected, "Rejected by owner", nowUtc, ct: ct);
                    if (proposal.TelegramMessageId.HasValue)
                    {
                        await _telegram.UpdateProposalMessageAsync(proposal.TelegramMessageId.Value, $"❌ REJECTED by owner ({proposal.Contract.TradingSymbol})", ct);
                    }
                }
                return;
            }

            if (nowUtc > proposal.ExpiresAtUtc && proposal.Status == ProposalStatus.Notified)
            {
                await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.Expired, "TTL expired before approval", nowUtc, ct: ct);
                if (proposal.TelegramMessageId.HasValue)
                {
                    await _telegram.UpdateProposalMessageAsync(proposal.TelegramMessageId.Value, $"⌛ EXPIRED ({proposal.Contract.TradingSymbol})", ct);
                }
                return;
            }

            var requestedLots = halfQuantity ? Math.Max(1, proposal.Lots / 2) : proposal.Lots;
            var requestedQty = requestedLots * proposal.Contract.LotSize;

            await _slotLock.WaitAsync(ct);
            try
            {
                var riskResult = await _riskGate.ValidateAsync(proposal, requestedLots, ct);
                if (!riskResult.Allowed)
                {
                    await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.AbortedByRiskGate, riskResult.Reason, nowUtc, ct: ct);
                    if (_realtime is not null)
                    {
                        try { await _realtime.PublishAsync("Proposals", "ProposalChanged", new { proposalId, status = "AbortedByRiskGate", reason = riskResult.Reason }, ct); } catch { }
                    }
                    if (proposal.TelegramMessageId.HasValue)
                    {
                        await _telegram.UpdateProposalMessageAsync(proposal.TelegramMessageId.Value, $"⛔ ACTION REQUIRED ({proposal.Contract.TradingSymbol}): {riskResult.Reason}", ct);
                    }
                    await _telegram.SendAlertAsync($"⚠️ TRADE BLOCKED ({proposal.Contract.TradingSymbol}): {riskResult.Reason}", ct);
                    return;
                }

                await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.Approved, $"Approved ({requestedLots} lots)", nowUtc, ct: ct);
                await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.Executing, ct: ct);

                var scripInfo = _scripMaster.GetBySecurityId(proposal.Contract.SecurityId);
                var orderSegment = scripInfo?.Segment.Equals("E", StringComparison.OrdinalIgnoreCase) == true
                    ? DhanExchangeSegment.NseEq
                    : DhanExchangeSegment.NseFno;
                var strategyName = ResolveStrategyName(proposal);

                var orderRequest = new OrderRequest(
                    proposalId.ToString("N")[..24],
                    proposal.Contract.SecurityId,
                    proposal.Contract.TradingSymbol,
                    orderSegment,
                    OrderSide.Buy,
                    OrderType.Market,
                    requestedQty,
                    riskResult.CurrentLtp ?? proposal.EntryPrice);

                var orderResult = await _executionAdapter.PlaceOrderAsync(orderRequest, ct);
                await _auditRepo.AddAsync(new OrderAuditRecord(
                    Guid.NewGuid(),
                    proposalId,
                    orderRequest.CorrelationId,
                    orderResult.BrokerOrderId,
                    orderRequest.SecurityId,
                    orderRequest.TradingSymbol,
                    orderRequest.Side,
                    orderRequest.OrderType,
                    orderRequest.Quantity,
                    orderRequest.Price,
                    0m,
                    orderResult.AverageFillPrice,
                    orderResult.Status,
                    _executionAdapter.Mode.ToString().ToUpperInvariant(),
                    orderResult.ErrorMessage,
                    _clock.UtcNow), ct);

                if (!orderResult.Succeeded)
                {
                    await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.Failed, orderResult.ErrorMessage, _clock.UtcNow, ct: ct);
                    if (proposal.TelegramMessageId.HasValue)
                    {
                        await _telegram.UpdateProposalMessageAsync(proposal.TelegramMessageId.Value, $"⚠️ ORDER FAILED: {orderResult.ErrorMessage}", ct);
                    }
                    return;
                }

                var fillPrice = orderResult.AverageFillPrice ?? riskResult.CurrentLtp ?? proposal.EntryPrice;
                var hardSlPrice = Math.Round(fillPrice * (1m - proposal.Contract.HardSlPct), 2);
                var target1Price = Math.Round(fillPrice * (1m + proposal.Contract.HardSlPct * proposal.Contract.TargetOneRrRatio), 2);

                await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.Filled, $"Filled @ ₹{fillPrice:0.00} ({orderResult.BrokerOrderId})", _clock.UtcNow, ct: ct);

                var execMode = _executionAdapter.Mode.ToString().ToUpperInvariant();
                var scaledMaxRisk = proposal.Lots > 0
                    ? Math.Round(proposal.MaxRiskInr * requestedLots / proposal.Lots, 2)
                    : _sizingService.CalculateMaxRiskInr(fillPrice, proposal.Contract.HardSlPct, requestedLots, proposal.Contract.LotSize);
                var futuresSecurityId = orderSegment == DhanExchangeSegment.NseEq
                    ? proposal.Contract.SecurityId
                    : (_scripMaster.GetCurrentMonthFuture(proposal.Underlying, IstTime.TodayIst(_clock.UtcNow))?.SecurityId ?? string.Empty);
                var position = new PositionState(
                    Guid.NewGuid(),
                    proposalId,
                    proposal.Underlying,
                    futuresSecurityId,
                    proposal.Contract.SecurityId,
                    proposal.Contract.TradingSymbol,
                    proposal.Direction,
                    fillPrice,
                    requestedQty,
                    requestedQty,
                    proposal.Contract.LotSize,
                    proposal.StructuralSlFutures,
                    proposal.StructuralSlFutures,
                    hardSlPrice,
                    target1Price,
                    proposal.Contract.HardSlPct,
                    proposal.Contract.TimeStopMinutes,
                    proposal.Contract.TimeStopTargetPct,
                    _clock.UtcNow,
                    null,
                    false,
                    false,
                    false,
                    StrategyName: strategyName,
                    ExecutionMode: execMode,
                     MaxRiskInr: scaledMaxRisk,
                     PortfolioId: proposal.PortfolioId);

                await _positionMonitor.RegisterPositionAsync(position, ct);

                // Ensure the filled option/equity contract is subscribed for live ticks.
                try
                {
                    await _subscriptionManager.SubscribeAsync([(orderSegment, position.OptionSecurityId)], requestCode: 21, ct);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Live feed subscription failed for approved position {Symbol}", position.TradingSymbol);
                }

                if (proposal.TelegramMessageId.HasValue)
                {
                    await _telegram.UpdateProposalMessageAsync(
                        proposal.TelegramMessageId.Value,
                        $"✅ FILLED [{_executionAdapter.Mode}]: {proposal.Contract.TradingSymbol}\nQty: {requestedQty} ({requestedLots} lots) @ ₹{fillPrice:0.00}\nHard SL: ₹{hardSlPrice:0.00} | T1: ₹{target1Price:0.00}",
                        ct);
                }
            }
            finally
            {
                _slotLock.Release();
            }
        }
        finally
        {
            await _redis.ReleaseProposalLockAsync(proposalId, ct);
        }
    }

    private async Task LogAndNotifySkippedAsync(SignalEvent signal, string gateStage, string reason, CancellationToken ct)
    {
        var futRisk = Math.Abs(signal.FuturesPrice - signal.StructuralSlFutures);
        var futTarget = signal.Direction == TradeDirection.LongCE
            ? signal.FuturesPrice + (futRisk * 2.0m)
            : signal.FuturesPrice - (futRisk * 2.0m);
        await LogSignalOutcomeAsync(signal, false, gateStage, reason, null, signal.FuturesPrice, signal.StructuralSlFutures, futTarget, futRisk > 0m ? 2.0m : 0m, ct);
        if (NotifyAllSignals)
        {
            await _telegram.SendAlertAsync(
                $"ℹ️ Signal Skipped ({signal.Underlying} {signal.Direction} @ {gateStage}): {reason}",
                ct);
        }
    }

    private Task LogSignalOutcomeAsync(
        SignalEvent signal,
        bool passed,
        string gateStage,
        string reason,
        Guid? proposalId,
        decimal executePrice,
        decimal stopLossPrice,
        decimal targetPrice,
        decimal riskRewardRatio,
        CancellationToken ct) =>
        _signalLogRepo.AddAsync(new StrategySignalLogRecord(
            Guid.NewGuid(),
            signal.SignalId,
            signal.StrategyName,
            signal.Underlying,
            signal.Direction,
            signal.FuturesPrice,
            signal.Rvol,
            signal.IndiaVix,
            signal.Vix5DaySlope,
            passed,
            reason,
            _clock.UtcNow,
            gateStage,
            ActiveMode.ToString().ToUpperInvariant(),
            signal.SessionVwap,
            signal.Ema20,
            signal.SqueezeBarsCount,
            signal.CandleClosePosition,
            signal.Atr5m,
            proposalId,
            Math.Round(executePrice, 2),
            Math.Round(stopLossPrice, 2),
            Math.Round(targetPrice, 2),
            Math.Round(riskRewardRatio, 2)), ct);

    private static string ResolveStrategyName(TradeProposal proposal)
    {
        var reason = proposal.Contract.SelectionReason;
        if (!string.IsNullOrWhiteSpace(reason) && reason.StartsWith("Scanner ", StringComparison.OrdinalIgnoreCase))
        {
            return reason["Scanner ".Length..].Trim();
        }
        var rationale = proposal.AiRationale.FirstOrDefault(r => r.StartsWith("Scanner:", StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(rationale))
        {
            return rationale["Scanner:".Length..].Trim();
        }
        return "VSqueezeOptionStrategy";
    }
}
