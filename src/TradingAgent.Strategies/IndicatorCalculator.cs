using Skender.Stock.Indicators;
using TradingAgent.Domain.Models;

namespace TradingAgent.Strategies;

public sealed record IndicatorSnapshot(
    IReadOnlyList<Quote> Quotes,
    IReadOnlyList<BollingerBandsResult> BollingerBands,
    IReadOnlyList<KeltnerResult> KeltnerChannels,
    IReadOnlyList<EmaResult> Ema20,
    IReadOnlyList<EmaResult> Ema9,
    IReadOnlyList<AtrResult> Atr5);

public static class IndicatorCalculator
{
    public static IndicatorSnapshot Compute(
        IReadOnlyList<Candle> candles,
        int bbPeriod = 20,
        double bbStdDev = 2.0,
        int kcPeriod = 20,
        double kcAtrMult = 1.5,
        int emaTrendPeriod = 20,
        int emaRunnerPeriod = 9,
        int atrPeriod = 5)
    {
        var quotes = candles
            .Select(c => new Quote
            {
                Date = c.OpenTimeUtc,
                Open = c.Open,
                High = c.High,
                Low = c.Low,
                Close = c.Close,
                Volume = c.Volume
            })
            .ToList();

        var bb = quotes.GetBollingerBands(bbPeriod, bbStdDev).ToList();
        var kc = quotes.GetKeltner(kcPeriod, kcAtrMult, kcPeriod).ToList();
        var ema20 = quotes.GetEma(emaTrendPeriod).ToList();
        var ema9 = quotes.GetEma(emaRunnerPeriod).ToList();
        var atr5 = quotes.GetAtr(atrPeriod).ToList();

        return new IndicatorSnapshot(quotes, bb, kc, ema20, ema9, atr5);
    }

    public static decimal ComputeEma9(IReadOnlyList<Candle> candles)
    {
        if (candles.Count < 9) return 0m;
        var quotes = candles.Select(c => new Quote
        {
            Date = c.OpenTimeUtc,
            Open = c.Open,
            High = c.High,
            Low = c.Low,
            Close = c.Close,
            Volume = c.Volume
        }).ToList();

        var latest = quotes.GetEma(9).LastOrDefault()?.Ema;
        return latest.HasValue ? (decimal)latest.Value : 0m;
    }

    /// <summary>
    /// Returns true if BB(20,2) was strictly inside KC(20, 1.5*ATR20) for at least minConsecutive bars
    /// within the lookback window immediately preceding currentIndex (i-lookback to i-1).
    /// </summary>
    public static (bool HasSqueeze, int MaxConsecutive, decimal SqueezeHigh, decimal SqueezeLow) DetectRecentSqueeze(
        IReadOnlyList<Candle> candles,
        IReadOnlyList<BollingerBandsResult> bb,
        IReadOnlyList<KeltnerResult> kc,
        int currentIndex,
        int minConsecutive = 3,
        int lookbackBars = 6)
    {
        var start = Math.Max(0, currentIndex - lookbackBars);
        var end = currentIndex - 1;
        if (end < start) return (false, 0, 0m, 0m);

        var currentRun = 0;
        var maxRun = 0;
        decimal runHigh = decimal.MinValue;
        decimal runLow = decimal.MaxValue;
        decimal bestHigh = decimal.MinValue;
        decimal bestLow = decimal.MaxValue;

        for (var i = start; i <= end; i++)
        {
            var b = bb[i];
            var k = kc[i];
            var isSqueezed = b.UpperBand.HasValue && b.LowerBand.HasValue
                             && k.UpperBand.HasValue && k.LowerBand.HasValue
                             && b.UpperBand.Value < k.UpperBand.Value
                             && b.LowerBand.Value > k.LowerBand.Value;

            if (isSqueezed)
            {
                if (currentRun == 0)
                {
                    runHigh = candles[i].High;
                    runLow = candles[i].Low;
                }
                else
                {
                    if (candles[i].High > runHigh) runHigh = candles[i].High;
                    if (candles[i].Low < runLow) runLow = candles[i].Low;
                }

                currentRun++;
                if (currentRun >= maxRun)
                {
                    maxRun = currentRun;
                    bestHigh = runHigh;
                    bestLow = runLow;
                }
            }
            else
            {
                currentRun = 0;
            }
        }

        if (maxRun >= minConsecutive)
        {
            return (true, maxRun, bestHigh, bestLow);
        }

        return (false, maxRun, 0m, 0m);
    }

    public static decimal ComputeRvol(IReadOnlyList<Candle> candles, int currentIndex, int period = 20)
    {
        if (currentIndex < period) return 0m;
        var sum = 0m;
        for (var i = currentIndex - period; i < currentIndex; i++)
        {
            sum += candles[i].Volume;
        }
        var avg = sum / period;
        if (avg <= 0m) return 0m;
        return Math.Round(candles[currentIndex].Volume / avg, 2);
    }
}
