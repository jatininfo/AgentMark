using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Execution;

/// <summary>
/// Routes CONFIRMED_TRADE_CANDIDATE scanner signals through the exact same execution & approval pipeline
/// as strategies:
/// - Enforces RiskOptions.MaxOpenPositions strictly before queueing or executing.
/// - PAPER mode + AutoExecuteInPaperMode + AutoExecuteScannerSignals: executes locally via PaperExecutionAdapter ONLY (ZERO broker orders)
///   and records proposal + audit + position + P&L + stats.
/// - LIVE mode + AutoExecuteInLiveMode + AutoExecuteScannerSignals: executes via DhanLiveExecutionAdapter (PreTradeRiskGate + Scrip Master required).
/// - Otherwise (approval-required path — e.g. LIVE without auto-live, or PAPER with auto-paper off):
///   creates a HITL TradeProposal (Status = Notified), sends approval buttons to Telegram, AND surfaces it in the Dashboard Approval UI.
///   Nothing executes until the user explicitly approves in Telegram or the Dashboard.
/// </summary>
public sealed class ScannerSignalExecutor : IScannerSignalExecutor
{
    private readonly IExecutionSettingsService _settings;
    private readonly IExecutionAdapter _executionAdapter;
    private readonly IPreTradeRiskGate _riskGate;
    private readonly IPositionMonitor _positionMonitor;
    private readonly ITradeProposalRepository _proposalRepo;
    private readonly IOrderAuditRepository _auditRepo;
    private readonly IRedisStateService _redis;
    private readonly IDhanScripMasterService _scripMaster;
    private readonly ITelegramHitlService _telegram;
    private readonly RiskOptions _riskOptions;
    private readonly IClock _clock;
    private readonly IPortfolioService? _portfolioService;
    private readonly ILogger<ScannerSignalExecutor> _logger;
    private readonly IMarketFeedSubscriptionManager? _subscriptionManager;
    private readonly IMarketRealtimePublisher? _realtime;
    private readonly ISignalScoringWorkflow? _scoringWorkflow;
    private readonly IAiPerformanceFeedbackService? _aiFeedback;
    private readonly IAiGateEvaluator _aiGateEvaluator;
    private readonly bool _aiGateConfigured;
    private readonly SemaphoreSlim _slotLock = new(1, 1);

    public ScannerSignalExecutor(
        IExecutionSettingsService settings,
        IExecutionAdapter executionAdapter,
        IPreTradeRiskGate riskGate,
        IPositionMonitor positionMonitor,
        ITradeProposalRepository proposalRepo,
        IOrderAuditRepository auditRepo,
        IRedisStateService redis,
        IDhanScripMasterService scripMaster,
        ITelegramHitlService telegram,
        IOptions<RiskOptions> riskOptions,
        IClock clock,
        ILogger<ScannerSignalExecutor> logger,
        IMarketFeedSubscriptionManager? subscriptionManager = null,
        IMarketRealtimePublisher? realtime = null,
        IPortfolioService? portfolioService = null,
        ISignalScoringWorkflow? scoringWorkflow = null,
        IAiPerformanceFeedbackService? aiFeedback = null,
        IAiGateEvaluator? aiGateEvaluator = null)
    {
        _settings = settings;
        _executionAdapter = executionAdapter;
        _riskGate = riskGate;
        _positionMonitor = positionMonitor;
        _proposalRepo = proposalRepo;
        _auditRepo = auditRepo;
        _redis = redis;
        _scripMaster = scripMaster;
        _telegram = telegram;
        _riskOptions = riskOptions.Value;
        _clock = clock;
        _portfolioService = portfolioService;
        _logger = logger;
        _subscriptionManager = subscriptionManager;
        _realtime = realtime;
        _scoringWorkflow = scoringWorkflow;
        _aiFeedback = aiFeedback;
        _aiGateEvaluator = aiGateEvaluator ?? new AiGateEvaluator();
        _aiGateConfigured = aiFeedback is not null || aiGateEvaluator is not null;
    }

