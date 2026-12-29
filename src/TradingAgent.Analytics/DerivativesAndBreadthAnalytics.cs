using TradingAgent.Domain.Universal;

namespace TradingAgent.Analytics;

public static class DerivativesAndBreadthAnalytics
{
    public static string ClassifyPriceOi(decimal priceChangePct, decimal oiChangePct)
    {
        if (priceChangePct >= 0m && oiChangePct > 0m) return "Long Buildup";
        if (priceChangePct < 0m && oiChangePct > 0m) return "Short Buildup";
        if (priceChangePct >= 0m && oiChangePct < 0m) return "Short Covering";
        if (priceChangePct < 0m && oiChangePct < 0m) return "Long Unwinding";
        return "Neutral";
    }

    public static MarketBreadthSnapshot ComputeBreadth(
        DateOnly sessionDateIst,
        string universe,
        IReadOnlyList<NormalizedQuote> quotes,
        IReadOnlyList<TechnicalIndicatorSummary> technicals,
        string provider,
        DateTimeOffset nowUtc)
    {
        var adv = quotes.Count(q => q.PreviousClose > 0 && q.LastTradedPrice > q.PreviousClose);
        var dec = quotes.Count(q => q.PreviousClose > 0 && q.LastTradedPrice < q.PreviousClose);
        var unch = Math.Max(0, quotes.Count - adv - dec);
        var ratio = dec > 0 ? Math.Round((decimal)adv / dec, 2) : (adv > 0 ? adv : 0m);

        var newHighs = technicals.Count(t => t.Week52High.HasValue && t.LastClose >= t.Week52High.Value * 0.99m);
        var newLows = technicals.Count(t => t.Week52Low.HasValue && t.LastClose <= t.Week52Low.Value * 1.01m);
        var a20 = technicals.Count(t => t.Sma20.HasValue && t.LastClose > t.Sma20.Value);
        var a50 = technicals.Count(t => t.Sma50.HasValue && t.LastClose > t.Sma50.Value);
        var a200 = technicals.Count(t => t.Sma200.HasValue && t.LastClose > t.Sma200.Value);

        var quality = quotes.Count == 0 ? DataQualityStatus.Missing
            : quotes.Any(q => q.Quality == DataQualityStatus.Stale) ? DataQualityStatus.Partial
            : DataQualityStatus.Valid;

        return new MarketBreadthSnapshot(
            sessionDateIst, universe, adv, dec, unch, ratio,
            newHighs, newLows, a20, a50, a200, quotes.Count,
            provider, quality, nowUtc);
    }

