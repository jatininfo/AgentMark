using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Strategies;

/// <summary>
/// Deterministic 5-minute Futures V-Squeeze + Session VWAP + RVOL + 15m OI Unwinding strategy.
/// Strictly zero dependency on AI, Telegram, or broker HTTP clients.
/// </summary>
public sealed class VSqueezeOptionStrategy : IStrategy
{
    private readonly StrategyOptions _options;
    private readonly EntryWindowFilter _windowFilter;
    private readonly IVixProvider _vixProvider;
    private readonly IOptionChainSnapshotStore _oiStore;
    private readonly ILogger<VSqueezeOptionStrategy> _logger;
    private readonly Func<string, string> _underlyingResolver;

    public string Name => _options.Name;

    public VSqueezeOptionStrategy(
        IOptions<StrategyOptions> options,
        IVixProvider vixProvider,
        IOptionChainSnapshotStore oiStore,
        ILogger<VSqueezeOptionStrategy> logger,
        Func<string, string>? underlyingResolver = null)
    {
        _options = options.Value;
        _windowFilter = new EntryWindowFilter(_options);
        _vixProvider = vixProvider;
        _oiStore = oiStore;
        _logger = logger;
        _underlyingResolver = underlyingResolver ?? (_ => "NIFTY");
    }

    public SignalEvent? EvaluateCandleClose(Candle closedCandle, IReadOnlyList<Candle> candleHistory, decimal sessionVwap)
    {
        if (closedCandle.Timeframe != CandleTimeframe.FiveMinutes || !closedCandle.IsClosed)
        {
            return null;
        }

        // Gate 1: Active IST entry window.
        if (!_windowFilter.IsEntryAllowed(closedCandle.OpenTimeUtc.AddMinutes(5), out var windowReason))
        {
            _logger.LogDebug("Signal rejected: {Reason}", windowReason);
            return null;
        }

        // Gate 2: Static low VIX block if explicitly enabled.
        var currentVix = _vixProvider.CurrentVix;
        var vixSlope5d = _vixProvider.Vix5DaySlope;
        if (currentVix < _options.LowVixThreshold && _options.BlockTradesBelowLowVix)
        {
            _logger.LogInformation("Signal blocked by low VIX={Vix} (< {Threshold})", currentVix, _options.LowVixThreshold);
            return null;
        }

        // Need enough warm-up bars for BB(20), KC(20), Volume SMA(20).
        var minBars = Math.Max(_options.BollingerPeriod, Math.Max(_options.KeltnerPeriod, _options.VolumeSmaPeriod)) + _options.SqueezeLookbackBars;
        if (candleHistory.Count < minBars)
        {
            _logger.LogDebug("Insufficient warm-up bars ({Count}/{Required}) for {SecId}", candleHistory.Count, minBars, closedCandle.SecurityId);
            return null;
        }

        var idx = candleHistory.Count - 1;
        var bar = candleHistory[idx];
        var range = bar.High - bar.Low;
        if (range <= 0m) return null;

        var indicators = IndicatorCalculator.Compute(
            candleHistory,
            _options.BollingerPeriod,
            _options.BollingerStdDev,
            _options.KeltnerPeriod,
            _options.KeltnerAtrMultiplier,
            _options.EmaTrendPeriod,
            _options.EmaRunnerPeriod,
            _options.AtrPeriod);

        // Gate 3: TTM Squeeze in last 6 bars (>= 3 consecutive bars).
        var (hasSqueeze, squeezeCount, squeezeHigh, squeezeLow) = IndicatorCalculator.DetectRecentSqueeze(
            candleHistory,
            indicators.BollingerBands,
            indicators.KeltnerChannels,
            idx,
            _options.MinConsecutiveSqueezeBars,
            _options.SqueezeLookbackBars);

        if (!hasSqueeze) return null;

        var ema20Val = indicators.Ema20[idx].Ema;
        var ema9Val = indicators.Ema9[idx].Ema;
        var atr5Val = indicators.Atr5[idx].Atr;
        if (!ema20Val.HasValue || !ema9Val.HasValue || !atr5Val.HasValue) return null;

        var ema20 = (decimal)ema20Val.Value;
        var ema9 = (decimal)ema9Val.Value;
        var atr5m = (decimal)atr5Val.Value;

        // Gate 4: RVOL surge.
        var rvol = IndicatorCalculator.ComputeRvol(candleHistory, idx, _options.VolumeSmaPeriod);
        if (rvol < _options.MinRvol) return null;

        // Gate 5: Directional breakout + candle close quality.
        var closeRatio = (bar.Close - bar.Low) / range;
        TradeDirection? direction = null;
        decimal squeezeBoundary = 0m;
        decimal structuralSl = 0m;

        var isLong = bar.Close > sessionVwap
                     && bar.Close > ema20
                     && bar.Close > squeezeHigh
                     && closeRatio >= _options.LongCandleCloseMinRatio;

        var isShort = bar.Close < sessionVwap
                      && bar.Close < ema20
                      && bar.Close < squeezeLow
                      && closeRatio <= _options.ShortCandleCloseMaxRatio;

        if (isLong)
        {
            direction = TradeDirection.LongCE;
            squeezeBoundary = squeezeHigh;
            var baseSl = Math.Min(bar.Low, sessionVwap);
            structuralSl = currentVix > _options.HighVixThreshold
                ? bar.Close - ((bar.Close - baseSl) * _options.HighVixStopWidenFactor)
                : baseSl;
        }
        else if (isShort)
        {
            direction = TradeDirection.ShortPE;
            squeezeBoundary = squeezeLow;
            var baseSl = Math.Max(bar.High, sessionVwap);
            structuralSl = currentVix > _options.HighVixThreshold
                ? bar.Close + ((baseSl - bar.Close) * _options.HighVixStopWidenFactor)
                : baseSl;
        }

        if (!direction.HasValue) return null;

        // Gate 6: DhanHQ Option Chain 15-min OI unwinding catalyst.
        var underlying = _underlyingResolver(bar.SecurityId);
        var oiEval = _oiStore.EvaluateOiUnwinding(
            underlying,
            bar.Close,
            direction.Value,
            _options.OiLookbackMinutes,
            _options.OiAdditionDominanceRatio);

        if (!oiEval.IsCatalystPresent)
        {
            _logger.LogInformation("V-Squeeze breakout filtered out by OI gate for {Underlying}: {Reason}", underlying, oiEval.Reason);
            return null;
        }

        var signal = new SignalEvent(
            Guid.NewGuid(),
            Name,
            underlying,
            bar.SecurityId,
            direction.Value,
            bar.Close,
            Math.Round(structuralSl, 2),
            Math.Round(sessionVwap, 2),
            Math.Round(ema20, 2),
            Math.Round(ema9, 2),
            Math.Round(squeezeBoundary, 2),
            squeezeCount,
            Math.Round(closeRatio, 3),
            rvol,
            Math.Round(atr5m, 2),
            currentVix,
            vixSlope5d,
            oiEval.Reason,
            bar.OpenTimeUtc.AddMinutes(5));

        _logger.LogInformation(
            "Signal emitted: {Direction} {Underlying} @ {Price} | SqueezeBars={Bars} | RVOL={Rvol} | CloseRatio={Ratio} | OI={OiReason}",
            signal.Direction, signal.Underlying, signal.FuturesPrice, signal.SqueezeBarsCount, signal.Rvol, signal.CandleClosePosition, signal.OiCatalystReason);

        return signal;
    }
}
