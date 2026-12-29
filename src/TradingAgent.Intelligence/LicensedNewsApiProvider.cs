using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Intelligence;

/// <summary>
/// Pluggable licensed NewsAPI.org-compatible provider. Gracefully returns empty when NEWS_API_KEY is unset.
/// </summary>
public sealed class LicensedNewsApiProvider : INewsProvider
{
    public string ProviderId => "NEWS_API";
    public string ProviderName => "Licensed News API";
    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.NewsApiKey);

    private readonly HttpClient _http;
    private readonly UniversalEngineOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<LicensedNewsApiProvider> _logger;

    public LicensedNewsApiProvider(
        HttpClient http,
        IOptions<UniversalEngineOptions> options,
        IClock clock,
        ILogger<LicensedNewsApiProvider> logger)
    {
        _http = http;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<IReadOnlyList<NewsIntelligenceItem>> FetchLatestAsync(DateTimeOffset? sinceUtc, CancellationToken ct = default)
    {
        if (!IsConfigured) return [];

        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        try
        {
            var list = new List<NewsIntelligenceItem>();
            foreach (var query in _options.NewsApiQueries.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var url = $"{_options.NewsApiBaseUrl.TrimEnd('/')}/everything?q={Uri.EscapeDataString(query)}&sortBy=publishedAt&pageSize=25&language=en";
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                req.Headers.Add("X-Api-Key", _options.NewsApiKey);
                req.Headers.UserAgent.ParseAdd("AgentMarkMarketIntel/1.0");
                using var res = await _http.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode)
                {
                    _logger.LogWarning("Licensed News API query {Query} returned HTTP {Status}", query, (int)res.StatusCode);
                    continue;
                }

                using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
                if (!doc.RootElement.TryGetProperty("articles", out var articles)) continue;
                foreach (var a in articles.EnumerateArray())
                {
                    var title = a.TryGetProperty("title", out var t) ? t.GetString() : null;
                    if (string.IsNullOrWhiteSpace(title) || title == "[Removed]") continue;

                    var source = a.TryGetProperty("source", out var s) && s.TryGetProperty("name", out var sn)
                        ? sn.GetString() ?? "NewsAPI"
                        : "NewsAPI";
                    var link = a.TryGetProperty("url", out var u) ? u.GetString() : null;
                    var desc = a.TryGetProperty("description", out var d) ? d.GetString() : null;
                    var pubStr = a.TryGetProperty("publishedAt", out var p) ? p.GetString() : null;
                    var pubUtc = DateTimeOffset.TryParse(pubStr, out var parsed) ? parsed.ToUniversalTime() : now;
                    if (sinceUtc.HasValue && pubUtc <= sinceUtc.Value) continue;

                    list.Add(NewsClassifier.Classify(title, source, link, desc, pubUtc, 75m, NewsVerificationStatus.Attributed, now));
                }
            }

            return list.GroupBy(x => x.ContentHash).Select(g => g.First()).OrderByDescending(x => x.PublishedAtUtc).ToList();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Licensed News API request failed");
            return [];
        }
    }
}
