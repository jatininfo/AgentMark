using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Strategies;

/// <summary>
/// Plug-and-play 5-minute VWAP + EMA9/EMA20 Momentum Pullback/Breakout strategy.
/// </summary>
public sealed class VwapMomentumStrategy : IStrategy
{
    private readonly StrategyOptions _options;
    private readonly EntryWindowFilter _windowFilter;
    private readonly IVixProvider _vixProvider;
    private readonly ILogger<VwapMomentumStrategy> _logger;
    private readonly Func<string, string> _underlyingResolver;

    public string Name => "VWAP_MOMENTUM";
    public string DisplayName => "VWAP + EMA Momentum";
    public string Category => "Trend & VWAP";
    public string Description => "5m EMA9/EMA20 trend alignment with Session VWAP breakout, RVOL >= 1.4x, and strong candle close.";
    public string Version => "1.0.0";
    public bool EnabledByDefault => false;

    public VwapMomentumStrategy(
        IOptions<StrategyOptions> options,
        IVixProvider vixProvider,
        ILogger<VwapMomentumStrategy> logger,
        Func<string, string>? underlyingResolver = null)
    {
        _options = options.Value;
        _windowFilter = new EntryWindowFilter(_options);
        _vixProvider = vixProvider;
        _logger = logger;
        _underlyingResolver = underlyingResolver ?? (_ => "NIFTY");
    }

    public SignalEvent? EvaluateCandleClose(Candle closedCandle, IReadOnlyList<Candle> candleHistory, decimal sessionVwap) =>
        EvaluateWithDiagnostics(closedCandle, candleHistory, sessionVwap).Signal;

    public StrategyEvaluationResult EvaluateWithDiagnostics(Candle closedCandle, IReadOnlyList<Candle> candleHistory, decimal sessionVwap)
    {
        if (closedCandle.Timeframe != CandleTimeframe.FiveMinutes || !closedCandle.IsClosed)
            return new(null, null);

        var evaluatedAtUtc = closedCandle.OpenTimeUtc.AddMinutes(5);
        var underlying = _underlyingResolver(closedCandle.SecurityId);
        if (!_windowFilter.IsEntryAllowed(evaluatedAtUtc, out var windowReason))
            return new(null, BuildAudit(closedCandle, evaluatedAtUtc, underlying, sessionVwap, 0m, 0m, 0m, 0m, windowReason, "WINDOW"));

        if (candleHistory.Count < 22 || sessionVwap <= 0m)
            return new(null, BuildAudit(closedCandle, evaluatedAtUtc, underlying, sessionVwap, 0m, 0m, 0m, 0m, $"Warmup insufficient ({candleHistory.Count}/22)", "WARMUP"));

        var snap = IndicatorCalculator.Compute(candleHistory);
        var ema9 = (decimal)(snap.Ema9.LastOrDefault()?.Ema ?? 0d);
        var ema20 = (decimal)(snap.Ema20.LastOrDefault()?.Ema ?? 0d);
        var atr = (decimal)(snap.Atr5.LastOrDefault()?.Atr ?? 0d);
        var rvol = IndicatorCalculator.ComputeRvol(candleHistory, candleHistory.Count - 1, 20);
        var range = closedCandle.High - closedCandle.Low;
        var closePos = range > 0m ? (closedCandle.Close - closedCandle.Low) / range : 0.5m;

        if (rvol < 1.4m)
            return new(null, BuildAudit(closedCandle, evaluatedAtUtc, underlying, sessionVwap, ema20, rvol, closePos, atr, $"RVOL {rvol:0.00}x < 1.40x", "RVOL"));

        var bull = closedCandle.Close > sessionVwap && ema9 > ema20 && closePos >= 0.65m;
        var bear = closedCandle.Close < sessionVwap && ema9 < ema20 && closePos <= 0.35m;
        if (!bull && !bear)
            return new(null, BuildAudit(closedCandle, evaluatedAtUtc, underlying, sessionVwap, ema20, rvol, closePos, atr, "No VWAP + EMA9/EMA20 momentum alignment", "MOMENTUM"));

        var dir = bull ? TradeDirection.LongCE : TradeDirection.ShortPE;
        var sl = bull ? Math.Min(closedCandle.Low, sessionVwap) : Math.Max(closedCandle.High, sessionVwap);
        var signal = new SignalEvent(
            Guid.NewGuid(), Name, underlying, closedCandle.SecurityId, dir,
            closedCandle.Close, sl, sessionVwap, ema20, ema9, sessionVwap,
            0, closePos, rvol, atr, _vixProvider.CurrentVix, _vixProvider.Vix5DaySlope,
            $"EMA9/EMA20 {(bull ? "Bullish" : "Bearish")} VWAP Momentum ({rvol:0.0}x RVOL)",
            evaluatedAtUtc);

        _logger.LogInformation("[{Strategy}] Signal {Dir} {Symbol} @ {Close:0.00} RVOL={Rvol:0.00}x", Name, dir, underlying, closedCandle.Close, rvol);
        return new(signal, null);
    }

    private StrategySignalLogRecord BuildAudit(
        Candle c, DateTime evaluatedAtUtc, string underlying, decimal vwap, decimal ema20, decimal rvol, decimal closePos, decimal atr, string reason, string stage) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Name, underlying, TradeDirection.LongCE, c.Close, rvol,
            _vixProvider.CurrentVix, _vixProvider.Vix5DaySlope, false, reason, evaluatedAtUtc, stage,
            SessionVwap: vwap, Ema20: ema20, SqueezeBarsCount: 0, CandleClosePosition: closePos, Atr5m: atr);
}
