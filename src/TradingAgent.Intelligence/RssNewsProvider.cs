using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Intelligence;

/// <summary>
/// Automated official RSS feed provider (e.g. RBI Press Releases, SEBI RSS, configured public feeds).
/// Stores only headlines, links, timestamps, and short permitted excerpts — never scrapes full articles.
/// </summary>
public sealed class RssNewsProvider : INewsProvider
{
    public string ProviderId => "OFFICIAL_RSS";
    public string ProviderName => "Official Public RSS Feeds (RBI / SEBI)";
    public bool IsConfigured => _options.RssFeeds.Length > 0;

    private readonly HttpClient _http;
    private readonly UniversalEngineOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<RssNewsProvider> _logger;

    public RssNewsProvider(
        HttpClient http,
        IOptions<UniversalEngineOptions> options,
        IClock clock,
        ILogger<RssNewsProvider> logger)
    {
        _http = http;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<IReadOnlyList<NewsIntelligenceItem>> FetchLatestAsync(DateTimeOffset? sinceUtc, CancellationToken ct = default)
    {
        var all = new List<NewsIntelligenceItem>();
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);

        foreach (var feedUrl in _options.RssFeeds.Where(u => !string.IsNullOrWhiteSpace(u)))
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, feedUrl.Trim());
                req.Headers.UserAgent.ParseAdd("AgentMarkMarketIntel/1.0 (+official-rss-reader)");
                using var res = await _http.SendAsync(req, ct);
                if (!res.IsSuccessStatusCode)
                {
                    _logger.LogWarning("RSS feed {Url} returned HTTP {Status}", feedUrl, (int)res.StatusCode);
                    continue;
                }

                var xml = await res.Content.ReadAsStringAsync(ct);
                var doc = XDocument.Parse(xml);
                var sourceLabel = DeriveSourceLabel(feedUrl);
                var credibility = sourceLabel.Contains("RBI", StringComparison.OrdinalIgnoreCase)
                                  || sourceLabel.Contains("SEBI", StringComparison.OrdinalIgnoreCase)
                    ? 98m
                    : 78m;
                var verification = credibility >= 90m
                    ? NewsVerificationStatus.Fact
                    : NewsVerificationStatus.Attributed;

                var items = doc.Descendants().Where(e => e.Name.LocalName is "item" or "entry").Take(25);
                foreach (var item in items)
                {
                    var title = item.Elements().FirstOrDefault(e => e.Name.LocalName == "title")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(title)) continue;

                    var linkEl = item.Elements().FirstOrDefault(e => e.Name.LocalName == "link");
                    var url = linkEl?.Attribute("href")?.Value ?? linkEl?.Value?.Trim();
                    var descRaw = item.Elements().FirstOrDefault(e => e.Name.LocalName is "description" or "summary")?.Value;
                    var excerpt = StripHtml(descRaw);
                    var pubStr = item.Elements().FirstOrDefault(e => e.Name.LocalName is "pubDate" or "published" or "updated")?.Value;
                    var pubUtc = DateTimeOffset.TryParse(pubStr, out var parsed) ? parsed.ToUniversalTime() : now;

                    if (sinceUtc.HasValue && pubUtc <= sinceUtc.Value) continue;

                    all.Add(NewsClassifier.Classify(
                        WebUtility.HtmlDecode(title),
                        sourceLabel,
                        url,
                        string.IsNullOrWhiteSpace(excerpt) ? null : WebUtility.HtmlDecode(excerpt),
                        pubUtc,
                        credibility,
                        verification,
                        now));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed polling official RSS feed {Url}", feedUrl);
            }
        }

        return all
            .GroupBy(x => x.ContentHash)
            .Select(g => g.First())
            .OrderByDescending(x => x.PublishedAtUtc)
            .ToList();
    }

    private static string DeriveSourceLabel(string url)
    {
        if (url.Contains("rbi.org.in", StringComparison.OrdinalIgnoreCase)) return "RBI Official";
        if (url.Contains("sebi.gov.in", StringComparison.OrdinalIgnoreCase)) return "SEBI Official";
        return Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "RSS Feed";
    }

    private static string StripHtml(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return Regex.Replace(raw, "<.*?>", " ").Replace("\r", " ").Replace("\n", " ").Trim();
    }
}
