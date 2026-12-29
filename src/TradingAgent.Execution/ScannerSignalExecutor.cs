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
/// Automatically executes CONFIRMED_TRADE_CANDIDATE scanner signals when AutoExecuteScannerSignals
/// is enabled in system settings.
/// - In PAPER mode: strictly simulated via PaperExecutionAdapter (ZERO orders ever sent to broker)
///   and registered in AdaptivePositionMonitor so P&L, SL/Target hits, MFE/MAE & statistics are recorded.
/// - In LIVE mode: only executes when AutoExecuteInLiveMode is ALSO true and the instrument resolves
///   cleanly in DhanHQ Scrip Master, passing through PreTradeRiskGate first.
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
    private readonly ILogger<ScannerSignalExecutor> _logger;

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
        ILogger<ScannerSignalExecutor> logger)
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
        _logger = logger;
    }

    public async Task<int> ExecuteConfirmedCandidatesAsync(ScannerRunRecord run, CancellationToken ct = default)
    {
        var cfg = _settings.Current;
        if (!cfg.AutoExecuteScannerSignals) return 0;

        // Respect mode-specific auto-execution flags strictly.
        if (cfg.ExecutionMode == ExecutionMode.Paper && !cfg.AutoExecuteInPaperMode) return 0;
        if (cfg.ExecutionMode == ExecutionMode.Live && !cfg.AutoExecuteInLiveMode) return 0;

        var executed = 0;
        var modeLabel = cfg.ExecutionMode.ToString().ToUpperInvariant();
        var nowUtc = _clock.UtcNow;
        var todayIst = IstTime.TodayIst(nowUtc);

        var actionable = run.Candidates
            .Where(c => c.TradeDecision.Equals("CONFIRMED_TRADE_CANDIDATE", StringComparison.OrdinalIgnoreCase)
                        && c.ReferencePrice is > 0m
                        && c.StopLoss is > 0m
                        && c.Target1 is > 0m)
            .ToList();

        foreach (var c in actionable)
        {
            if (_positionMonitor.OpenPositions.Any(p => p.TradingSymbol.Equals(c.Symbol, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            try
            {
                var entry = c.ReferencePrice!.Value;
                var sl = c.StopLoss!.Value;
                var t1 = c.Target1!.Value;
                var isShort = c.Direction.Contains("SHORT", StringComparison.OrdinalIgnoreCase)
                              || c.Direction.Contains("BEAR", StringComparison.OrdinalIgnoreCase)
                              || c.Direction.Contains("PE", StringComparison.OrdinalIgnoreCase);
                var direction = isShort ? TradeDirection.ShortPE : TradeDirection.LongCE;
                var riskPerUnit = Math.Abs(entry - sl);
                if (riskPerUnit <= 0m) continue;

                var scrip = _scripMaster.AllInstruments.FirstOrDefault(i =>
                    i.SymbolName.Equals(c.Symbol, StringComparison.OrdinalIgnoreCase)
                    || i.TradingSymbol.Equals(c.Symbol, StringComparison.OrdinalIgnoreCase));

                // In LIVE mode, never guess securityId — require verified Scrip Master entry.
                if (cfg.ExecutionMode == ExecutionMode.Live && scrip is null)
                {
                    _logger.LogWarning("[LIVE] Skipping scanner candidate {Symbol}: not found in DhanHQ Scrip Master", c.Symbol);
                    continue;
                }

                var securityId = scrip?.SecurityId ?? c.InstrumentId;
                var lotSize = scrip?.LotSize > 0 ? scrip.LotSize : 1;
                var riskBudget = _riskOptions.EffectiveMaxLossPerTradeInr;
                var rawLots = Math.Max(1, (int)Math.Floor(riskBudget / (riskPerUnit * lotSize)));
                var qty = rawLots * lotSize;
                var hardSlPct = Math.Clamp(riskPerUnit / entry, 0.01m, 0.90m);
                var rr = Math.Round(Math.Abs(t1 - entry) / riskPerUnit, 2);
                var maxRisk = Math.Round(riskPerUnit * qty, 2);
                var projectedProfit = Math.Round(Math.Abs(t1 - entry) * qty, 2);

                var contract = new SelectedContract(
                    securityId, c.Symbol, c.Symbol, todayIst, 1, entry, direction, false,
                    StrikeRegime.StandardBreakout, entry, 1m, 0m, 0m, 0m, 0m, 0, 0m, lotSize,
                    1m, rawLots, 60, 0.02m, hardSlPct, rr, $"Scanner {run.ScannerId}");

                var proposal = new TradeProposal(
                    Guid.NewGuid(), c.CandidateId, c.Symbol, direction, contract, qty, rawLots,
                    entry, sl, t1, sl, maxRisk, (int)Math.Round(Math.Clamp(c.Score.CombinedScore / 10m, 1m, 10m)),
                    [$"Scanner: {run.ScannerId}", c.Explanation],
                    ProposalStatus.Created, nowUtc, nowUtc.AddMinutes(5));

                await _proposalRepo.CreateAsync(proposal, ct);

                var riskResult = await _riskGate.ValidateAsync(proposal, rawLots, ct);
                if (!riskResult.Allowed)
                {
                    await _proposalRepo.UpdateStatusAsync(proposal.ProposalId, ProposalStatus.AbortedByRiskGate, riskResult.Reason, nowUtc, ct: ct);
                    continue;
                }

                var seg = scrip?.Segment.Equals("E", StringComparison.OrdinalIgnoreCase) == true
                    ? DhanExchangeSegment.NseEq
                    : DhanExchangeSegment.NseFno;
                var corrId = $"SC-{proposal.ProposalId:N}"[..24];
                var orderReq = new OrderRequest(corrId, securityId, c.Symbol, seg, OrderSide.Buy, OrderType.Market, qty, entry);

                // DynamicExecutionAdapter strictly routes PAPER -> PaperExecutionAdapter (zero broker calls).
                var orderRes = await _executionAdapter.PlaceOrderAsync(orderReq, ct);
                await _auditRepo.AddAsync(new OrderAuditRecord(
                    Guid.NewGuid(), proposal.ProposalId, corrId, orderRes.BrokerOrderId, securityId,
                    c.Symbol, OrderSide.Buy, OrderType.Market, qty, entry, 0m,
                    orderRes.AverageFillPrice, orderRes.Status, modeLabel, orderRes.ErrorMessage, _clock.UtcNow), ct);

                if (!orderRes.Succeeded)
                {
                    await _proposalRepo.UpdateStatusAsync(proposal.ProposalId, ProposalStatus.Failed, orderRes.ErrorMessage, _clock.UtcNow, ct: ct);
                    continue;
                }

                var fillPrice = orderRes.AverageFillPrice ?? entry;
                await _proposalRepo.UpdateStatusAsync(proposal.ProposalId, ProposalStatus.Filled,
                    $"Scanner auto-filled [{modeLabel}] @ ₹{fillPrice:0.00} ({orderRes.BrokerOrderId})", _clock.UtcNow, ct: ct);
                await _redis.SetLtpAsync(securityId, fillPrice, ct);

                var position = new PositionState(
                    Guid.NewGuid(), proposal.ProposalId, c.Symbol, securityId, securityId,
                    c.Symbol, direction, fillPrice, qty, qty, lotSize, sl, fillPrice, sl, t1,
                    hardSlPct, 60, 0.02m, _clock.UtcNow, null, false, false, false,
                    StrategyName: run.ScannerId,
                    ExecutionMode: modeLabel,
                    MaxRiskInr: maxRisk);

                await _positionMonitor.RegisterPositionAsync(position, ct);
                executed++;

                await _telegram.SendAlertAsync(
                    $"🤖 [{modeLabel} SCANNER EXECUTED] {run.ScannerId} — {c.Symbol}\n" +
                    $"Dir: {direction} | Qty: {qty} ({rawLots}L)\n" +
                    $"Execute: ₹{fillPrice:0.00} | Target: ₹{t1:0.00} (+₹{projectedProfit:0.00}) | SL: ₹{sl:0.00} (-₹{maxRisk:0.00}) | R:R 1:{rr:0.00}",
                    ct);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Scanner auto-execution failed for {Scanner}/{Symbol}", run.ScannerId, c.Symbol);
            }
        }

        return executed;
    }
}
