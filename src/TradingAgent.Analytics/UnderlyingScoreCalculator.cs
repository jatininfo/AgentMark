using System.Text.RegularExpressions;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Analytics;

public enum ScoringAssetClass
{
    SwingStock,
    IntradayOption,
    Commodity
}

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
    DateTimeOffset ComputedAtUtc,
    string AssetClass = "SwingStock",
    string Weights = "T:35% / F:45% / S:20%");

public static partial class UnderlyingScoreCalculator
{
    [GeneratedRegex(@"^([A-Z&\-\.]+?)(?:\d{2}[A-Z]{3}|\d+(?:CE|PE)?$|FUT$|-EQ$)", RegexOptions.Compiled)]
    private static partial Regex DerivativePrefixRegex();

    private static readonly HashSet<string> IndexOptionSymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "NIFTY", "BANKNIFTY", "FINNIFTY", "MIDCPNIFTY", "SENSEX", "BANKEX"
    };

    private static readonly HashSet<string> CommoditySymbols = new(StringComparer.OrdinalIgnoreCase)
    {
        "GOLD", "SILVER", "CRUDEOIL", "BRENT", "WTI", "NATURALGAS", "COPPER", "ZINC", "ALUMINIUM",
        "GC=F", "SI=F", "CL=F", "BZ=F", "NG=F", "HG=F"
    };

    public static ScoringAssetClass ClassifyAsset(string? rawSymbol)
    {
        var norm = NormalizeUnderlyingSymbol(rawSymbol);
        if (CommoditySymbols.Contains(norm)) return ScoringAssetClass.Commodity;
        if (IndexOptionSymbols.Contains(norm)) return ScoringAssetClass.IntradayOption;
        if (!string.IsNullOrWhiteSpace(rawSymbol))
        {
            var upper = rawSymbol.Trim().ToUpperInvariant();
            if (Regex.IsMatch(upper, @"\d+(?:CE|PE)$"))
            {
                return ScoringAssetClass.IntradayOption;
            }
        }
        return ScoringAssetClass.SwingStock;
    }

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
        DateTimeOffset nowUtc,
        MacroSnapshot? macro = null,
        decimal? putCallRatio = null,
        decimal? indiaVix = null,
        decimal? fiiNetCr = null,
        decimal? gdeltToneScore = null)
    {
        var norm = NormalizeUnderlyingSymbol(symbol);
        var assetClass = ClassifyAsset(symbol);

        var (fundScore, hasFund, fundSummary) = assetClass == ScoringAssetClass.SwingStock
            ? ScoreFundamentals(fundamentals)
            : ScoreMacroAndSupplyDemand(norm, assetClass, macro, fundamentals);

        var (techScore, hasTech, techSummary) = ScoreTechnicals(technicals);
        var (sentScore, hasSent, sentSummary) = ScoreSentiment(norm, news, putCallRatio, indiaVix, fiiNetCr, gdeltToneScore);

        var (wTech, wFund, wSent, weightsLabel) = assetClass switch
        {
            ScoringAssetClass.IntradayOption => (0.60m, 0.10m, 0.30m, "T:60% / F:10% / S:30%"),
            ScoringAssetClass.Commodity => (0.40m, 0.35m, 0.25m, "T:40% / F:35% / S:25%"),
            _ => (0.35m, 0.45m, 0.20m, "T:35% / F:45% / S:20%")
        };

        decimal weightSum = 0m;
        decimal weighted = 0m;
        if (hasFund) { weighted += fundScore * wFund; weightSum += wFund; }
        if (hasTech) { weighted += techScore * wTech; weightSum += wTech; }
        if (hasSent) { weighted += sentScore * wSent; weightSum += wSent; }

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
            nowUtc,
            assetClass.ToString(),
            weightsLabel);
    }

    private static (decimal Score, bool HasData, string Summary) ScoreMacroAndSupplyDemand(
        string symbol,
        ScoringAssetClass assetClass,
        MacroSnapshot? macro,
        FundamentalSnapshot? f)
    {
        if (macro is null && f is null)
        {
            return (0m, false, assetClass == ScoringAssetClass.Commodity
                ? "Macro / COT / EIA data unavailable"
                : "Macro context unavailable");
        }

        decimal score = 55m;
        var notes = new List<string>();

        if (macro is not null)
        {
            if (macro.UsdInrChangePct.HasValue)
            {
                if (assetClass == ScoringAssetClass.Commodity && symbol is "GOLD" or "SILVER" or "GC=F" or "SI=F")
                {
                    score += macro.UsdInrChangePct > 0m ? 6m : -4m;
                }
                else
                {
                    score += macro.UsdInrChangePct <= 0m ? 8m : -6m;
                }
                notes.Add($"USD/INR {macro.UsdInrChangePct:+0.00;-0.00;0}%");
            }
            if (macro.Us10YearYield.HasValue)
            {
                if (macro.Us10YearYield <= 4.2m) score += 8m;
                else if (macro.Us10YearYield >= 4.7m) score -= 8m;
                notes.Add($"US10Y {macro.Us10YearYield:0.00}%");
            }
            if (macro.BrentCrude.HasValue)
            {
                if (assetClass == ScoringAssetClass.Commodity && symbol is "CRUDEOIL" or "BRENT" or "WTI" or "CL=F" or "BZ=F")
                {
                    score += macro.BrentCrude >= 70m ? 10m : 4m;
                }
                else
                {
                    score += macro.BrentCrude <= 82m ? 6m : -8m;
                }
                notes.Add($"Brent ${macro.BrentCrude:0.0}");
            }
            if (macro.UsSp500ChangePct.HasValue)
            {
                score += macro.UsSp500ChangePct >= 0m ? 6m : -6m;
            }
        }

        var clamped = Math.Round(Math.Clamp(score, 0m, 100m), 1);
        return (clamped, true, notes.Count > 0 ? string.Join(" · ", notes.Take(3)) : "Macro snapshot");
    }

    private static (decimal Score, bool HasData, string Summary) ScoreFundamentals(FundamentalSnapshot? f)
    {
        if (f is null)
        {
            return (0m, false, "Fundamentals unavailable");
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
            if (f.PeRatio <= 25m) score += 6m;
            else if (f.PeRatio > 60m) score -= 6m;
            notes.Add($"PE {f.PeRatio:0.0}");
        }
        if (f.Week52High is > 0m && f.Week52Low is > 0m && f.MarketCapCr is > 0m)
        {
            notes.Add($"MCap ₹{f.MarketCapCr:N0}Cr");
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
        IReadOnlyList<NewsIntelligenceItem>? news,
        decimal? putCallRatio,
        decimal? indiaVix,
        decimal? fiiNetCr,
        decimal? gdeltToneScore)
    {
        var components = new List<(decimal Value, decimal Weight, string Label)>();

        if (news is { Count: > 0 })
        {
            var direct = news
                .Where(n => n.AffectedEntities.Any(s => NormalizeUnderlyingSymbol(s).Equals(symbol, StringComparison.OrdinalIgnoreCase))
                            || n.Headline.Contains(symbol, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var pool = direct.Count > 0 ? direct : news.Take(15).ToList();
            var weightedSum = pool.Sum(n => n.SentimentScore * Math.Max(10m, n.CredibilityScore));
            var totalWeight = pool.Sum(n => Math.Max(10m, n.CredibilityScore));
            var avg = totalWeight > 0m ? Math.Clamp(weightedSum / totalWeight, 0m, 100m) : 50m;
            var scope = direct.Count > 0 ? $"{direct.Count} {symbol} news" : $"Market news ({pool.Count})";
            components.Add((avg, direct.Count > 0 ? 0.55m : 0.35m, $"{scope} {avg:0}/100"));
        }

        if (gdeltToneScore.HasValue)
        {
            var g = Math.Clamp(gdeltToneScore.Value, 0m, 100m);
            components.Add((g, 0.25m, $"GDELT {g:0}/100"));
        }

        if (putCallRatio.HasValue && putCallRatio.Value > 0m)
        {
            var pcrScore = putCallRatio.Value switch
            {
                >= 1.15m => 72m,
                >= 0.90m => 60m,
                >= 0.70m => 48m,
                _ => 34m
            };
            components.Add((pcrScore, 0.25m, $"PCR {putCallRatio:0.00}"));
        }

        if (indiaVix.HasValue && indiaVix.Value > 0m)
        {
            var vixScore = indiaVix.Value switch
            {
                <= 13m => 70m,
                <= 17m => 58m,
                <= 22m => 44m,
                _ => 30m
            };
            components.Add((vixScore, 0.20m, $"VIX {indiaVix:0.0}"));
        }

        if (fiiNetCr.HasValue)
        {
            var fiiScore = fiiNetCr.Value >= 500m ? 75m : fiiNetCr.Value > 0m ? 62m : fiiNetCr.Value <= -1000m ? 30m : 42m;
            components.Add((fiiScore, 0.20m, $"FII {(fiiNetCr >= 0 ? "+" : "")}{fiiNetCr:0}Cr"));
        }

        if (components.Count == 0)
        {
            return (50m, false, "No news or market-implied sentiment available");
        }

        var wTotal = components.Sum(c => c.Weight);
        var final = Math.Round(Math.Clamp(components.Sum(c => c.Value * c.Weight) / wTotal, 0m, 100m), 1);
        return (final, true, string.Join(" · ", components.Select(c => c.Label).Take(3)));
    }
}
