using System.Collections.Concurrent;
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
/// Manages open positions after fill: Dual Stop-Loss (Futures structural + Hard option SL),
/// Adaptive Time Stop (15m/20m), Target 1 (50% + Breakeven), 9 EMA Runner Trail,
/// 15:15 IST Hard Square-Off, symbol cooldown, and daily drawdown circuit breaker.
/// </summary>
public sealed class AdaptivePositionMonitor : IPositionMonitor
{
    private readonly IExecutionAdapter _executionAdapter;
    private readonly IPositionRepository _positionRepository;
    private readonly IOrderAuditRepository _auditRepository;
    private readonly IRedisStateService _redis;
    private readonly ITelegramHitlService _telegram;
    private readonly RiskOptions _riskOptions;
    private readonly DhanOptions _dhanOptions;
    private readonly TradingOptions _tradingOptions;
    private readonly IClock _clock;
    private readonly ILogger<AdaptivePositionMonitor> _logger;
    private readonly IMarketFeedSubscriptionManager? _subscriptionManager;
    private readonly IDhanScripMasterService? _scripMaster;
    private readonly IMarketRealtimePublisher? _realtime;

    private readonly ConcurrentDictionary<Guid, PositionState> _positions = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _positionLocks = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _lastMfeDbSyncUtc = new();
    private readonly ConcurrentDictionary<Guid, DateTime> _lastSignalRPushUtc = new();
    private readonly ConcurrentDictionary<string, DateTime> _lastTickUtc = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, decimal> _lastLtp = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<PositionState> OpenPositions => _positions.Values.Where(p => !p.IsClosed).ToList();

    public AdaptivePositionMonitor(
        IExecutionAdapter executionAdapter,
        IPositionRepository positionRepository,
        IOrderAuditRepository auditRepository,
        IRedisStateService redis,
        ITelegramHitlService telegram,
        IOptions<RiskOptions> riskOptions,
        IOptions<DhanOptions> dhanOptions,
        IOptions<TradingOptions> tradingOptions,
        IClock clock,
        ILogger<AdaptivePositionMonitor> logger,
        IMarketFeedSubscriptionManager? subscriptionManager = null,
        IDhanScripMasterService? scripMaster = null,
        IMarketRealtimePublisher? realtime = null)
    {
        _executionAdapter = executionAdapter;
        _positionRepository = positionRepository;
        _auditRepository = auditRepository;
        _redis = redis;
        _telegram = telegram;
        _riskOptions = riskOptions.Value;
        _dhanOptions = dhanOptions.Value;
        _tradingOptions = tradingOptions.Value;
        _clock = clock;
        _logger = logger;
        _subscriptionManager = subscriptionManager;
        _scripMaster = scripMaster;
        _realtime = realtime;
    }

