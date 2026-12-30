using System.Text.RegularExpressions;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Analytics;

public sealed record UnderlyingScoreBreakdown(
    string Symbol,
    decimal FundamentalScore,
    decimal TechnicalScore,
    decimal SentimentalScore,
    decimal CompositeScore,
    bool HasFundamentals,
    bool HasTechnicals,
    bool HasSentiment,
    string FundamentalSummary,
    string TechnicalSummary,
    string SentimentalSummary,
    DateTimeOffset ComputedAtUtc);

public static partial class UnderlyingScoreCalculator
{
    [GeneratedRegex(@"^([A-Z&\-\.]+?)(?:\d{2}[A-Z]{3}|\d+(?:CE|PE)?$|FUT$|-EQ$)", RegexOptions.Compiled)]
    private static partial Regex DerivativePrefixRegex();

    public static string NormalizeUnderlyingSymbol(string? rawSymbol)
    {
        if (string.IsNullOrWhiteSpace(rawSymbol)) return string.Empty;
        var clean = rawSymbol.Trim().ToUpperInvariant();
        if (clean.EndsWith("-EQ", StringComparison.Ordinal)) clean = clean[..^3];
        if (clean.StartsWith("NIFTY 50", StringComparison.Ordinal) || clean == "NIFTY50") return "NIFTY";
        if (clean.StartsWith("BANK NIFTY", StringComparison.Ordinal) || clean == "NIFTY BANK") return "BANKNIFTY";
        if (clean.StartsWith("INDIA VIX", StringComparison.Ordinal)) return "INDIAVIX";

        var m = DerivativePrefixRegex().Match(clean);
        if (m.Success && m.Groups[1].Value.Length >= 2)
        {
            return m.Groups[1].Value;
        }
        return clean;
    }

    public static UnderlyingScoreBreakdown Compute(
        string symbol,
        FundamentalSnapshot? fundamentals,
        TechnicalIndicatorSummary? technicals,
        IReadOnlyList<NewsIntelligenceItem>? news,
        DateTimeOffset nowUtc)
    {
        var norm = NormalizeUnderlyingSymbol(symbol);
        var (fundScore, hasFund, fundSummary) = ScoreFundamentals(fundamentals);
        var (techScore, hasTech, techSummary) = ScoreTechnicals(technicals);
        var (sentScore, hasSent, sentSummary) = ScoreSentiment(norm, news);

        decimal weightSum = 0m;
        decimal weighted = 0m;
        if (hasFund) { weighted += fundScore * 0.35m; weightSum += 0.35m; }
        if (hasTech) { weighted += techScore * 0.40m; weightSum += 0.40m; }
        if (hasSent) { weighted += sentScore * 0.25m; weightSum += 0.25m; }

        var composite = weightSum > 0m ? Math.Round(weighted / weightSum, 1) : 0m;

        return new UnderlyingScoreBreakdown(
            norm,
            fundScore,
            techScore,
            sentScore,
            composite,
            hasFund,
            hasTech,
            hasSent,
            fundSummary,
            techSummary,
            sentSummary,
            nowUtc);
    }

    private static (decimal Score, bool HasData, string Summary) ScoreFundamentals(FundamentalSnapshot? f)
    {
        if (f is null)
        {
            return (0m, false, "Fundamentals provider not configured");
        }

        decimal score = 50m;
        var notes = new List<string>();

        if (f.RoePct.HasValue)
        {
            if (f.RoePct >= 18m) score += 12m;
            else if (f.RoePct >= 12m) score += 6m;
            else if (f.RoePct < 6m) score -= 10m;
            notes.Add($"ROE {f.RoePct:0.0}%");
        }
        if (f.RocePct.HasValue)
        {
            if (f.RocePct >= 18m) score += 10m;
            else if (f.RocePct >= 12m) score += 5m;
            else if (f.RocePct < 8m) score -= 8m;
            notes.Add($"ROCE {f.RocePct:0.0}%");
        }
        if (f.DebtToEquity.HasValue)
        {
            if (f.DebtToEquity <= 0.4m) score += 10m;
            else if (f.DebtToEquity <= 1.0m) score += 4m;
            else if (f.DebtToEquity > 1.8m) score -= 12m;
            notes.Add($"D/E {f.DebtToEquity:0.00}");
        }
        if (f.ProfitGrowthPct.HasValue)
        {
            if (f.ProfitGrowthPct >= 15m) score += 10m;
            else if (f.ProfitGrowthPct >= 5m) score += 4m;
            else if (f.ProfitGrowthPct < 0m) score -= 10m;
            notes.Add($"PAT {f.ProfitGrowthPct:+0.0;-0.0;0}%");
        }
        if (f.FreeCashFlowCr.HasValue)
        {
            score += f.FreeCashFlowCr > 0m ? 8m : -6m;
        }
        if (f.PeRatio is > 0m)
        {
            if (f.PeRatio <= 25m) score += 5m;
            else if (f.PeRatio > 60m) score -= 6m;
            notes.Add($"PE {f.PeRatio:0.0}");
        }

        var clamped = Math.Round(Math.Clamp(score, 0m, 100m), 1);
        return (clamped, true, notes.Count > 0 ? string.Join(" · ", notes.Take(4)) : $"{f.Provider} ({f.Quality})");
    }

