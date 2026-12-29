using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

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
    private readonly IClock _clock;
    private readonly ILogger<ProposalOrchestrator> _logger;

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
        ILogger<ProposalOrchestrator> logger)
    {
        _dhanRestClient = dhanRestClient;
        _scripMaster = scripMaster;
        _strikeSelector = strikeSelector;
        _sizingService = sizingService;
        _aiAgent = aiAgent;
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
        _clock = clock;
        _logger = logger;
    }

    public async Task HandleSignalAsync(SignalEvent signal, CancellationToken ct = default)
    {
        var nowUtc = _clock.UtcNow;
        var todayIst = IstTime.TodayIst(nowUtc);

        if (_tradingOptions.NotifyTelegramOnAllSignals)
        {
            var istStr = IstTime.ToIst(nowUtc).ToString("HH:mm:ss");
            await _telegram.SendAlertAsync(
                $"📡 SIGNAL TRIGGERED [{_tradingOptions.ExecutionMode}] — {signal.StrategyName}\n" +
                $"Underlying: {signal.Underlying} | Direction: {signal.Direction}\n" +
                $"Futures: ₹{signal.FuturesPrice:0.00} | Struct SL: ₹{signal.StructuralSlFutures:0.00} | VWAP: ₹{signal.SessionVwap:0.00}\n" +
                $"RVOL: {signal.Rvol:0.00}x | VIX: {signal.IndiaVix:0.00} ({signal.Vix5DaySlope:+0.00;-0.00;0.00})\n" +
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

        var contract = _strikeSelector.SelectContract(signal, currentChain, nextChain, todayIst);
        if (contract is null)
        {
            await LogAndNotifySkippedAsync(signal, "STRIKE_SELECTOR", "No contract passed DynamicStrikeSelector gates", ct);
            return;
        }

        // Invoke Semantic Kernel AI enrichment ONLY after deterministic signal & strike selection.
        var aiResult = await _aiAgent.EnrichAsync(signal, contract, ct);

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
            nowUtc.AddSeconds(_tradingOptions.ProposalTtlSeconds));

        await _proposalRepo.CreateAsync(proposal, ct);
        await LogSignalOutcomeAsync(signal, true, "PASSED", $"Selected {contract.TradingSymbol} ({contract.Regime})", proposal.ProposalId, ct);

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

        // Strictly PAPER mode ONLY: auto-enter simulated trade so live MTM & realized P&L are calculated automatically.
        if (_tradingOptions.ExecutionMode == ExecutionMode.Paper
            && _executionAdapter.Mode == ExecutionMode.Paper
            && _tradingOptions.AutoExecuteInPaperMode)
        {
            _logger.LogInformation(
                "[PAPER] Auto-executing proposal {ProposalId} ({Symbol}, {Qty} qty, est T1 profit ₹{EstProfit:0.00})",
                proposal.ProposalId, contract.TradingSymbol, qty, projectedT1Profit);

            await HandleUserDecisionAsync(proposal.ProposalId, approved: true, halfQuantity: false, _telegramOptions.OwnerChatId, ct);

            await _telegram.SendAlertAsync(
                $"🤖 [PAPER AUTO-TRACKING] {contract.TradingSymbol}\n" +
                $"Qty: {qty} ({contract.RecommendedLots}L) @ ~₹{entryPrice:0.00}\n" +
                $"Hard SL: ₹{hardSlPrice:0.00} (Risk: -₹{maxRisk:0.00}) | T1: ₹{target1Price:0.00} (Est Profit: +₹{projectedT1Profit:0.00})\n" +
                $"Live MTM & Realized P&L will update on ticks, SL/T1/9-EMA exit, and 15:15 EOD square-off.",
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

            var riskResult = await _riskGate.ValidateAsync(proposal, requestedLots, ct);
            if (!riskResult.Allowed)
            {
                await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.AbortedByRiskGate, riskResult.Reason, nowUtc, ct: ct);
                if (proposal.TelegramMessageId.HasValue)
                {
                    await _telegram.UpdateProposalMessageAsync(proposal.TelegramMessageId.Value, $"⛔ ABORTED BY RISK GATE: {riskResult.Reason}", ct);
                }
                return;
            }

            await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.Approved, $"Approved ({requestedLots} lots)", nowUtc, ct: ct);
            await _proposalRepo.UpdateStatusAsync(proposalId, ProposalStatus.Executing, ct: ct);

            var orderRequest = new OrderRequest(
                proposalId.ToString("N")[..24],
                proposal.Contract.SecurityId,
                proposal.Contract.TradingSymbol,
                DhanExchangeSegment.NseFno,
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
            var futuresSecurityId = _scripMaster.GetCurrentMonthFuture(proposal.Underlying, IstTime.TodayIst(_clock.UtcNow))?.SecurityId ?? string.Empty;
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
                StrategyName: "VSqueezeOptionStrategy",
                ExecutionMode: execMode,
                MaxRiskInr: scaledMaxRisk);

            await _positionMonitor.RegisterPositionAsync(position, ct);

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
            await _redis.ReleaseProposalLockAsync(proposalId, ct);
        }
    }

    private async Task LogAndNotifySkippedAsync(SignalEvent signal, string gateStage, string reason, CancellationToken ct)
    {
        await LogSignalOutcomeAsync(signal, false, gateStage, reason, null, ct);
        if (_tradingOptions.NotifyTelegramOnAllSignals)
        {
            await _telegram.SendAlertAsync(
                $"ℹ️ Signal Skipped ({signal.Underlying} {signal.Direction} @ {gateStage}): {reason}",
                ct);
        }
    }

    private Task LogSignalOutcomeAsync(SignalEvent signal, bool passed, string gateStage, string reason, Guid? proposalId, CancellationToken ct) =>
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
            _tradingOptions.ExecutionMode.ToString().ToUpperInvariant(),
            signal.SessionVwap,
            signal.Ema20,
            signal.SqueezeBarsCount,
            signal.CandleClosePosition,
            signal.Atr5m,
            proposalId), ct);
}
