using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.Strategies;

/// <summary>
/// Plug-and-play 15-minute Opening Range Breakout (first three 5m candles: 09:15-09:30 IST).
/// </summary>
public sealed class OpeningRangeBreakoutStrategy : IStrategy
{
    private readonly StrategyOptions _options;
    private readonly EntryWindowFilter _windowFilter;
    private readonly IVixProvider _vixProvider;
    private readonly ILogger<OpeningRangeBreakoutStrategy> _logger;
    private readonly Func<string, string> _underlyingResolver;

    public string Name => "ORB_5M_BREAKOUT";
    public string DisplayName => "Opening Range Breakout (15m ORB)";
    public string Category => "Opening Range";
    public string Description => "Breaks above/below the 09:15-09:30 IST 15m opening range with Session VWAP alignment and RVOL >= 1.3x.";
    public string Version => "1.0.0";
    public bool EnabledByDefault => false;

    public OpeningRangeBreakoutStrategy(
        IOptions<StrategyOptions> options,
        IVixProvider vixProvider,
        ILogger<OpeningRangeBreakoutStrategy> logger,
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

        var todayIst = IstTime.TodayIst(evaluatedAtUtc);
        var orbCandles = candleHistory
            .Where(c => IstTime.TodayIst(c.OpenTimeUtc) == todayIst)
            .Where(c =>
            {
                var tod = IstTime.TimeOfDayIst(c.OpenTimeUtc);
                return tod >= new TimeOnly(9, 15) && tod < new TimeOnly(9, 30);
            })
            .ToList();

        if (orbCandles.Count < 3 || IstTime.TimeOfDayIst(closedCandle.OpenTimeUtc) < new TimeOnly(9, 30))
            return new(null, BuildAudit(closedCandle, evaluatedAtUtc, underlying, sessionVwap, 0m, 0m, 0m, 0m, $"Waiting for 15m ORB ({orbCandles.Count}/3 bars)", "ORB"));

        var orbHigh = orbCandles.Max(c => c.High);
        var orbLow = orbCandles.Min(c => c.Low);
        var snap = IndicatorCalculator.Compute(candleHistory);
        var ema9 = (decimal)(snap.Ema9.LastOrDefault()?.Ema ?? 0d);
        var ema20 = (decimal)(snap.Ema20.LastOrDefault()?.Ema ?? 0d);
        var atr = (decimal)(snap.Atr5.LastOrDefault()?.Atr ?? 0d);
        var rvol = IndicatorCalculator.ComputeRvol(candleHistory, candleHistory.Count - 1, 20);
        var range = closedCandle.High - closedCandle.Low;
        var closePos = range > 0m ? (closedCandle.Close - closedCandle.Low) / range : 0.5m;

        if (rvol < 1.3m)
            return new(null, BuildAudit(closedCandle, evaluatedAtUtc, underlying, sessionVwap, ema20, rvol, closePos, atr, $"RVOL {rvol:0.00}x < 1.30x", "RVOL"));

        var bull = closedCandle.Close > orbHigh && (sessionVwap <= 0m || closedCandle.Close >= sessionVwap);
        var bear = closedCandle.Close < orbLow && (sessionVwap <= 0m || closedCandle.Close <= sessionVwap);
        if (!bull && !bear)
            return new(null, BuildAudit(closedCandle, evaluatedAtUtc, underlying, sessionVwap, ema20, rvol, closePos, atr, $"Inside ORB range ({orbLow:0.0}-{orbHigh:0.0})", "ORB"));

        var dir = bull ? TradeDirection.LongCE : TradeDirection.ShortPE;
        var sl = bull ? orbHigh - Math.Max(atr * 0.5m, (orbHigh - orbLow) * 0.35m) : orbLow + Math.Max(atr * 0.5m, (orbHigh - orbLow) * 0.35m);
        var signal = new SignalEvent(
            Guid.NewGuid(), Name, underlying, closedCandle.SecurityId, dir,
            closedCandle.Close, sl, sessionVwap, ema20, ema9, bull ? orbHigh : orbLow,
            orbCandles.Count, closePos, rvol, atr, _vixProvider.CurrentVix, _vixProvider.Vix5DaySlope,
            $"15m ORB {(bull ? "High" : "Low")} Breakout ({orbLow:0.0}-{orbHigh:0.0}, {rvol:0.0}x RVOL)",
            evaluatedAtUtc);

        _logger.LogInformation("[{Strategy}] Signal {Dir} {Symbol} @ {Close:0.00} ORB=[{Low:0.0}-{High:0.0}]",
            Name, dir, underlying, closedCandle.Close, orbLow, orbHigh);
        return new(signal, null);
    }

    private StrategySignalLogRecord BuildAudit(
        Candle c, DateTime evaluatedAtUtc, string underlying, decimal vwap, decimal ema20, decimal rvol, decimal closePos, decimal atr, string reason, string stage) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Name, underlying, TradeDirection.LongCE, c.Close, rvol,
            _vixProvider.CurrentVix, _vixProvider.Vix5DaySlope, false, reason, evaluatedAtUtc, stage,
            SessionVwap: vwap, Ema20: ema20, SqueezeBarsCount: 0, CandleClosePosition: closePos, Atr5m: atr);
}
