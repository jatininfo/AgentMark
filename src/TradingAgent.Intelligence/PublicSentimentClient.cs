using System.Collections.Concurrent;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Intelligence;

/// <summary>
/// Free public sentiment client combining Google News RSS (per-symbol search) and GDELT Project tone API.
/// </summary>
public sealed class PublicSentimentClient
{
    private readonly HttpClient _http;
    private readonly IClock _clock;
    private readonly ILogger<PublicSentimentClient> _logger;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresUtc, IReadOnlyList<NewsIntelligenceItem> News, decimal? GdeltTone)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public PublicSentimentClient(HttpClient http, IClock clock, ILogger<PublicSentimentClient> logger)
    {
        _http = http;
        _clock = clock;
        _logger = logger;
    }

    public async Task<(IReadOnlyList<NewsIntelligenceItem> News, decimal? GdeltTone)> GetSymbolSentimentAsync(
        string symbol,
        CancellationToken ct = default)
    {
        var sym = symbol.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(sym)) return ([], null);

        var nowUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        if (_cache.TryGetValue(sym, out var cached) && cached.ExpiresUtc > nowUtc)
        {
            return (cached.News, cached.GdeltTone);
        }

        var newsTask = FetchGoogleNewsAsync(sym, nowUtc, ct);
        var gdeltTask = FetchGdeltToneAsync(sym, ct);
        await Task.WhenAll(newsTask, gdeltTask);

        var news = await newsTask;
        var gdelt = await gdeltTask;
        _cache[sym] = (nowUtc.AddMinutes(15), news, gdelt);
        return (news, gdelt);
    }

    private async Task<IReadOnlyList<NewsIntelligenceItem>> FetchGoogleNewsAsync(string symbol, DateTimeOffset nowUtc, CancellationToken ct)
    {
        try
        {
            var query = Uri.EscapeDataString($"{symbol} NSE OR stock OR market");
            var url = $"https://news.google.com/rss/search?q={query}&hl=en-IN&gl=IN&ceid=IN:en";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; AgentMark/1.0)");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return [];

            var xml = await resp.Content.ReadAsStringAsync(cts.Token);
            return ParseGoogleNewsRss(symbol, xml, nowUtc);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Google News RSS fetch failed for {Symbol}", symbol);
            return [];
        }
    }

    private async Task<decimal?> FetchGdeltToneAsync(string symbol, CancellationToken ct)
    {
        try
        {
            var query = Uri.EscapeDataString(symbol);
            var url = $"https://api.gdeltproject.org/api/v2/doc/doc?query={query}&mode=tonechart&format=json";
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; AgentMark/1.0)");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(5));

            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            return ParseGdeltToneJson(json);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "GDELT tone fetch failed for {Symbol}", symbol);
            return null;
        }
    }

    public static IReadOnlyList<NewsIntelligenceItem> ParseGoogleNewsRss(string symbol, string xml, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(xml)) return [];
        var doc = XDocument.Parse(xml);
        var items = doc.Descendants("item").Take(12);
        var result = new List<NewsIntelligenceItem>();

        foreach (var item in items)
        {
            var title = item.Element("title")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(title)) continue;
            var link = item.Element("link")?.Value?.Trim();
            var pubStr = item.Element("pubDate")?.Value?.Trim();
            var pubAt = DateTimeOffset.TryParse(pubStr, out var parsed) ? parsed : nowUtc;
            var source = item.Element("source")?.Value?.Trim() ?? "Google News RSS";

            var classified = NewsClassifier.Classify(title, source, link, null, pubAt, 72m, default, nowUtc);
            if (!classified.AffectedEntities.Contains(symbol, StringComparer.OrdinalIgnoreCase))
            {
                classified = classified with { AffectedEntities = [.. classified.AffectedEntities, symbol.ToUpperInvariant()] };
            }
            result.Add(classified);
        }

        return result;
    }

    public static decimal? ParseGdeltToneJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("tonechart", out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
        {
            return null;
        }

        decimal weightedTone = 0m;
        decimal totalCount = 0m;
        foreach (var entry in arr.EnumerateArray())
        {
            if (entry.TryGetProperty("bin", out var binEl) && binEl.ValueKind == JsonValueKind.Number &&
                entry.TryGetProperty("count", out var cntEl) && cntEl.ValueKind == JsonValueKind.Number)
            {
                var bin = binEl.GetDecimal();
                var count = cntEl.GetDecimal();
                weightedTone += bin * count;
                totalCount += count;
            }
        }

        if (totalCount <= 0m) return null;
        var avgTone = weightedTone / totalCount; // typically -10..+10
        return Math.Round(Math.Clamp(50m + avgTone * 5m, 0m, 100m), 1);
    }
}
