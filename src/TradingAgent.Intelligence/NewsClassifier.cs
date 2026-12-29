using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Intelligence;

/// <summary>
/// Deterministic news & geopolitical event classifier (geography, category, credibility,
/// severity, 0-100 sentiment, India sensitivity, entity/sector/commodity impact, and SHA-256 deduplication).
/// </summary>
public static class NewsClassifier
{
    private static readonly string[] PositiveWords =
        ["surge", "growth", "profit", "beat", "upgrade", "rate cut", "expansion", "rally", "boost", "strong", "stimulus", "inflow", "approval", "record high", "dividend", "order win"];

    private static readonly string[] NegativeWords =
        ["crash", "loss", "downgrade", "sanction", "war", "conflict", "tariff", "inflation", "default", "penalty", "ban", "strike", "outflow", "fraud", "warning", "weak", "deficit", "hike", "attack", "disruption", "outage"];

    private static readonly (string Keyword, string Category, NewsSeverity BaseSeverity)[] CategoryRules =
    [
        ("war|conflict|missile|sanction|border|geopolitic|troop", "Geopolitical Conflict", NewsSeverity.Critical),
        ("crude|brent|wti|opec|oil|gas|lng", "Oil & Gas", NewsSeverity.High),
        ("rbi|repo rate|monetary policy|fed|fomc|interest rate|liquidity|crr", "Monetary Policy", NewsSeverity.High),
        ("cpi|wpi|inflation|deflation", "Inflation", NewsSeverity.Medium),
        ("tariff|duty|export ban|import duty|trade war", "Tariffs & Trade", NewsSeverity.High),
        ("election|budget|parliament|cabinet|policy", "Elections & Policy", NewsSeverity.Medium),
        ("earnings|results|quarter|q1|q2|q3|q4|profit|revenue", "Earnings", NewsSeverity.Medium),
        ("sebi|regulation|circular|compliance|penalty|order|direction", "Regulation", NewsSeverity.Medium),
        ("bank|npa|stress|liquidity crunch|insolvency|rbi action", "Banking Stress", NewsSeverity.High),
        ("rupee|usd/inr|inr|forex|fx|dollar|currency", "Currency", NewsSeverity.Medium),
        ("supply chain|port|shipping|red sea|semiconductor|shortage", "Supply-Chain Disruption", NewsSeverity.High),
        ("flood|earthquake|cyclone|disaster|storm", "Natural Disaster", NewsSeverity.Medium),
        ("outage|blackout|cyber|grid|downtime", "Infrastructure Outage", NewsSeverity.Medium)
    ];

    private static readonly (string Keyword, string Geo, decimal Sensitivity)[] GeoRules =
    [
        ("india|rbi|sebi|nifty|mumbai|delhi|rupee|bse|nse|monsoon", "India", 95m),
        ("pakistan|bangladesh|sri lanka|nepal|china|lac", "India / Neighbour", 80m),
        ("us |usa|united states|fed |fomc|wall street|treasury|dollar", "United States", 82m),
        ("israel|iran|gaza|saudi|uae|red sea|middle east|opec|hormuz", "Middle East", 88m),
        ("taiwan|japan|boj|korea|beijing|east asia|shanghai", "China / East Asia", 72m),
        ("russia|ukraine|europe|ecb|uk |germany|euro", "Russia / Europe", 74m)
    ];

    private static readonly (string Keyword, string Sector)[] SectorRules =
    [
        ("bank|rbi|repo|credit|lending|deposit|npa|crr|hdfc|icici|sbi|kotak|axis", "NIFTY BANK"),
        ("it |software|infosys|tcs|wipro|tech|ai |nasdaq|us fed", "NIFTY IT"),
        ("oil|gas|crude|brent|reliance|ongc|bpcl|hpcl|paint|tyre|aviation", "NIFTY ENERGY"),
        ("auto|ev |maruti|tata motors|m&m|bajaj|hero", "NIFTY AUTO"),
        ("pharma|fda|drug|hospital|sun pharma|cipla|dr reddy", "NIFTY PHARMA"),
        ("steel|metal|copper|aluminium|china|tata steel|hindalco|jsw", "NIFTY METAL"),
        ("fmcg|monsoon|rural|itc|hul|inflation|food", "NIFTY FMCG"),
        ("power|grid|ntpc|energy|solar|renewable", "NIFTY INFRA")
    ];

