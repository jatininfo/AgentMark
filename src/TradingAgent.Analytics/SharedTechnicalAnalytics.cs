using Skender.Stock.Indicators;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Analytics;

public sealed record TechnicalIndicatorSummary(
    decimal LastClose,
    decimal? Sma20,
    decimal? Sma50,
    decimal? Sma200,
    decimal? Ema9,
    decimal? Ema21,
    decimal? Rsi14,
    decimal? Macd,
    decimal? MacdSignal,
    decimal? Atr14,
    decimal? Adx14,
    decimal? BbUpper,
    decimal? BbLower,
    decimal Rvol,
    decimal ClosingRangePosition,
    decimal Support,
    decimal Resistance,
    decimal? Week52High,
    decimal? Week52Low,
    decimal? RelativeReturnPct,
    bool IsHigherHighHigherLow,
    bool IsLowerHighLowerLow,
    bool BullishBreakout,
    bool BearishBreakdown);

public static class SharedTechnicalAnalytics
{
    public static TechnicalIndicatorSummary Compute(
        IReadOnlyList<NormalizedCandle> candles,
        IReadOnlyList<NormalizedCandle>? benchmarkCandles = null)
    {
        if (candles.Count == 0)
        {
            return new TechnicalIndicatorSummary(
                0, null, null, null, null, null, null, null, null, null, null, null, null,
                0, 0.5m, 0, 0, null, null, null, false, false, false, false);
        }

        var ordered = candles.OrderBy(c => c.StartTimeUtc).ToList();
        var quotes = ordered.Select(c => new Quote
        {
            Date = c.StartTimeUtc.UtcDateTime,
            Open = c.Open,
            High = c.High,
            Low = c.Low,
            Close = c.Close,
            Volume = c.Volume
        }).ToList();

        var last = ordered[^1];
        decimal? ToDec(double? v) => v.HasValue && double.IsFinite(v.Value) ? Math.Round((decimal)v.Value, 2) : null;

        var sma20 = ordered.Count >= 20 ? ToDec(quotes.GetSma(20).LastOrDefault()?.Sma) : null;
        var sma50 = ordered.Count >= 50 ? ToDec(quotes.GetSma(50).LastOrDefault()?.Sma) : null;
        var sma200 = ordered.Count >= 200 ? ToDec(quotes.GetSma(200).LastOrDefault()?.Sma) : null;
        var ema9 = ordered.Count >= 9 ? ToDec(quotes.GetEma(9).LastOrDefault()?.Ema) : null;
        var ema21 = ordered.Count >= 21 ? ToDec(quotes.GetEma(21).LastOrDefault()?.Ema) : null;
        var rsi14 = ordered.Count >= 15 ? ToDec(quotes.GetRsi(14).LastOrDefault()?.Rsi) : null;
        var macdRes = ordered.Count >= 35 ? quotes.GetMacd().LastOrDefault() : null;
        var atr14 = ordered.Count >= 15 ? ToDec(quotes.GetAtr(14).LastOrDefault()?.Atr) : null;
        var adx14 = ordered.Count >= 28 ? ToDec(quotes.GetAdx(14).LastOrDefault()?.Adx) : null;
        var bbRes = ordered.Count >= 20 ? quotes.GetBollingerBands(20, 2).LastOrDefault() : null;

        // Relative volume against prior 20 bars
        decimal rvol = 0m;
        if (ordered.Count >= 21)
        {
            var avgVol = ordered.Skip(ordered.Count - 21).Take(20).Average(c => (decimal)c.Volume);
            if (avgVol > 0m) rvol = Math.Round(last.Volume / avgVol, 2);
        }

        var range = last.High - last.Low;
        var crp = range > 0m ? Math.Round((last.Close - last.Low) / range, 2) : 0.5m;

        var lookback = ordered.Skip(Math.Max(0, ordered.Count - 21)).Take(Math.Min(20, ordered.Count - 1)).ToList();
        var support = lookback.Count > 0 ? lookback.Min(c => c.Low) : last.Low;
        var resistance = lookback.Count > 0 ? lookback.Max(c => c.High) : last.High;

        var yearSlice = ordered.Skip(Math.Max(0, ordered.Count - 252)).ToList();
        var w52High = yearSlice.Count >= 20 ? yearSlice.Max(c => c.High) : (decimal?)null;
        var w52Low = yearSlice.Count >= 20 ? yearSlice.Min(c => c.Low) : (decimal?)null;

        decimal? relReturn = null;
        if (benchmarkCandles is { Count: >= 20 } && ordered.Count >= 20)
        {
            var s0 = ordered[^20].Close;
            var b0 = benchmarkCandles[^20].Close;
            if (s0 > 0 && b0 > 0)
            {
                var stockRet = (last.Close - s0) / s0 * 100m;
                var benchRet = (benchmarkCandles[^1].Close - b0) / b0 * 100m;
                relReturn = Math.Round(stockRet - benchRet, 2);
            }
        }

        var hhhl = ordered.Count >= 3 && ordered[^1].High > ordered[^2].High && ordered[^1].Low > ordered[^2].Low && ordered[^2].Low >= ordered[^3].Low;
        var lhll = ordered.Count >= 3 && ordered[^1].High < ordered[^2].High && ordered[^1].Low < ordered[^2].Low && ordered[^2].High <= ordered[^3].High;
        var breakout = lookback.Count >= 10 && last.Close > resistance;
        var breakdown = lookback.Count >= 10 && last.Close < support;

        return new TechnicalIndicatorSummary(
            last.Close, sma20, sma50, sma200, ema9, ema21, rsi14,
            ToDec(macdRes?.Macd), ToDec(macdRes?.Signal), atr14, adx14,
            ToDec(bbRes?.UpperBand), ToDec(bbRes?.LowerBand),
            rvol, crp, support, resistance, w52High, w52Low, relReturn,
            hhhl, lhll, breakout, breakdown);
    }

    public static (decimal Pivot, decimal R1, decimal S1, decimal R2, decimal S2) ComputeClassicPivots(NormalizedCandle prevDay)
    {
        var p = Math.Round((prevDay.High + prevDay.Low + prevDay.Close) / 3m, 2);
        var r1 = Math.Round(2m * p - prevDay.Low, 2);
        var s1 = Math.Round(2m * p - prevDay.High, 2);
        var r2 = Math.Round(p + (prevDay.High - prevDay.Low), 2);
        var s2 = Math.Round(p - (prevDay.High - prevDay.Low), 2);
        return (p, r1, s1, r2, s2);
    }
}