    public async Task<int> ExecuteConfirmedCandidatesAsync(ScannerRunRecord run, CancellationToken ct = default)
    {
        var cfg = _settings.Current;
        var modeLabel = cfg.ExecutionMode.ToString().ToUpperInvariant();
        var portfolioId = _portfolioService is null
            ? (Guid?)null
            : (await _portfolioService.GetExecutionPortfolioAsync("default", cfg.ExecutionMode, ct)).PortfolioId;
        var nowUtc = _clock.UtcNow;
        var todayIst = IstTime.TodayIst(nowUtc);

        var shouldAutoExecute = cfg.AutoExecuteScannerSignals
                                && ((cfg.ExecutionMode == ExecutionMode.Paper && cfg.AutoExecuteInPaperMode)
                                    || (cfg.ExecutionMode == ExecutionMode.Live && cfg.AutoExecuteInLiveMode));

        var confirmed = run.Candidates
            .Where(c => c.TradeDecision.Equals("CONFIRMED_TRADE_CANDIDATE", StringComparison.OrdinalIgnoreCase)
                        && c.ReferencePrice is > 0m
                        && c.StopLoss is > 0m
                        && c.Target1 is > 0m
                        && c.ReferencePrice != c.StopLoss)
            .OrderByDescending(c => c.Score.CombinedScore)
            .ToList();

        var watchActionable = run.Candidates
            .Where(c => c.TradeDecision.Equals("WATCH", StringComparison.OrdinalIgnoreCase)
                        && c.ReferencePrice is > 0m
                        && c.StopLoss is > 0m
                        && c.Target1 is > 0m
                        && c.ReferencePrice != c.StopLoss)
            .OrderByDescending(c => c.Score.CombinedScore)
            .Take(3)
            .ToList();

        var actionable = confirmed.Concat(watchActionable).ToList();

        if (actionable.Count == 0)
        {
            _logger.LogDebug("Scanner {ScannerId} had {Total} candidates but none had valid Entry/SL/Target1 for trade proposal.",
                run.ScannerId, run.CandidatesFound);
            return 0;
        }

        await _slotLock.WaitAsync(ct);
        try
        {
            // Avoid spamming duplicate proposals when an active Notified or recent (15m) proposal exists for the symbol.
            var activePendingSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var recentProposals = await _proposalRepo.GetRecentAsync(50, ct);
                foreach (var rp in recentProposals.Where(p =>
                    (p.Status == ProposalStatus.Notified && p.ExpiresAtUtc > nowUtc)
                    || (p.Status is ProposalStatus.Created or ProposalStatus.AbortedByRiskGate && p.CreatedAtUtc > nowUtc.AddMinutes(-15))))
                {
                    activePendingSymbols.Add(rp.Contract.TradingSymbol);
                }
            }
            catch
            {
                // Non-fatal; proceed with open-position dedupe only.
            }

            var processed = 0;

            foreach (var c in actionable)
            {
                // Strictly enforce RiskOptions.MaxOpenPositions before queueing or executing.
                var maxOpen = Math.Max(1, _riskOptions.MaxOpenPositions);
                if (_positionMonitor.OpenPositions.Count >= maxOpen)
                {
                    _logger.LogInformation("Skipping scanner candidate {Scanner}/{Symbol}: max open positions reached ({Open}/{Max})",
                        run.ScannerId, c.Symbol, _positionMonitor.OpenPositions.Count, maxOpen);
                    await _telegram.SendAlertAsync(
                        $"⚠️ SCANNER SIGNAL HELD ({run.ScannerId} — {c.Symbol}): Max open positions reached ({_positionMonitor.OpenPositions.Count}/{maxOpen}). Close a position or increase MaxOpenPositions in Settings to take new signals.",
                        ct);
                    break;
                }

                if (_positionMonitor.OpenPositions.Any(p => p.TradingSymbol.Equals(c.Symbol, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }
                if (activePendingSymbols.Contains(c.Symbol))
                {
                    continue;
                }

                try
                {
                    var isConfirmed = c.TradeDecision.Equals("CONFIRMED_TRADE_CANDIDATE", StringComparison.OrdinalIgnoreCase);
                    var autoExecuteThis = shouldAutoExecute && isConfirmed;
                    var res = await ProcessCandidateAsync(run.ScannerId, c, cfg, portfolioId, autoExecuteThis, activePendingSymbols, nowUtc, todayIst, ct);
                    if (res.Succeeded)
                    {
                        processed++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Scanner execution/proposal failed for {Scanner}/{Symbol}", run.ScannerId, c.Symbol);
                }
            }

            return processed;
        }
        finally
        {
            _slotLock.Release();
        }
    }

    public async Task<ScannerTradeActionResult> ExecuteOrProposeCandidateAsync(
        string scannerId,
        ScannerCandidateResult candidate,
        bool forceApproval = false,
        CancellationToken ct = default)
    {
        if (candidate.ReferencePrice is not > 0m || candidate.StopLoss is not > 0m || candidate.Target1 is not > 0m)
        {
            return new ScannerTradeActionResult(false, "Rejected", null, "Candidate is missing valid Entry, Stop Loss, or Target1.");
        }

        var cfg = _settings.Current;
        var portfolioId = _portfolioService is null
            ? (Guid?)null
            : (await _portfolioService.GetExecutionPortfolioAsync("default", cfg.ExecutionMode, ct)).PortfolioId;
        var nowUtc = _clock.UtcNow;
        var todayIst = IstTime.TodayIst(nowUtc);
        var shouldAutoExecute = !forceApproval
                                && cfg.AutoExecuteScannerSignals
                                && ((cfg.ExecutionMode == ExecutionMode.Paper && cfg.AutoExecuteInPaperMode)
                                    || (cfg.ExecutionMode == ExecutionMode.Live && cfg.AutoExecuteInLiveMode));

        await _slotLock.WaitAsync(ct);
        try
        {
            var maxOpen = Math.Max(1, _riskOptions.MaxOpenPositions);
            if (_positionMonitor.OpenPositions.Count >= maxOpen)
            {
                return new ScannerTradeActionResult(false, "Rejected", null,
                    $"Max open positions reached ({_positionMonitor.OpenPositions.Count}/{maxOpen}).");
            }

            if (_positionMonitor.OpenPositions.Any(p => p.TradingSymbol.Equals(candidate.Symbol, StringComparison.OrdinalIgnoreCase)))
            {
                return new ScannerTradeActionResult(false, "Skipped", null,
                    $"An open position already exists for {candidate.Symbol}.");
            }

            var activePendingSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var recentProposals = await _proposalRepo.GetRecentAsync(50, ct);
                foreach (var rp in recentProposals.Where(p => p.Status == ProposalStatus.Notified && p.ExpiresAtUtc > nowUtc))
                {
                    activePendingSymbols.Add(rp.Contract.TradingSymbol);
                }
            }
            catch
            {
                // Non-fatal
            }

            if (activePendingSymbols.Contains(candidate.Symbol))
            {
                return new ScannerTradeActionResult(false, "Skipped", null,
                    $"A pending approval proposal already exists for {candidate.Symbol}.");
            }

            return await ProcessCandidateAsync(scannerId, candidate, cfg, portfolioId, shouldAutoExecute, activePendingSymbols, nowUtc, todayIst, ct);
        }
        finally
        {
            _slotLock.Release();
        }
    }

    private async Task<ScannerTradeActionResult> ProcessCandidateAsync(
        string scannerId,
        ScannerCandidateResult c,
        ExecutionSettingsSnapshot cfg,
        Guid? portfolioId,
        bool shouldAutoExecute,
        HashSet<string> activePendingSymbols,
        DateTime nowUtc,
        DateOnly todayIst,
        CancellationToken ct)
    {
        var modeLabel = cfg.ExecutionMode.ToString().ToUpperInvariant();
        var maxOpen = Math.Max(1, _riskOptions.MaxOpenPositions);
        var entry = c.ReferencePrice!.Value;
        var sl = c.StopLoss!.Value;
        var t1 = c.Target1!.Value;
        var isShort = c.Direction.Contains("SHORT", StringComparison.OrdinalIgnoreCase)
                      || c.Direction.Contains("BEAR", StringComparison.OrdinalIgnoreCase)
                      || c.Direction.Contains("PE", StringComparison.OrdinalIgnoreCase);
        var direction = isShort ? TradeDirection.ShortPE : TradeDirection.LongCE;
        var riskPerUnit = Math.Abs(entry - sl);
        if (riskPerUnit <= 0m)
        {
            return new ScannerTradeActionResult(false, "Rejected", null, "Entry and Stop Loss cannot be identical.");
        }

        var scrip = _scripMaster.AllInstruments.FirstOrDefault(i =>
            i.SymbolName.Equals(c.Symbol, StringComparison.OrdinalIgnoreCase)
            || i.TradingSymbol.Equals(c.Symbol, StringComparison.OrdinalIgnoreCase));

        // In LIVE mode, never guess securityId — require verified Scrip Master entry.
        if (cfg.ExecutionMode == ExecutionMode.Live && scrip is null)
        {
            _logger.LogWarning("[LIVE] Skipping scanner candidate {Symbol}: not found in DhanHQ Scrip Master", c.Symbol);
            return new ScannerTradeActionResult(false, "Rejected", null, $"[LIVE] {c.Symbol} not found in DhanHQ Scrip Master.");
        }

        var securityId = scrip?.SecurityId ?? c.InstrumentId;
        var seg = scrip?.Segment.Equals("E", StringComparison.OrdinalIgnoreCase) == true
            ? DhanExchangeSegment.NseEq
            : DhanExchangeSegment.NseFno;
        var lotSize = scrip?.LotSize > 0 ? scrip.LotSize : 1;
        var riskBudget = _riskOptions.EffectiveMaxLossPerTradeInr;
        var lotsByRisk = (int)Math.Floor(riskBudget / (riskPerUnit * lotSize));
        var maxTradeCapital = _riskOptions.EffectiveMaxCapitalPerTradeInr;
        var perSlotCapital = Math.Min(_riskOptions.CapitalInr / maxOpen, maxTradeCapital);
        var lotsByCapital = entry * lotSize > 0m ? (int)Math.Floor(perSlotCapital / (entry * lotSize)) : lotsByRisk;
        if (lotsByCapital < 1)
        {
            return new ScannerTradeActionResult(false, "Rejected", null,
                $"1 lot/share capital ₹{entry * lotSize:N2} exceeds per-trade capital limit ₹{perSlotCapital:N2} ({_riskOptions.EffectivePerTradeCapitalPct * 100m:0.##}% max).");
        }
        var rawLots = Math.Min(lotsByRisk, lotsByCapital);
        if (rawLots < 1)
        {
            if (!_riskOptions.AllowOneLotFloorOverride)
            {
                return new ScannerTradeActionResult(false, "Rejected", null,
                    $"Calculated lots=0: 1-lot risk ₹{riskPerUnit * lotSize:N2} exceeds risk budget ₹{riskBudget:N2}.");
            }
            rawLots = 1;
        }
        var qty = rawLots * lotSize;
        var hardSlPct = Math.Clamp(riskPerUnit / entry, 0.01m, 0.90m);
        var rr = Math.Round(Math.Abs(t1 - entry) / riskPerUnit, 2);
        var maxRisk = Math.Round(riskPerUnit * qty, 2);
        var projectedProfit = Math.Round(Math.Abs(t1 - entry) * qty, 2);

        var contract = new SelectedContract(
            securityId, c.Symbol, c.Symbol, todayIst, 1, entry, direction, false,
            StrikeRegime.StandardBreakout, entry, 1m, 0m, 0m, 0m, 0m, 0, 0m, lotSize,
            1m, rawLots, 60, 0.02m, hardSlPct, rr, $"Scanner {scannerId}");

        // Step 2: AI Scoring Workflow Step (Semantic Kernel LLM with deterministic fallback).
        var aiResult = _scoringWorkflow is not null
            ? await _scoringWorkflow.ScoreScannerSignalAsync(scannerId, c, contract, ct)
            : new AiEnrichmentResult(
                true,
                ComputeConfidenceScore(c, entry, sl, t1),
                [$"Scanner: {scannerId}", c.Explanation],
                UsedFallback: true,
                FallbackReason: "ISignalScoringWorkflow not configured");

        var feedback = _aiGateConfigured && _riskOptions.AiHistoricalFeedbackEnabled && _aiFeedback is not null
            ? await _aiFeedback.GetSnapshotAsync(
                aiResult.ConfidenceScore,
                nowUtc,
                _riskOptions.AiHistoricalFeedbackLookbackTrades,
                _riskOptions.AiHistoricalFeedbackMinimumSamples,
                ct)
            : new AiPerformanceSnapshot(
                0,
                0m,
                0m,
                Math.Clamp(aiResult.ConfidenceScore, 1, 10),
                "Historical AI feedback disabled.");
        var aiGate = _aiGateConfigured
            ? _aiGateEvaluator.Evaluate(aiResult, feedback, _riskOptions)
            : new AiGateDecision(true, AiApprovalMode.Disabled, Math.Clamp(aiResult.ConfidenceScore, 1, 10),
                Math.Clamp(aiResult.ConfidenceScore, 1, 10), 0, aiResult.ApprovedForExecution,
                aiResult.UsedFallback, aiResult.Alignment, false, 0, "AI gate services not configured.");
        if (!aiGate.Allowed)
        {
            var reason = $"Scanner {scannerId} — {aiGate.Reason}";
            _logger.LogInformation("Blocking scanner proposal for {Symbol}: {Reason}", c.Symbol, reason);
            await _telegram.SendAlertAsync($"⚠️ SCANNER AI GATE BLOCKED ({c.Symbol}): {aiGate.Reason}", ct);
            return new ScannerTradeActionResult(false, "AiGateBlocked", null, reason);
        }

        // Approval-required path (LIVE safe default, or PAPER with auto-paper off, or forceApproval):
        // Create HITL proposal (Status = Notified) and ask user in Telegram + Dashboard UI.
        if (!shouldAutoExecute)
        {
            string? portfolioWarning = null;
            if (_portfolioService is not null && portfolioId.HasValue)
            {
                try
                {
                    if (!await _portfolioService.CanOpenPositionAsync(portfolioId.Value, "default", maxRisk, ct))
                    {
                        var summary = await _portfolioService.GetSummaryAsync(portfolioId.Value, "default", ct);
                        portfolioWarning = summary is null
                            ? "⚠️ Portfolio buying power / risk cap is low — deposit funds on Portfolio tab before approving."
                            : $"⚠️ Portfolio '{summary.Name}' buying power ₹{summary.AvailableBuyingPowerInr:N2} < required ₹{maxRisk:N2} — deposit funds on Portfolio tab before approving.";
                    }
                }
                catch { /* Non-fatal */ }
            }

            var ttlMinutes = cfg.ExecutionMode == ExecutionMode.Live ? 5 : 15;
            var rationaleList = new List<string>(aiResult.SummaryRationale);
            if (!rationaleList.Any(r => r.Contains(scannerId, StringComparison.OrdinalIgnoreCase)))
            {
                rationaleList.Insert(0, $"Scanner: {scannerId}");
            }
            if (portfolioWarning is not null)
            {
                rationaleList.Add(portfolioWarning);
            }
            var hitlProposal = new TradeProposal(
                Guid.NewGuid(), c.CandidateId, c.Symbol, direction, contract, qty, rawLots,
                entry, sl, t1, sl, maxRisk, aiResult.ConfidenceScore,
                rationaleList,
                ProposalStatus.Created, nowUtc, nowUtc.AddMinutes(ttlMinutes),
                 PortfolioId: portfolioId,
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

            await _proposalRepo.CreateAsync(hitlProposal, ct);
            await _redis.SetLtpAsync(securityId, entry, ct);
            var dailyPnl = await _redis.GetDailyPnlAsync(todayIst, ct);
            var msgId = await _telegram.SendTradeProposalAsync(hitlProposal, 0m, dailyPnl, ct);
            var notes = portfolioWarning is null
                ? $"Awaiting approval [{modeLabel}] — Scanner {scannerId} (AI {aiResult.ConfidenceScore}/10)"
                : $"Awaiting approval [{modeLabel}] — Scanner {scannerId} (AI {aiResult.ConfidenceScore}/10) | {portfolioWarning}";
            await _proposalRepo.UpdateStatusAsync(hitlProposal.ProposalId, ProposalStatus.Notified,
                notes, telegramMessageId: msgId, ct: ct);
            if (_realtime is not null)
            {
                try { await _realtime.PublishAsync("Proposals", "ProposalChanged", new { hitlProposal.ProposalId, status = "Notified" }, ct); } catch { }
            }
            if (portfolioWarning is not null)
            {
                await _telegram.SendAlertAsync($"⚠️ ACTION REQUIRED ({scannerId} — {c.Symbol}): {portfolioWarning}", ct);
            }

            activePendingSymbols.Add(c.Symbol);
            _logger.LogInformation("[{Mode} HITL] Queued scanner proposal {ProposalId} for {Scanner}/{Symbol} (AI {Score}/10) awaiting Telegram/UI approval",
                modeLabel, hitlProposal.ProposalId, scannerId, c.Symbol, aiResult.ConfidenceScore);
            return new ScannerTradeActionResult(true, "QueuedForApproval", hitlProposal.ProposalId,
                portfolioWarning is null
                    ? $"Queued [{modeLabel}] approval for {c.Symbol} (AI {aiResult.ConfidenceScore}/10, Telegram + Dashboard)."
                    : $"Queued [{modeLabel}] approval for {c.Symbol} (AI {aiResult.ConfidenceScore}/10), but {portfolioWarning}");
        }

        // Auto-execution path (must transition to Notified BEFORE PreTradeRiskGate check).
        var autoRationale = new List<string>(aiResult.SummaryRationale);
        if (!autoRationale.Any(r => r.Contains(scannerId, StringComparison.OrdinalIgnoreCase)))
        {
            autoRationale.Insert(0, $"Scanner: {scannerId}");
        }
        var proposal = new TradeProposal(
            Guid.NewGuid(), c.CandidateId, c.Symbol, direction, contract, qty, rawLots,
            entry, sl, t1, sl, maxRisk, aiResult.ConfidenceScore,
            autoRationale,
            ProposalStatus.Notified, nowUtc, nowUtc.AddMinutes(5),
             PortfolioId: portfolioId,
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
        await _proposalRepo.UpdateStatusAsync(proposal.ProposalId, ProposalStatus.Notified, "Auto-evaluating scanner setup", ct: ct);

        var riskResult = await _riskGate.ValidateAsync(proposal, rawLots, ct);
        if (!riskResult.Allowed)
        {
            await _proposalRepo.UpdateStatusAsync(proposal.ProposalId, ProposalStatus.AbortedByRiskGate, riskResult.Reason, nowUtc, ct: ct);
            if (_realtime is not null)
            {
                try { await _realtime.PublishAsync("Proposals", "ProposalChanged", new { proposal.ProposalId, status = "AbortedByRiskGate", reason = riskResult.Reason }, ct); } catch { }
            }
            await _telegram.SendAlertAsync($"⚠️ SCANNER TRADE BLOCKED ({scannerId} — {c.Symbol}): {riskResult.Reason}", ct);
            return new ScannerTradeActionResult(false, "Rejected", proposal.ProposalId, riskResult.Reason);
        }

        var corrId = $"SC-{proposal.ProposalId:N}"[..24];
        var orderReq = new OrderRequest(corrId, securityId, c.Symbol, seg, OrderSide.Buy, OrderType.Market, qty, entry);

        // DynamicExecutionAdapter strictly routes PAPER -> PaperExecutionAdapter (zero broker calls).
        var orderRes = await _executionAdapter.PlaceOrderAsync(orderReq, ct);
        await _auditRepo.AddAsync(new OrderAuditRecord(
            Guid.NewGuid(), proposal.ProposalId, corrId, orderRes.BrokerOrderId, securityId,
            c.Symbol, OrderSide.Buy, OrderType.Market, qty, entry, 0m,
            orderRes.AverageFillPrice, orderRes.Status, modeLabel, orderRes.ErrorMessage, _clock.UtcNow,
            proposal.PortfolioId), ct);

        if (!orderRes.Succeeded)
        {
            await _proposalRepo.UpdateStatusAsync(proposal.ProposalId, ProposalStatus.Failed, orderRes.ErrorMessage, _clock.UtcNow, ct: ct);
            return new ScannerTradeActionResult(false, "Rejected", proposal.ProposalId, orderRes.ErrorMessage ?? "Order failed");
        }

        var fillPrice = orderRes.AverageFillPrice ?? entry;
        await _proposalRepo.UpdateStatusAsync(proposal.ProposalId, ProposalStatus.Filled,
            $"Scanner auto-filled [{modeLabel}] @ ₹{fillPrice:0.00} ({orderRes.BrokerOrderId})", _clock.UtcNow, ct: ct);
        await _redis.SetLtpAsync(securityId, fillPrice, ct);

        var position = new PositionState(
            Guid.NewGuid(), proposal.ProposalId, c.Symbol, securityId, securityId,
            c.Symbol, direction, fillPrice, qty, qty, lotSize, sl, fillPrice, sl, t1,
            hardSlPct, 60, 0.02m, _clock.UtcNow, null, false, false, false,
            StrategyName: scannerId,
            ExecutionMode: modeLabel,
            MaxRiskInr: maxRisk,
            PortfolioId: proposal.PortfolioId);

        await _positionMonitor.RegisterPositionAsync(position, ct);

        // Subscribe live ticks for this newly opened scanner position so MTM/SL/Target stay live.
        if (_subscriptionManager is not null && scrip is not null)
        {
            try
            {
                await _subscriptionManager.SubscribeAsync([(seg, securityId)], requestCode: seg == DhanExchangeSegment.NseEq ? 17 : 21, ct);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Live feed subscription failed for scanner position {Symbol}", c.Symbol);
            }
        }

        await _telegram.SendAlertAsync(
            $"🤖 [{modeLabel} SCANNER EXECUTED] {scannerId} — {c.Symbol}\n" +
            $"Dir: {direction} | Qty: {qty} ({rawLots}L)\n" +
            $"Execute: ₹{fillPrice:0.00} | Target: ₹{t1:0.00} (+₹{projectedProfit:0.00}) | SL: ₹{sl:0.00} (-₹{maxRisk:0.00}) | R:R 1:{rr:0.00}",
            ct);

        return new ScannerTradeActionResult(true, "AutoExecuted", proposal.ProposalId,
            $"Auto-executed [{modeLabel}] {c.Symbol} @ ₹{fillPrice:0.00} ({rawLots}L)");
    }

    public static int ComputeConfidenceScore(ScannerCandidateResult candidate, decimal entry, decimal sl, decimal target1)
    {
        var score = candidate.Score;
        var baseTen = score.CombinedScore / 10m;
        var risk = Math.Abs(entry - sl);
        var reward = Math.Abs(target1 - entry);
        var rr = risk > 0m ? reward / risk : 1m;

        var adjustment = 0m;
        if (score.VolumeScore >= 75m) adjustment += 0.6m;
        else if (score.VolumeScore < 35m) adjustment -= 0.5m;

        if (score.LiquidityScore >= 80m) adjustment += 0.4m;
        else if (score.LiquidityScore < 40m) adjustment -= 0.5m;

        if (score.DataCoveragePct >= 90m) adjustment += 0.3m;
        else if (score.DataCoveragePct < 65m) adjustment -= 0.6m;

        if (rr >= 2.0m) adjustment += 0.5m;
        else if (rr < 1.2m) adjustment -= 0.5m;

        if (candidate.Quality == DataQualityStatus.Provisional) adjustment -= 0.5m;

        return (int)Math.Clamp(Math.Round(baseTen + adjustment, MidpointRounding.AwayFromZero), 1m, 10m);
    }
}