    public async Task<PositionProtectionUpdateResult> UpdateProtectionLevelsAsync(
        Guid positionId,
        decimal? stopLoss,
        decimal? target,
        CancellationToken ct = default)
    {
        if (!_positions.TryGetValue(positionId, out var position) || position.IsClosed)
        {
            return new(false, "Open position not found.");
        }

        var gate = _positionLocks.GetOrAdd(positionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (!_positions.TryGetValue(positionId, out var current) || current.IsClosed)
            {
                return new(false, "Open position not found.");
            }

            var nextSl = stopLoss ?? current.HardSlPrice;
            var nextTarget = target ?? current.Target1Price;
            var shortSpot = IsShortSpot(current);
            var valid = shortSpot
                ? nextTarget > 0m && nextTarget < current.EntryPrice && current.EntryPrice < nextSl
                : nextSl > 0m && nextSl < current.EntryPrice && current.EntryPrice < nextTarget;
            if (!valid)
            {
                return new(false, shortSpot
                    ? "For this short position, target must be below entry and stop loss above entry."
                    : "Stop loss must be below entry and target above entry.");
            }

            if (!string.IsNullOrWhiteSpace(current.BrokerHardSlOrderId) && _executionAdapter.Mode == ExecutionMode.Live)
            {
                var slOrderType = _dhanOptions.UseStopLossLimitOnOptions ? OrderType.StopLoss : OrderType.StopLossMarket;
                var limitPrice = slOrderType == OrderType.StopLoss
                    ? Math.Max(0.05m, Math.Round(nextSl * (1m - _dhanOptions.StopLossLimitBufferPct), 2))
                    : 0m;
                var modify = await _executionAdapter.ModifyOrderAsync(
                    current.BrokerHardSlOrderId,
                    slOrderType,
                    current.RemainingQuantity,
                    limitPrice,
                    nextSl,
                    ct);
                if (!modify.Succeeded)
                {
                    return new(false, $"Broker stop-loss modification failed: {modify.ErrorMessage ?? "unknown error"}.");
                }
            }

            var updated = current with { HardSlPrice = nextSl, Target1Price = nextTarget };
            _positions[positionId] = updated;
            await _positionRepository.UpsertAsync(updated, ct);
            await PublishPositionChangedAsync("protection-updated", updated, GetLastLtp(updated.OptionSecurityId) ?? updated.EntryPrice, ct);
            return new(true, "Stop loss and target updated.", updated);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task RehydrateAsync(CancellationToken ct = default)
    {
        var open = await _positionRepository.GetOpenPositionsAsync(ct);
        var toSubscribe = new List<(DhanExchangeSegment Segment, string SecurityId)>();
        foreach (var pos in open)
        {
            _positions[pos.PositionId] = pos;
            if (!string.IsNullOrWhiteSpace(pos.OptionSecurityId))
            {
                toSubscribe.Add((ResolveSegment(pos.OptionSecurityId), pos.OptionSecurityId));
            }
        }

        if (_subscriptionManager is not null && toSubscribe.Count > 0)
        {
            try
            {
                await _subscriptionManager.SubscribeAsync(toSubscribe.Distinct().ToList(), requestCode: 21, ct);
                _logger.LogInformation("Re-subscribed {Count} rehydrated open position(s) to live market feed", toSubscribe.Count);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not re-subscribe rehydrated open positions to live feed");
            }
        }

        _logger.LogInformation("Rehydrated {Count} open positions from PostgreSQL", open.Count);
    }

    public async Task RegisterPositionAsync(PositionState position, CancellationToken ct = default)
    {
        var updated = position;
        var segment = ResolveSegment(position.OptionSecurityId);

        // Place broker-resident hard premium SL order immediately after entry fill.
        var slOrderType = _dhanOptions.UseStopLossLimitOnOptions ? OrderType.StopLoss : OrderType.StopLossMarket;
        var limitPrice = slOrderType == OrderType.StopLoss
            ? Math.Max(0.05m, Math.Round(position.HardSlPrice * (1m - _dhanOptions.StopLossLimitBufferPct), 2))
            : 0m;

        var slRequest = new OrderRequest(
            $"SL-{position.PositionId:N}"[..24],
            position.OptionSecurityId,
            position.TradingSymbol,
            segment,
            OrderSide.Sell,
            slOrderType,
            position.RemainingQuantity,
            limitPrice,
            position.HardSlPrice);

        var slResult = await _executionAdapter.PlaceOrderAsync(slRequest, ct);
        await LogAuditAsync(position.ProposalId, position.PortfolioId, slRequest, slResult, position.ExecutionMode, ct);

        if (slResult.Succeeded && !string.IsNullOrWhiteSpace(slResult.BrokerOrderId))
        {
            updated = position with { BrokerHardSlOrderId = slResult.BrokerOrderId };
        }

        _positions[updated.PositionId] = updated;
        _lastLtp[updated.OptionSecurityId] = updated.EntryPrice;
        await _positionRepository.UpsertAsync(updated, ct);
        await PublishPositionChangedAsync("opened", updated, updated.EntryPrice, ct);
    }

    public DateTime? GetLastTickUtc(string securityId) =>
        _lastTickUtc.TryGetValue(securityId, out var ts) ? ts : null;

    public decimal? GetLastLtp(string securityId) =>
        _lastLtp.TryGetValue(securityId, out var ltp) ? ltp : null;

    public async Task OnOptionTickAsync(Tick tick, CancellationToken ct = default)
    {
        if (tick.Ltp > 0m)
        {
            _lastLtp[tick.SecurityId] = tick.Ltp;
            _lastTickUtc[tick.SecurityId] = tick.LastTradedTimeUtc == default ? _clock.UtcNow : tick.LastTradedTimeUtc;
        }

        var matching = _positions.Values
            .Where(p => !p.IsClosed && p.OptionSecurityId == tick.SecurityId)
            .ToList();

        foreach (var pos in matching)
        {
            var gate = _positionLocks.GetOrAdd(pos.PositionId, _ => new SemaphoreSlim(1, 1));
            if (!await gate.WaitAsync(0, ct)) continue;
            try
            {
                if (!_positions.TryGetValue(pos.PositionId, out var current) || current.IsClosed) continue;

                // Track intra-trade MFE (best unrealized %) and MAE (worst unrealized %).
                if (current.EntryPrice > 0m)
                {
                    var signedDelta = IsShortSpot(current) ? current.EntryPrice - tick.Ltp : tick.Ltp - current.EntryPrice;
                    var excursionPct = Math.Round(signedDelta / current.EntryPrice * 100m, 2);
                    var newMfe = Math.Max(current.MaxFavorableExcursionPct, excursionPct);
                    var newMae = Math.Min(current.MaxAdverseExcursionPct, excursionPct);
                    if (newMfe != current.MaxFavorableExcursionPct || newMae != current.MaxAdverseExcursionPct)
                    {
                        current = current with { MaxFavorableExcursionPct = newMfe, MaxAdverseExcursionPct = newMae };
                        _positions[current.PositionId] = current;

                        var nowUtc = _clock.UtcNow;
                        if (!_lastMfeDbSyncUtc.TryGetValue(current.PositionId, out var lastSync) || (nowUtc - lastSync).TotalSeconds >= 10)
                        {
                            _lastMfeDbSyncUtc[current.PositionId] = nowUtc;
                            await _positionRepository.UpsertAsync(current, ct);
                        }
                    }
                }

                // Throttled SignalR push (<= 1/sec per position) so live MTM & LTP update in real time.
                var pushNow = _clock.UtcNow;
                if (_realtime is not null
                    && (!_lastSignalRPushUtc.TryGetValue(current.PositionId, out var lastPush) || (pushNow - lastPush).TotalSeconds >= 1))
                {
                    _lastSignalRPushUtc[current.PositionId] = pushNow;
                    await PublishPositionChangedAsync("tick", current, tick.Ltp, ct);
                }

                // 1. Check Hard Premium SL (backup for broker-resident SL and primary trigger in Paper mode).
                var hardSlHit = IsShortSpot(current) ? tick.Ltp >= current.HardSlPrice : tick.Ltp <= current.HardSlPrice;
                if (hardSlHit)
                {
                    var reason = current.IsBreakevenMoved ? ExitReason.BreakevenStop : ExitReason.HardPremiumStopLoss;
                    await CloseRemainingAsync(current, tick.Ltp, reason, ct);
                    continue;
                }

                // 2. Check Target 1 (50% partial exit + move SL to breakeven).
                var target1Hit = IsShortSpot(current) ? tick.Ltp <= current.Target1Price : tick.Ltp >= current.Target1Price;
                if (!current.IsTarget1Hit && target1Hit)
                {
                    await ExecuteTargetOneScalingAsync(current, tick.Ltp, ct);
                    continue;
                }

                // 3. Check Adaptive Time Stop (15m/20m).
                if (!current.IsTarget1Hit)
                {
                    var elapsed = _clock.UtcNow - current.OpenedAtUtc;
                    if (elapsed >= TimeSpan.FromMinutes(current.TimeStopMinutes))
                    {
                        var signedDelta = IsShortSpot(current) ? current.EntryPrice - tick.Ltp : tick.Ltp - current.EntryPrice;
                        var returnPct = current.EntryPrice > 0m ? signedDelta / current.EntryPrice : 0m;
                        if (returnPct < current.TimeStopTargetPct)
                        {
                            _logger.LogInformation("Adaptive Time Stop triggered for {Symbol} after {Mins:0.0}m (return {Ret:+0.00;-0.00}% < {Req:+0.00}%)",
                                current.TradingSymbol, elapsed.TotalMinutes, returnPct * 100m, current.TimeStopTargetPct * 100m);
                            await CloseRemainingAsync(current, tick.Ltp, ExitReason.AdaptiveTimeStop, ct);
                        }
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }

    public async Task OnFuturesCandleCloseAsync(Candle closedCandle, decimal ema9, CancellationToken ct = default)
    {
        if (closedCandle.Timeframe != CandleTimeframe.FiveMinutes || !closedCandle.IsClosed) return;

        var matching = _positions.Values
            .Where(p => !p.IsClosed && p.FuturesSecurityId == closedCandle.SecurityId)
            .ToList();

        foreach (var pos in matching)
        {
            var gate = _positionLocks.GetOrAdd(pos.PositionId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                if (!_positions.TryGetValue(pos.PositionId, out var current) || current.IsClosed) continue;

                // Structural SL on Futures.
                var structuralHit = current.Direction == TradeDirection.LongCE
                    ? closedCandle.Close < current.StructuralSlFutures
                    : closedCandle.Close > current.StructuralSlFutures;

                if (structuralHit)
                {
                    var ltp = await _redis.GetLtpAsync(current.OptionSecurityId, ct) ?? current.EntryPrice;
                    await CloseRemainingAsync(current, ltp, ExitReason.StructuralStopLoss, ct);
                    continue;
                }

                // 9 EMA runner trail (only after T1 is hit).
                if (current.IsTarget1Hit && ema9 > 0m)
                {
                    var trailHit = current.Direction == TradeDirection.LongCE
                        ? closedCandle.Close < ema9
                        : closedCandle.Close > ema9;

                    if (trailHit)
                    {
                        var ltp = await _redis.GetLtpAsync(current.OptionSecurityId, ct) ?? current.EntryPrice;
                        await CloseRemainingAsync(current, ltp, ExitReason.RunnerEmaTrail, ct);
                    }
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }

    public async Task OnOrderUpdateAsync(OrderUpdateEvent orderUpdate, CancellationToken ct = default)
    {
        var matching = _positions.Values
            .FirstOrDefault(p => !p.IsClosed && p.BrokerHardSlOrderId == orderUpdate.BrokerOrderId);

        if (matching is null) return;

        if (orderUpdate.Status is BrokerOrderStatus.PartTraded or BrokerOrderStatus.Traded)
        {
            var gate = _positionLocks.GetOrAdd(matching.PositionId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                if (!_positions.TryGetValue(matching.PositionId, out var current) || current.IsClosed) return;
                var cumulativeFilled = Math.Max(current.BrokerExitFilledQuantity, orderUpdate.FilledQuantity);
                var newlyFilled = cumulativeFilled - current.BrokerExitFilledQuantity;
                if (newlyFilled <= 0) return;

                var fillQuantity = Math.Min(newlyFilled, current.RemainingQuantity);
                var fillPrice = orderUpdate.AverageTradedPrice > 0m
                    ? orderUpdate.AverageTradedPrice
                    : current.EntryPrice;
                var pnl = ComputeLegPnl(current, fillPrice, fillQuantity);
                var remaining = current.RemainingQuantity - fillQuantity;
                var reason = current.IsBreakevenMoved ? ExitReason.BreakevenStop : ExitReason.HardPremiumStopLoss;
                var updated = current with
                {
                    RemainingQuantity = remaining,
                    RealizedPnlInr = current.RealizedPnlInr + pnl,
                    BrokerExitFilledQuantity = cumulativeFilled,
                    IsClosed = remaining == 0,
                    ExitPrice = remaining == 0 ? fillPrice : current.ExitPrice,
                    ExitReason = remaining == 0 ? reason : current.ExitReason,
                    ClosedAtUtc = remaining == 0 ? _clock.UtcNow : current.ClosedAtUtc
                };
                _positions[updated.PositionId] = updated;
                await _positionRepository.UpsertAsync(updated, ct);
                await _redis.AddDailyPnlAsync(IstTime.TodayIst(_clock.UtcNow), pnl, ct);
                await PublishPositionChangedAsync(remaining == 0 ? "closed" : "partially-closed", updated, fillPrice, ct);

                if (remaining == 0)
                {
                    await _telegram.SendAlertAsync(
                        $"📌 CLOSED [{reason}]: {updated.TradingSymbol}\nExit: ₹{fillPrice:0.00} | Trade P&L: ₹{updated.RealizedPnlInr:+0.00;-0.00}", ct);
                }
            }
            finally
            {
                gate.Release();
            }
        }
    }

    public async Task SquareOffAllAsync(ExitReason reason, CancellationToken ct = default)
    {
        var open = _positions.Values.Where(p => !p.IsClosed).ToList();
        foreach (var pos in open)
        {
            var gate = _positionLocks.GetOrAdd(pos.PositionId, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                if (!_positions.TryGetValue(pos.PositionId, out var current) || current.IsClosed) continue;
                var ltp = await _redis.GetLtpAsync(current.OptionSecurityId, ct) ?? current.EntryPrice;
                await CloseRemainingAsync(current, ltp, reason, ct);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    public async Task<bool> SquareOffAsync(Guid positionId, ExitReason reason, CancellationToken ct = default)
    {
        if (!_positions.TryGetValue(positionId, out var position) || position.IsClosed)
        {
            return false;
        }

        var gate = _positionLocks.GetOrAdd(positionId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (!_positions.TryGetValue(positionId, out var current) || current.IsClosed)
            {
                return false;
            }

            var ltp = await _redis.GetLtpAsync(current.OptionSecurityId, ct) ?? current.EntryPrice;
            await CloseRemainingAsync(current, ltp, reason, ct);
            return true;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task ExecuteTargetOneScalingAsync(PositionState current, decimal marketLtp, CancellationToken ct)
    {
        var lotCount = current.RemainingQuantity / Math.Max(1, current.LotSize);
        if (lotCount <= 1)
        {
            // Single-lot position: close entire lot at T1 or move SL to breakeven if configured. Here we book T1 cleanly.
            await CloseRemainingAsync(current, marketLtp, ExitReason.TargetOnePartial, ct);
            return;
        }

        var exitLots = lotCount / 2;
        var exitQty = exitLots * current.LotSize;
        var remainingQty = current.RemainingQuantity - exitQty;

        var t1Request = new OrderRequest(
            $"T1-{current.PositionId:N}"[..24],
            current.OptionSecurityId,
            current.TradingSymbol,
            ResolveSegment(current.OptionSecurityId),
            OrderSide.Sell,
            OrderType.Market,
            exitQty,
            marketLtp);

        var t1Result = await _executionAdapter.PlaceOrderAsync(t1Request, ct);
        await LogAuditAsync(current.ProposalId, current.PortfolioId, t1Request, t1Result, current.ExecutionMode, ct);

        if (!t1Result.Succeeded)
        {
            _logger.LogError("T1 partial exit failed for {Symbol}: {Err}", current.TradingSymbol, t1Result.ErrorMessage);
            return;
        }

        var fillPrice = t1Result.AverageFillPrice ?? marketLtp;
        var partialPnl = ComputeLegPnl(current, fillPrice, exitQty);

        // Modify remaining broker-side SL order to Breakeven (FillPrice).
        if (!string.IsNullOrWhiteSpace(current.BrokerHardSlOrderId))
        {
            var slOrderType = _dhanOptions.UseStopLossLimitOnOptions ? OrderType.StopLoss : OrderType.StopLossMarket;
            var limitPrice = slOrderType == OrderType.StopLoss
                ? Math.Max(0.05m, Math.Round(current.EntryPrice * (1m - _dhanOptions.StopLossLimitBufferPct), 2))
                : 0m;
            await _executionAdapter.ModifyOrderAsync(current.BrokerHardSlOrderId, slOrderType, remainingQty, limitPrice, current.EntryPrice, ct);
        }

        var updated = current with
        {
            RemainingQuantity = remainingQty,
            HardSlPrice = current.EntryPrice,
            IsTarget1Hit = true,
            IsBreakevenMoved = true,
            RealizedPnlInr = current.RealizedPnlInr + partialPnl
        };

        _positions[updated.PositionId] = updated;
        await _positionRepository.UpsertAsync(updated, ct);
        await _redis.AddDailyPnlAsync(IstTime.TodayIst(_clock.UtcNow), partialPnl, ct);
        await PublishPositionChangedAsync("scaled", updated, fillPrice, ct);

        await _telegram.SendAlertAsync(
            $"🎯 T1 HIT (50% Booked): {current.TradingSymbol}\nSold {exitQty} @ ₹{fillPrice:0.00} (P&L: ₹{partialPnl:+0.00;-0.00})\nRemaining {remainingQty} SL moved to Breakeven ₹{current.EntryPrice:0.00} + 9 EMA trail.",
            ct);
    }

    private async Task CloseRemainingAsync(PositionState current, decimal referenceLtp, ExitReason reason, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(current.BrokerHardSlOrderId))
        {
            await _executionAdapter.CancelOrderAsync(current.BrokerHardSlOrderId, ct);
        }

        var exitRequest = new OrderRequest(
            $"EX-{current.PositionId:N}"[..24],
            current.OptionSecurityId,
            current.TradingSymbol,
            ResolveSegment(current.OptionSecurityId),
            OrderSide.Sell,
            OrderType.Market,
            current.RemainingQuantity,
            referenceLtp);

        var exitResult = await _executionAdapter.PlaceOrderAsync(exitRequest, ct);
        await LogAuditAsync(current.ProposalId, current.PortfolioId, exitRequest, exitResult, current.ExecutionMode, ct);

        var fillPrice = exitResult.AverageFillPrice ?? referenceLtp;
        await FinalizePositionClosedAsync(current, fillPrice, reason, cancelBrokerSl: false, ct);
    }

    private async Task FinalizePositionClosedAsync(PositionState current, decimal exitPrice, ExitReason reason, bool cancelBrokerSl, CancellationToken ct)
    {
        if (cancelBrokerSl && !string.IsNullOrWhiteSpace(current.BrokerHardSlOrderId))
        {
            await _executionAdapter.CancelOrderAsync(current.BrokerHardSlOrderId, ct);
        }

        var legPnl = ComputeLegPnl(current, exitPrice, current.RemainingQuantity);
        var totalPnl = current.RealizedPnlInr + legPnl;
        var nowUtc = _clock.UtcNow;
        var todayIst = IstTime.TodayIst(nowUtc);

        var closed = current with
        {
            RemainingQuantity = 0,
            IsClosed = true,
            ExitPrice = exitPrice,
            ExitReason = reason,
            RealizedPnlInr = totalPnl,
            ClosedAtUtc = nowUtc
        };

        _positions[closed.PositionId] = closed;
        _lastMfeDbSyncUtc.TryRemove(closed.PositionId, out _);
        _lastSignalRPushUtc.TryRemove(closed.PositionId, out _);
        await _positionRepository.UpsertAsync(closed, ct);

        var newDailyPnl = await _redis.AddDailyPnlAsync(todayIst, legPnl, ct);
        await PublishPositionChangedAsync("closed", closed, exitPrice, ct);

        // Track consecutive losses & 30m symbol cooldown on stopped-out trades.
        if (totalPnl < 0m)
        {
            var losses = await _redis.IncrementConsecutiveLossesAsync(todayIst, ct);
            if (reason is ExitReason.HardPremiumStopLoss or ExitReason.StructuralStopLoss or ExitReason.AdaptiveTimeStop)
            {
                await _redis.SetCooldownAsync(current.Underlying, TimeSpan.FromMinutes(_riskOptions.SymbolCooldownMinutes), ct);
            }
            if (losses >= _riskOptions.MaxConsecutiveLosses)
            {
                await _telegram.SendAlertAsync($"🛑 Daily lockout: {losses} consecutive losses reached. New signals halted for today.", ct);
            }
        }
        else if (totalPnl > 0m)
        {
            await _redis.ResetConsecutiveLossesAsync(todayIst, ct);
        }

        // Daily drawdown circuit breaker (4.0% auto-/kill).
        var maxLossInr = _riskOptions.CapitalInr * _riskOptions.MaxDailyDrawdownPct;
        if (newDailyPnl <= -maxLossInr)
        {
            await _redis.SetSystemHaltedAsync(true, $"Daily drawdown {newDailyPnl:N2} breached -{maxLossInr:N2}", ct);
            await _telegram.SendAlertAsync($"🚨 CIRCUIT BREAKER TRIGGERED: Daily P&L ₹{newDailyPnl:N2} breached -{maxLossInr:N2}. System halted!", ct);
        }

        await _telegram.SendAlertAsync(
            $"📌 CLOSED [{reason}]: {current.TradingSymbol}\nExit: ₹{exitPrice:0.00} | Trade P&L: ₹{totalPnl:+0.00;-0.00} | Daily P&L: ₹{newDailyPnl:+0.00;-0.00}",
            ct);
    }

    private async Task PublishPositionChangedAsync(string action, PositionState pos, decimal ltp, CancellationToken ct)
    {
        if (_realtime is null) return;
        try
        {
            await _realtime.PublishAsync("Positions", "PositionChanged", new
            {
                action,
                pos.PositionId,
                pos.TradingSymbol,
                pos.OptionSecurityId,
                ltp,
                unrealizedPnlInr = pos.IsClosed ? 0m : Math.Round((ltp - pos.EntryPrice) * pos.RemainingQuantity, 2),
                pos.RealizedPnlInr,
                pos.IsClosed,
                atUtc = _clock.UtcNow
            }, ct);
        }
        catch
        {
            // Never fail trade lifecycle on SignalR broadcast error.
        }
    }

    private DhanExchangeSegment ResolveSegment(string securityId)
    {
        var scrip = _scripMaster?.GetBySecurityId(securityId);
        return scrip?.Segment.Equals("E", StringComparison.OrdinalIgnoreCase) == true
            ? DhanExchangeSegment.NseEq
            : DhanExchangeSegment.NseFno;
    }

    private Task LogAuditAsync(Guid proposalId, Guid? portfolioId, OrderRequest req, OrderResult result, string? executionMode, CancellationToken ct) =>
        _auditRepository.AddAsync(new OrderAuditRecord(
            Guid.NewGuid(),
            proposalId,
            req.CorrelationId,
            result.BrokerOrderId,
            req.SecurityId,
            req.TradingSymbol,
            req.Side,
            req.OrderType,
            req.Quantity,
            req.Price,
            req.TriggerPrice,
            result.AverageFillPrice,
            result.Status,
            string.IsNullOrWhiteSpace(executionMode) ? _tradingOptions.ExecutionMode.ToString().ToUpperInvariant() : executionMode,
            result.ErrorMessage,
            _clock.UtcNow,
            portfolioId), ct);

    private static bool IsShortSpot(PositionState p) =>
        p.Target1Price > 0m && p.HardSlPrice > 0m && p.Target1Price < p.HardSlPrice;

    private static decimal ComputeLegPnl(PositionState p, decimal exitPrice, int qty) =>
        (IsShortSpot(p) ? p.EntryPrice - exitPrice : exitPrice - p.EntryPrice) * qty;
}