    private static readonly string[] KnownEntities =
    [
        "NIFTY", "BANKNIFTY", "RELIANCE", "HDFCBANK", "ICICIBANK", "INFY", "TCS", "SBIN",
        "AXISBANK", "KOTAKBANK", "LT", "ITC", "BHARTIARTL", "BAJFINANCE", "HINDUNILVR",
        "MARUTI", "SUNPHARMA", "TATAMOTORS", "TATASTEEL", "NTPC", "POWERGRID", "RBI", "SEBI", "FED"
    ];

    private static readonly string[] Commodities = ["Crude Oil", "Natural Gas", "Gold", "Silver", "Copper", "Steel", "Wheat"];

    public static NewsIntelligenceItem Classify(
        string headline,
        string source,
        string? url,
        string? excerpt,
        DateTimeOffset publishedAtUtc,
        decimal sourceCredibility,
        NewsVerificationStatus verification,
        DateTimeOffset ingestedAtUtc)
    {
        var text = $"{headline} {excerpt}".ToLowerInvariant();

        var category = "General Macro";
        var severity = NewsSeverity.Low;
        foreach (var (pattern, cat, sev) in CategoryRules)
        {
            if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase))
            {
                category = cat;
                severity = sev;
                break;
            }
        }

        var geo = "Global";
        var sensitivity = 45m;
        foreach (var (pattern, g, sens) in GeoRules)
        {
            if (Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase))
            {
                geo = g;
                sensitivity = sens;
                break;
            }
        }

        var posHits = PositiveWords.Count(w => text.Contains(w, StringComparison.Ordinal));
        var negHits = NegativeWords.Count(w => text.Contains(w, StringComparison.Ordinal));
        var sentiment = Math.Clamp(50m + (posHits - negHits) * 12m, 0m, 100m);
        var impact = sentiment >= 60m ? "POSITIVE" : sentiment <= 40m ? "NEGATIVE" : "NEUTRAL";
        var impactColor = impact switch
        {
            "POSITIVE" => "GREEN",
            "NEGATIVE" => "RED",
            _ => "AMBER"
        };

        var sectors = SectorRules
            .Where(s => Regex.IsMatch(text, s.Keyword, RegexOptions.IgnoreCase))
            .Select(s => s.Sector)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var entities = KnownEntities
            .Where(e => text.Contains(e.ToLowerInvariant(), StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var comms = Commodities
            .Where(c => text.Contains(c.Split(' ')[0].ToLowerInvariant(), StringComparison.Ordinal))
            .ToList();

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{headline.Trim().ToLowerInvariant()}|{source.Trim().ToLowerInvariant()}"));
        var hash = Convert.ToHexString(hashBytes)[..24];

        var guidBytes = new byte[16];
        Array.Copy(hashBytes, guidBytes, 16);
        var eventId = new Guid(guidBytes);

        return new NewsIntelligenceItem(
            EventId: eventId,
            Headline: headline.Trim(),
            Source: source.Trim(),
            Url: url,
            Excerpt: excerpt is { Length: > 320 } ? excerpt[..320] + "…" : excerpt?.Trim(),
            PublishedAtUtc: publishedAtUtc,
            IngestedAtUtc: ingestedAtUtc,
            ExpiresAtUtc: publishedAtUtc.AddHours(severity == NewsSeverity.Critical ? 72 : 24),
            Geography: geo,
            Category: category,
            CredibilityScore: sourceCredibility,
            Severity: severity,
            SentimentScore: sentiment,
            IndiaSensitivityScore: sensitivity,
            VerificationStatus: verification,
            AffectedEntities: entities,
            AffectedSectors: sectors,
            AffectedCommodities: comms,
            ContentHash: hash,
            Impact: impact,
            ImpactColor: impactColor);
    }
}