    /// <summary>
    /// Implements the 100-point 52-Week-Low Recovery scoring engine (§16):
    /// Fundamentals (35) + Technicals (25) + Sentiment (20) + Institutional/Volume (10) + Liquidity (10).
    /// Missing fields never receive positive points and mark coverage transparently.
    /// </summary>
    public static (SetupScore Score, IReadOnlyList<string> MissingFields, IReadOnlyList<string> Evidence, bool IsProvisional) Score52WeekRecovery(
        FundamentalSnapshot? fund,
        TechnicalIndicatorSummary tech,
        decimal? avgTradedValueCr,
        decimal? sentimentScore0To100)
    {
        var missing = new List<string>();
        var evidence = new List<string>();

        // Fundamentals (max 35)
        decimal fundScore = 0m, fundMax = 0m;
        if (fund is null)
        {
            missing.Add("fundamentals (entire snapshot missing)");
        }
        else
        {
            if (fund.DebtToEquity.HasValue) { fundMax += 5; fundScore += fund.DebtToEquity <= 0.5m ? 5 : fund.DebtToEquity <= 1.0m ? 3 : 0; } else missing.Add("debtToEquity");
            if (fund.InterestCoverage.HasValue) { fundMax += 4; fundScore += fund.InterestCoverage >= 5m ? 4 : fund.InterestCoverage >= 2.5m ? 2 : 0; } else missing.Add("interestCoverage");
            if (fund.OperatingCashFlowCr.HasValue) { fundMax += 4; fundScore += fund.OperatingCashFlowCr > 0 ? 4 : 0; } else missing.Add("operatingCashFlow");
            if (fund.FreeCashFlowCr.HasValue) { fundMax += 3; fundScore += fund.FreeCashFlowCr > 0 ? 3 : 0; } else missing.Add("freeCashFlow");
            if (fund.RocePct.HasValue) { fundMax += 4; fundScore += fund.RocePct >= 15 ? 4 : fund.RocePct >= 10 ? 2 : 0; } else missing.Add("rocePct");
            if (fund.RevenueGrowthPct.HasValue) { fundMax += 5; fundScore += fund.RevenueGrowthPct >= 10 ? 5 : fund.RevenueGrowthPct > 0 ? 3 : 0; } else missing.Add("revenueGrowthPct");
            if (fund.ProfitGrowthPct.HasValue) { fundMax += 5; fundScore += fund.ProfitGrowthPct >= 10 ? 5 : fund.ProfitGrowthPct > 0 ? 3 : 0; } else missing.Add("profitGrowthPct");
            if (fund.PeRatio.HasValue) { fundMax += 5; fundScore += fund.PeRatio is > 0 and <= 25 ? 5 : fund.PeRatio is > 25 and <= 40 ? 2.5m : 0; } else missing.Add("peRatio");
        }

        // Technicals (max 25)
        decimal techScore = 0m, techMax = 25m;
        if (tech.Sma20.HasValue && tech.LastClose > tech.Sma20.Value) { techScore += 6; evidence.Add("Reclaimed 20 DMA"); }
        if (tech.Sma50.HasValue && tech.LastClose > tech.Sma50.Value) { techScore += 5; evidence.Add("Above 50 DMA"); }
        if (tech.Rsi14.HasValue && tech.Rsi14 is >= 40 and <= 65) { techScore += 5; evidence.Add($"Constructive RSI {tech.Rsi14:0.0}"); }
        if (tech.Macd.HasValue && tech.MacdSignal.HasValue && tech.Macd > tech.MacdSignal) { techScore += 5; evidence.Add("MACD bullish cross"); }
        if (tech.IsHigherHighHigherLow) { techScore += 4; evidence.Add("Higher-high/higher-low base"); }

        // Sentiment (max 20)
        decimal sentScore = 0m, sentMax = 0m;
        if (sentimentScore0To100.HasValue)
        {
            sentMax = 20m;
            sentScore = Math.Round(Math.Clamp(sentimentScore0To100.Value, 0, 100) / 100m * 20m, 1);
            evidence.Add($"News sentiment {sentimentScore0To100.Value:0}/100");
        }
        else
        {
            missing.Add("newsSentiment");
        }

        // Volume / Institutional Accumulation (max 10)
        decimal volScore = tech.Rvol >= 1.8m ? 10 : tech.Rvol >= 1.2m ? 6 : tech.Rvol >= 0.8m ? 3 : 0;
        if (volScore >= 6) evidence.Add($"RVOL accumulation {tech.Rvol:0.00}x");

        // Liquidity (max 10)
        decimal liqScore = 0m, liqMax = 0m;
        if (avgTradedValueCr.HasValue)
        {
            liqMax = 10m;
            liqScore = avgTradedValueCr >= 25m ? 10 : avgTradedValueCr >= 5m ? 6 : 2;
        }
        else
        {
            missing.Add("avgTradedValue");
        }

        var rawScore = fundScore + techScore + sentScore + volScore + liqScore;
        var maxPossible = fundMax + techMax + sentMax + 10m + liqMax;
        var coveragePct = Math.Round(maxPossible / 100m * 100m, 1);
        var penalty = Math.Round((100m - maxPossible) * 0.15m, 1);
        var finalScore = Math.Max(0m, Math.Round(rawScore, 1));
        var isProvisional = fundMax < 20m;

        var score = new SetupScore(
            TechnicalScore: techScore,
            FundamentalScore: fundScore,
            SentimentScore: sentScore,
            VolumeScore: volScore,
            LiquidityScore: liqScore,
            RawScore: rawScore,
            MaxPossibleScore: maxPossible,
            MissingDataPenalty: penalty,
            DataCoveragePct: coveragePct,
            CombinedScore: finalScore,
            Explanation: isProvisional
                ? $"Provisional ({coveragePct:0}% data coverage). Fundamentals missing/incomplete — never counted as positive."
                : $"Full coverage ({coveragePct:0}%). Score {finalScore:0.0}/{maxPossible:0}.");

        return (score, missing, evidence, isProvisional);
    }
}
