using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Intelligence;

/// <summary>
/// Free public corporate fundamentals provider using Screener.in (for NSE equities)
/// with Yahoo Finance 52-week metadata fallback.
/// </summary>
public sealed partial class PublicFundamentalsProvider : IFundamentalsProvider
{
    private readonly HttpClient _http;
    private readonly PublicYahooFinanceClient _yahoo;
    private readonly IClock _clock;
    private readonly ILogger<PublicFundamentalsProvider> _logger;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresUtc, FundamentalSnapshot? Snapshot)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public string ProviderId => "PUBLIC_SCREENER_IN";
    public string ProviderName => "Public Screener.in + Yahoo Finance Fundamentals";
    public bool IsConfigured => true;

    [GeneratedRegex(@"<li[^>]*>\s*<span class=""name"">\s*(?<name>[^<]+?)\s*</span>\s*<span class=""nowrap value"">(?<val>.*?)</span>\s*</li>", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex RatioItemRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    public PublicFundamentalsProvider(
        HttpClient http,
        PublicYahooFinanceClient yahoo,
        IClock clock,
        ILogger<PublicFundamentalsProvider> logger)
    {
        _http = http;
        _yahoo = yahoo;
        _clock = clock;
        _logger = logger;
    }

    public async Task<FundamentalSnapshot?> GetFundamentalsAsync(string symbol, CancellationToken ct = default)
    {
        var sym = symbol.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(sym)) return null;

        var nowUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        if (_cache.TryGetValue(sym, out var cached) && cached.ExpiresUtc > nowUtc)
        {
            return cached.Snapshot;
        }

        FundamentalSnapshot? snapshot = await TryFetchScreenerAsync(sym, nowUtc, ct);
        if (snapshot is null)
        {
            var (_, high52, low52) = await _yahoo.GetDailyChartAsync(sym, ct);
            if (high52.HasValue || low52.HasValue)
            {
                snapshot = new FundamentalSnapshot(
                    sym, null, null, null, null, null, null, null, null, null, null, null, null,
                    high52, low52, "YAHOO_FINANCE", DataQualityStatus.Provisional, nowUtc);
            }
        }

        _cache[sym] = (nowUtc.AddMinutes(30), snapshot);
        return snapshot;
    }

    private async Task<FundamentalSnapshot?> TryFetchScreenerAsync(string sym, DateTimeOffset nowUtc, CancellationToken ct)
    {
        string[] urls =
        [
            $"https://www.screener.in/company/{Uri.EscapeDataString(sym)}/consolidated/",
            $"https://www.screener.in/company/{Uri.EscapeDataString(sym)}/"
        ];

        foreach (var url in urls)
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; AgentMark/1.0)");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));

                using var resp = await _http.SendAsync(req, cts.Token);
                if (!resp.IsSuccessStatusCode) continue;

                var html = await resp.Content.ReadAsStringAsync(cts.Token);
                var parsed = ParseScreenerHtml(sym, html, nowUtc);
                if (parsed is not null) return parsed;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Screener.in fetch failed for {Symbol} ({Url})", sym, url);
            }
        }
        return null;
    }

    public static FundamentalSnapshot? ParseScreenerHtml(string symbol, string html, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;

        var ratios = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in RatioItemRegex().Matches(html))
        {
            var name = m.Groups["name"].Value.Trim();
            var rawVal = HtmlTagRegex().Replace(m.Groups["val"].Value, " ").Replace(",", "").Trim();
            rawVal = Regex.Replace(rawVal, @"\s+", " ");
            if (!string.IsNullOrWhiteSpace(name))
            {
                ratios[name] = rawVal;
            }
        }

        if (ratios.Count == 0) return null;

        decimal? ParseFirstNumber(string key)
        {
            if (!ratios.TryGetValue(key, out var text)) return null;
            var match = Regex.Match(text, @"-?\d+(?:\.\d+)?");
            return match.Success && decimal.TryParse(match.Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var val)
                ? val
                : null;
        }

        decimal? high52 = null, low52 = null;
        if (ratios.TryGetValue("High / Low", out var hl))
        {
            var nums = Regex.Matches(hl, @"\d+(?:\.\d+)?");
            if (nums.Count >= 2 &&
                decimal.TryParse(nums[0].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var h) &&
                decimal.TryParse(nums[1].Value, NumberStyles.Any, CultureInfo.InvariantCulture, out var l))
            {
                high52 = h;
                low52 = l;
            }
        }

        var marketCap = ParseFirstNumber("Market Cap");
        var pe = ParseFirstNumber("Stock P/E");
        var roce = ParseFirstNumber("ROCE");
        var roe = ParseFirstNumber("ROE");
        var bookVal = ParseFirstNumber("Book Value");
        var currentPrice = ParseFirstNumber("Current Price");
        decimal? pb = currentPrice is > 0m && bookVal is > 0m ? Math.Round(currentPrice.Value / bookVal.Value, 2) : null;

        return new FundamentalSnapshot(
            symbol.Trim().ToUpperInvariant(),
            DebtToEquity: null,
            InterestCoverage: null,
            OperatingCashFlowCr: null,
            FreeCashFlowCr: null,
            RocePct: roce,
            RoePct: roe,
            RevenueGrowthPct: null,
            ProfitGrowthPct: null,
            OperatingMarginPct: null,
            PeRatio: pe,
            PbRatio: pb,
            MarketCapCr: marketCap,
            Week52High: high52,
            Week52Low: low52,
            Provider: "SCREENER_IN",
            Quality: DataQualityStatus.Provisional,
            AsOfUtc: nowUtc);
    }
}
