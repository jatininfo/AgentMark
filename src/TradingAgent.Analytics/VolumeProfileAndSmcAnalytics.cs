using TradingAgent.Domain.Universal;

namespace TradingAgent.Analytics;

public static class VolumeProfileAndSmcAnalytics
{
    /// <summary>
    /// Computes Session VWAP, Anchored VWAP, VWAP ±1σ bands, and an OHLCV-based Volume Profile
    /// (POC, VAH, VAL, HVN, LVN). Explicitly marked as approximation when not built from tick-level trades.
    /// </summary>
    public static VolumeProfileResult ComputeVolumeProfile(IReadOnlyList<NormalizedCandle> candles, int numBins = 18)
    {
        if (candles.Count == 0)
        {
            return new VolumeProfileResult(0, 0, 0, 0, 0, 0, 0, [], true, "No candles available.");
        }

        var ordered = candles.OrderBy(c => c.StartTimeUtc).ToList();
        var minPrice = ordered.Min(c => c.Low);
        var maxPrice = ordered.Max(c => c.High);
        var totalVol = ordered.Sum(c => c.Volume);

        // Session VWAP & std dev band
        decimal cumPv = 0m, cumV = 0m;
        var typPrices = new List<(decimal Tp, long Vol)>(ordered.Count);
        foreach (var c in ordered)
        {
            var tp = (c.High + c.Low + c.Close) / 3m;
            cumPv += tp * c.Volume;
            cumV += c.Volume;
            typPrices.Add((tp, c.Volume));
        }

        var vwap = cumV > 0m ? Math.Round(cumPv / cumV, 2) : ordered[^1].Close;
        var variance = cumV > 0m
            ? typPrices.Sum(x => x.Vol * (x.Tp - vwap) * (x.Tp - vwap)) / cumV
            : 0m;
        var stdDev = (decimal)Math.Sqrt((double)Math.Max(0m, variance));

        // Anchored VWAP from session low bar
        var anchorIdx = 0;
        var lowest = decimal.MaxValue;
        for (var i = 0; i < ordered.Count; i++)
        {
            if (ordered[i].Low < lowest)
            {
                lowest = ordered[i].Low;
                anchorIdx = i;
            }
        }
        decimal ancPv = 0m, ancV = 0m;
        for (var i = anchorIdx; i < ordered.Count; i++)
        {
            var tp = (ordered[i].High + ordered[i].Low + ordered[i].Close) / 3m;
            ancPv += tp * ordered[i].Volume;
            ancV += ordered[i].Volume;
        }
        var anchoredVwap = ancV > 0m ? Math.Round(ancPv / ancV, 2) : vwap;

        // Volume profile histogram bins
        var binsCount = Math.Clamp(numBins, 8, 40);
        var span = Math.Max(0.05m, maxPrice - minPrice);
        var step = span / binsCount;
        var volumes = new long[binsCount];

        foreach (var c in ordered)
        {
            var tp = (c.High + c.Low + c.Close) / 3m;
            var idx = (int)Math.Clamp(Math.Floor((tp - minPrice) / step), 0, binsCount - 1);
            volumes[idx] += c.Volume;
        }

        var pocIdx = 0;
        for (var i = 1; i < binsCount; i++)
        {
            if (volumes[i] > volumes[pocIdx]) pocIdx = i;
        }

        // Value area covers ~70% of volume expanding outward from POC
        var targetVol = totalVol * 0.70m;
        long accVol = volumes[pocIdx];
        int lowIdx = pocIdx, highIdx = pocIdx;
        while (accVol < targetVol && (lowIdx > 0 || highIdx < binsCount - 1))
        {
            var nextLow = lowIdx > 0 ? volumes[lowIdx - 1] : -1;
            var nextHigh = highIdx < binsCount - 1 ? volumes[highIdx + 1] : -1;
            if (nextHigh >= nextLow && highIdx < binsCount - 1)
            {
                highIdx++;
                accVol += volumes[highIdx];
            }
            else if (lowIdx > 0)
            {
                lowIdx--;
                accVol += volumes[lowIdx];
            }
            else break;
        }

        var avgBinVol = volumes.Average();
        var binList = new List<(decimal PriceLevel, long Volume, string NodeType)>(binsCount);
        for (var i = 0; i < binsCount; i++)
        {
            var level = Math.Round(minPrice + (i + 0.5m) * step, 2);
            var nodeType = i == pocIdx ? "POC"
                : volumes[i] >= avgBinVol * 1.35 ? "HVN"
                : volumes[i] <= avgBinVol * 0.55 ? "LVN"
                : "NORMAL";
            binList.Add((level, volumes[i], nodeType));
        }

        return new VolumeProfileResult(
            PointOfControl: Math.Round(minPrice + (pocIdx + 0.5m) * step, 2),
            ValueAreaHigh: Math.Round(minPrice + (highIdx + 1) * step, 2),
            ValueAreaLow: Math.Round(minPrice + lowIdx * step, 2),
            SessionVwap: vwap,
            AnchoredVwap: anchoredVwap,
            VwapUpperBand: Math.Round(vwap + stdDev, 2),
            VwapLowerBand: Math.Round(vwap - stdDev, 2),
            Bins: binList,
            IsOhlcvApproximation: true,
            Disclaimer: "Derived from OHLCV typical-price volume distribution (not true tick-level order flow/delta).");
    }