    private static (decimal Score, bool HasData, string Summary) ScoreTechnicals(TechnicalIndicatorSummary? t)
    {
        if (t is null || t.LastClose <= 0m)
        {
            return (0m, false, "No candle history available");
        }

        decimal score = 50m;
        var notes = new List<string>();

        if (t.Sma20.HasValue)
        {
            score += t.LastClose > t.Sma20.Value ? 8m : -8m;
            notes.Add(t.LastClose > t.Sma20.Value ? ">20DMA" : "<20DMA");
        }
        if (t.Sma50.HasValue)
        {
            score += t.LastClose > t.Sma50.Value ? 8m : -8m;
            notes.Add(t.LastClose > t.Sma50.Value ? ">50DMA" : "<50DMA");
        }
        if (t.Ema9.HasValue && t.Ema21.HasValue)
        {
            score += t.Ema9.Value > t.Ema21.Value ? 7m : -7m;
        }
        if (t.Rsi14.HasValue)
        {
            if (t.Rsi14 is >= 50m and <= 70m) score += 9m;
            else if (t.Rsi14 is >= 40m and < 50m) score += 2m;
            else if (t.Rsi14 > 78m) score -= 4m;
            else if (t.Rsi14 < 35m) score -= 10m;
            notes.Add($"RSI {t.Rsi14:0.0}");
        }
        if (t.Macd.HasValue && t.MacdSignal.HasValue)
        {
            score += t.Macd.Value > t.MacdSignal.Value ? 7m : -7m;
        }
        if (t.Rvol >= 1.5m) { score += 8m; notes.Add($"RVOL {t.Rvol:0.0}x"); }
        else if (t.Rvol >= 1.1m) score += 4m;

        if (t.IsHigherHighHigherLow) score += 5m;
        if (t.BullishBreakout) { score += 6m; notes.Add("Breakout"); }
        if (t.BearishBreakdown) { score -= 8m; notes.Add("Breakdown"); }

        var clamped = Math.Round(Math.Clamp(score, 0m, 100m), 1);
        return (clamped, true, notes.Count > 0 ? string.Join(" · ", notes.Take(4)) : $"Close ₹{t.LastClose:0.00}");
    }

    private static (decimal Score, bool HasData, string Summary) ScoreSentiment(
        string symbol,
        IReadOnlyList<NewsIntelligenceItem>? news)
    {
        if (news is null || news.Count == 0)
        {
            return (50m, false, "No recent news items (neutral 50)");
        }

        var direct = news
            .Where(n => n.AffectedEntities.Any(s => NormalizeUnderlyingSymbol(s).Equals(symbol, StringComparison.OrdinalIgnoreCase))
                        || n.Headline.Contains(symbol, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var pool = direct.Count > 0 ? direct : news.Take(15).ToList();
        var weightedSum = pool.Sum(n => n.SentimentScore * Math.Max(10m, n.CredibilityScore));
        var totalWeight = pool.Sum(n => Math.Max(10m, n.CredibilityScore));
        var avg = totalWeight > 0m ? Math.Round(Math.Clamp(weightedSum / totalWeight, 0m, 100m), 1) : 50m;

        var scope = direct.Count > 0 ? $"{direct.Count} {symbol} headline(s)" : $"Market-wide ({pool.Count} items)";
        return (avg, true, $"{scope} · Avg {avg:0}/100");
    }
}
