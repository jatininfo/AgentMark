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
    public string DisplayName => "V-Squeeze Option Breakout";
    public string Category => "Volatility Squeeze";
    public string Description => "5m Bollinger/Keltner squeeze breakout aligned with Session VWAP, RVOL, VIX regime, and 15m OI unwinding.";
    public string Version => "1.0.0";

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

    public SignalEvent? EvaluateCandleClose(Candle closedCandle, IReadOnlyList<Candle> candleHistory, decimal sessionVwap) =>
        EvaluateWithDiagnostics(closedCandle, candleHistory, sessionVwap).Signal;

    public StrategyEvaluationResult EvaluateWithDiagnostics(Candle closedCandle, IReadOnlyList<Candle> candleHistory, decimal sessionVwap)
    {
        if (closedCandle.Timeframe != CandleTimeframe.FiveMinutes || !closedCandle.IsClosed)
        {
            return new StrategyEvaluationResult(null, null);
        }

        var evaluatedAtUtc = closedCandle.OpenTimeUtc.AddMinutes(5);
        var underlying = _underlyingResolver(closedCandle.SecurityId);
        var currentVix = _vixProvider.CurrentVix;
        var vixSlope5d = _vixProvider.Vix5DaySlope;

        StrategySignalLogRecord BuildLog(
            Guid signalId,
            TradeDirection dir,
            bool passed,
            string gateStage,
            string reason,
            decimal rvol = 0m,
            decimal ema20 = 0m,
            int squeezeCount = 0,
            decimal closeRatio = 0m,
            decimal atr5m = 0m,
            decimal execPrice = 0m,
            decimal slPrice = 0m,
            decimal targetPrice = 0m,
            decimal rr = 0m) => new(
                Guid.NewGuid(),
                signalId,
                Name,
                underlying,
                dir,
                closedCandle.Close,
                Math.Round(rvol, 2),
                currentVix,
                vixSlope5d,
                passed,
                reason,
                evaluatedAtUtc,
                gateStage,
                SessionVwap: Math.Round(sessionVwap, 2),
                Ema20: Math.Round(ema20, 2),
                SqueezeBarsCount: squeezeCount,
                CandleClosePosition: Math.Round(closeRatio, 3),
                Atr5m: Math.Round(atr5m, 2),
                ExecutePrice: Math.Round(execPrice, 2),
                StopLossPrice: Math.Round(slPrice, 2),
                TargetPrice: Math.Round(targetPrice, 2),
                RiskRewardRatio: Math.Round(rr, 2));

        // Gate 1: Active IST entry window.
        if (!_windowFilter.IsEntryAllowed(evaluatedAtUtc, out var windowReason))
        {
            _logger.LogDebug("Signal rejected: {Reason}", windowReason);
            return new StrategyEvaluationResult(null, BuildLog(Guid.NewGuid(), TradeDirection.LongCE, false, "WINDOW", windowReason));
        }

        // Gate 2: Static low VIX block if explicitly enabled.
        if (currentVix < _options.LowVixThreshold && _options.BlockTradesBelowLowVix)
        {
            var reason = $"Blocked by low VIX={currentVix:0.00} (< {_options.LowVixThreshold:0.00})";
            _logger.LogInformation("Signal {Reason}", reason);
            return new StrategyEvaluationResult(null, BuildLog(Guid.NewGuid(), TradeDirection.LongCE, false, "VIX", reason));
        }

        // Need enough warm-up bars for BB(20), KC(20), Volume SMA(20).
        var minBars = Math.Max(_options.BollingerPeriod, Math.Max(_options.KeltnerPeriod, _options.VolumeSmaPeriod)) + _options.SqueezeLookbackBars;
        if (candleHistory.Count < minBars)
        {
            var reason = $"Insufficient warm-up bars ({candleHistory.Count}/{minBars})";
            _logger.LogDebug("{Reason} for {SecId}", reason, closedCandle.SecurityId);
            return new StrategyEvaluationResult(null, BuildLog(Guid.NewGuid(), TradeDirection.LongCE, false, "WARMUP", reason));
        }

        var idx = candleHistory.Count - 1;
        var bar = candleHistory[idx];
        var range = bar.High - bar.Low;
        if (range <= 0m)
        {
            return new StrategyEvaluationResult(null, BuildLog(Guid.NewGuid(), TradeDirection.LongCE, false, "RANGE", "Zero candle range (doji/flat bar)"));
        }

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

        var ema20Val = indicators.Ema20[idx].Ema;
        var ema9Val = indicators.Ema9[idx].Ema;
        var atr5Val = indicators.Atr5[idx].Atr;
        var ema20Dec = ema20Val.HasValue ? (decimal)ema20Val.Value : 0m;
        var atr5Dec = atr5Val.HasValue ? (decimal)atr5Val.Value : 0m;
        var rvol = IndicatorCalculator.ComputeRvol(candleHistory, idx, _options.VolumeSmaPeriod);
        var closeRatio = (bar.Close - bar.Low) / range;

        if (!hasSqueeze)
        {
            return new StrategyEvaluationResult(null, BuildLog(
                Guid.NewGuid(),
                bar.Close >= sessionVwap ? TradeDirection.LongCE : TradeDirection.ShortPE,
                false,
                "SQUEEZE",
                $"No TTM squeeze (bars={squeezeCount}/{_options.MinConsecutiveSqueezeBars} in last {_options.SqueezeLookbackBars})",
                rvol, ema20Dec, squeezeCount, closeRatio, atr5Dec));
        }

        if (!ema20Val.HasValue || !ema9Val.HasValue || !atr5Val.HasValue)
        {
            return new StrategyEvaluationResult(null, BuildLog(
                Guid.NewGuid(), TradeDirection.LongCE, false, "WARMUP", "EMA/ATR indicators still warming up",
                rvol, ema20Dec, squeezeCount, closeRatio, atr5Dec));
        }

        var ema20 = (decimal)ema20Val.Value;
        var ema9 = (decimal)ema9Val.Value;
        var atr5m = (decimal)atr5Val.Value;

        // Gate 4: RVOL surge.
        if (rvol < _options.MinRvol)
        {
            return new StrategyEvaluationResult(null, BuildLog(
                Guid.NewGuid(),
                bar.Close >= sessionVwap ? TradeDirection.LongCE : TradeDirection.ShortPE,
                false,
                "RVOL",
                $"RVOL {rvol:0.00}x below min {_options.MinRvol:0.00}x",
                rvol, ema20, squeezeCount, closeRatio, atr5m));
        }

        // Gate 5: Directional breakout + candle close quality.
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

        if (!direction.HasValue)
        {
            var reason = $"Breakout/close quality failed (Close={bar.Close:0.0}, VWAP={sessionVwap:0.0}, EMA20={ema20:0.0}, Sqz=[{squeezeLow:0.0}..{squeezeHigh:0.0}], ClosePos={closeRatio:0.00})";
            return new StrategyEvaluationResult(null, BuildLog(
                Guid.NewGuid(),
                bar.Close >= sessionVwap ? TradeDirection.LongCE : TradeDirection.ShortPE,
                false,
                "BREAKOUT",
                reason,
                rvol, ema20, squeezeCount, closeRatio, atr5m));
        }

        // Gate 6: DhanHQ Option Chain 15-min OI unwinding catalyst.
        var oiEval = _oiStore.EvaluateOiUnwinding(
            underlying,
            bar.Close,
            direction.Value,
            _options.OiLookbackMinutes,
            _options.OiAdditionDominanceRatio);

        if (!oiEval.IsCatalystPresent)
        {
            _logger.LogInformation("V-Squeeze breakout filtered out by OI gate for {Underlying}: {Reason}", underlying, oiEval.Reason);
            return new StrategyEvaluationResult(null, BuildLog(
                Guid.NewGuid(),
                direction.Value,
                false,
                "OI",
                $"OI gate: {oiEval.Reason}",
                rvol, ema20, squeezeCount, closeRatio, atr5m));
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
            evaluatedAtUtc);

        _logger.LogInformation(
            "Signal emitted: {Direction} {Underlying} @ {Price} | SqueezeBars={Bars} | RVOL={Rvol} | CloseRatio={Ratio} | OI={OiReason}",
            signal.Direction, signal.Underlying, signal.FuturesPrice, signal.SqueezeBarsCount, signal.Rvol, signal.CandleClosePosition, signal.OiCatalystReason);

        var futRisk = Math.Abs(signal.FuturesPrice - signal.StructuralSlFutures);
        var futTarget = signal.Direction == TradeDirection.LongCE
            ? signal.FuturesPrice + (futRisk * 2.0m)
            : signal.FuturesPrice - (futRisk * 2.0m);

        return new StrategyEvaluationResult(signal, BuildLog(
            signal.SignalId,
            signal.Direction,
            true,
            "PASSED",
            $"All 6 gates passed | OI: {oiEval.Reason}",
            rvol, ema20, squeezeCount, closeRatio, atr5m,
            signal.FuturesPrice, signal.StructuralSlFutures, futTarget, 2.0m));
    }
}