    /// <summary>
    /// Parameterized Smart Money Concepts detector (FVG, BOS, CHoCH, Order Block, Liquidity Sweep, EQH/EQL, Premium/Discount).
    /// Reported explicitly as configurable model outputs, never objective facts.
    /// </summary>
    public static IReadOnlyList<SmcStructureItem> DetectSmcStructures(IReadOnlyList<NormalizedCandle> candles, string timeframe)
    {
        var results = new List<SmcStructureItem>();
        if (candles.Count < 10) return results;

        var ordered = candles.OrderBy(c => c.StartTimeUtc).ToList();
        var lastClose = ordered[^1].Close;

        // 1. Fair Value Gaps (3-candle imbalance)
        for (var i = Math.Max(2, ordered.Count - 40); i < ordered.Count; i++)
        {
            var c0 = ordered[i - 2];
            var c2 = ordered[i];
            if (c2.Low > c0.High)
            {
                var active = ordered.Skip(i + 1).All(x => x.Low > c0.High);
                results.Add(new SmcStructureItem(
                    "FVG", "BULLISH", timeframe, c0.High, c2.Low, c2.StartTimeUtc,
                    "3-bar Bullish FVG (c[i].Low > c[i-2].High)", active ? "UNFILLED" : "MITIGATED", c0.High, active));
            }
            else if (c2.High < c0.Low)
            {
                var active = ordered.Skip(i + 1).All(x => x.High < c0.Low);
                results.Add(new SmcStructureItem(
                    "FVG", "BEARISH", timeframe, c2.High, c0.Low, c2.StartTimeUtc,
                    "3-bar Bearish FVG (c[i].High < c[i-2].Low)", active ? "UNFILLED" : "MITIGATED", c0.Low, active));
            }
        }

        // 2. Swing High/Low detection for BOS / CHoCH / Liquidity Sweeps / EQH-EQL
        var swingHighs = new List<(int Idx, decimal Price, DateTimeOffset Time)>();
        var swingLows = new List<(int Idx, decimal Price, DateTimeOffset Time)>();
        for (var i = 2; i < ordered.Count - 2; i++)
        {
            var c = ordered[i];
            if (c.High >= ordered[i - 1].High && c.High >= ordered[i - 2].High && c.High > ordered[i + 1].High && c.High > ordered[i + 2].High)
                swingHighs.Add((i, c.High, c.StartTimeUtc));
            if (c.Low <= ordered[i - 1].Low && c.Low <= ordered[i - 2].Low && c.Low < ordered[i + 1].Low && c.Low < ordered[i + 2].Low)
                swingLows.Add((i, c.Low, c.StartTimeUtc));
        }

        if (swingHighs.Count >= 1)
        {
            var prevHigh = swingHighs[^1];
            if (lastClose > prevHigh.Price)
            {
                results.Add(new SmcStructureItem(
                    "BOS", "BULLISH", timeframe, prevHigh.Price, lastClose, ordered[^1].StartTimeUtc,
                    "Close above prior swing high (configurable 2-bar pivot)", "CONFIRMED", prevHigh.Price, true));
            }
            else if (ordered[^1].High > prevHigh.Price && lastClose < prevHigh.Price)
            {
                results.Add(new SmcStructureItem(
                    "LIQUIDITY_SWEEP", "BEARISH", timeframe, prevHigh.Price, ordered[^1].High, ordered[^1].StartTimeUtc,
                    "Wick sweep above prior swing high followed by close back below", "ACTIVE", ordered[^1].High, true));
            }
        }

        if (swingLows.Count >= 1)
        {
            var prevLow = swingLows[^1];
            if (lastClose < prevLow.Price)
            {
                results.Add(new SmcStructureItem(
                    "BOS", "BEARISH", timeframe, lastClose, prevLow.Price, ordered[^1].StartTimeUtc,
                    "Close below prior swing low (configurable 2-bar pivot)", "CONFIRMED", prevLow.Price, true));
            }
            else if (ordered[^1].Low < prevLow.Price && lastClose > prevLow.Price)
            {
                results.Add(new SmcStructureItem(
                    "LIQUIDITY_SWEEP", "BULLISH", timeframe, ordered[^1].Low, prevLow.Price, ordered[^1].StartTimeUtc,
                    "Wick sweep below prior swing low followed by close back above", "ACTIVE", ordered[^1].Low, true));
            }
        }

        // Equal highs / lows (tolerance 0.15%)
        if (swingHighs.Count >= 2)
        {
            var a = swingHighs[^2];
            var b = swingHighs[^1];
            if (a.Price > 0 && Math.Abs(a.Price - b.Price) / a.Price <= 0.0015m)
            {
                results.Add(new SmcStructureItem(
                    "EQH", "NEUTRAL", timeframe, Math.Min(a.Price, b.Price), Math.Max(a.Price, b.Price), b.Time,
                    "Equal Highs within 0.15% liquidity cluster", "ACTIVE", Math.Max(a.Price, b.Price), true));
            }
        }

        if (swingLows.Count >= 2)
        {
            var a = swingLows[^2];
            var b = swingLows[^1];
            if (a.Price > 0 && Math.Abs(a.Price - b.Price) / a.Price <= 0.0015m)
            {
                results.Add(new SmcStructureItem(
                    "EQL", "NEUTRAL", timeframe, Math.Min(a.Price, b.Price), Math.Max(a.Price, b.Price), b.Time,
                    "Equal Lows within 0.15% liquidity cluster", "ACTIVE", Math.Min(a.Price, b.Price), true));
            }
        }

        // Last opposing candle Order Block (simplified)
        for (var i = ordered.Count - 2; i >= Math.Max(1, ordered.Count - 15); i--)
        {
            var c = ordered[i];
            var next = ordered[i + 1];
            if (c.Close < c.Open && next.Close > next.Open && (next.Close - next.Open) > (c.Open - c.Close) * 1.5m)
            {
                results.Add(new SmcStructureItem(
                    "ORDER_BLOCK", "BULLISH", timeframe, c.Low, c.High, c.StartTimeUtc,
                    "Last bearish candle prior to 1.5x bullish displacement", lastClose >= c.Low ? "ACTIVE" : "INVALIDATED", c.Low, lastClose >= c.Low));
                break;
            }
        }

        // Premium / Discount equilibrium zone
        var rangeHigh = ordered.Max(c => c.High);
        var rangeLow = ordered.Min(c => c.Low);
        var mid = (rangeHigh + rangeLow) / 2m;
        var zoneDir = lastClose < mid ? "DISCOUNT" : "PREMIUM";
        results.Add(new SmcStructureItem(
            "PREMIUM_DISCOUNT", zoneDir, timeframe, zoneDir == "DISCOUNT" ? rangeLow : mid, zoneDir == "DISCOUNT" ? mid : rangeHigh,
            ordered[^1].StartTimeUtc, "Current price relative to 50% equilibrium of lookback range", "CONTEXT", mid, true));

        return results;
    }
}
