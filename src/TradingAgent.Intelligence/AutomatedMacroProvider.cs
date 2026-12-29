using System.Globalization;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Intelligence;

/// <summary>
/// Automated Macro & FX provider:
/// - Fetches official European Central Bank (ECB) daily reference FX XML (no API key required) to derive USD/INR.
/// - Optionally fetches Brent/WTI/US10Y from FRED when FRED_API_KEY is configured.
/// Missing series always remain null (never estimated or fabricated).
/// </summary>
public sealed class AutomatedMacroProvider : IMacroDataProvider
{
    private const string EcbDailyXmlUrl = "https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml";

    public string ProviderId => "AUTO_MACRO";
    public string ProviderName => "ECB Official FX + FRED Macro";
    public bool IsConfigured => _options.EnableEcbFxFeed || !string.IsNullOrWhiteSpace(_options.FredApiKey);

    private readonly HttpClient _http;
    private readonly UniversalEngineOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<AutomatedMacroProvider> _logger;

    public AutomatedMacroProvider(
        HttpClient http,
        IOptions<UniversalEngineOptions> options,
        IClock clock,
        ILogger<AutomatedMacroProvider> logger)
    {
        _http = http;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<MacroSnapshot?> GetLatestMacroAsync(CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        decimal? usdInr = null;
        decimal? brent = null;
        decimal? wti = null;
        decimal? us10y = null;
        var sources = new List<string>();

        if (_options.EnableEcbFxFeed)
        {
            try
            {
                var xml = await _http.GetStringAsync(EcbDailyXmlUrl, ct);
                var doc = XDocument.Parse(xml);
                decimal? eurUsd = null;
                decimal? eurInr = null;

                foreach (var cube in doc.Descendants().Where(e => e.Name.LocalName == "Cube"))
                {
                    var cur = cube.Attribute("currency")?.Value;
                    var rateStr = cube.Attribute("rate")?.Value;
                    if (cur is null || rateStr is null) continue;
                    if (!decimal.TryParse(rateStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var rate)) continue;
                    if (cur == "USD") eurUsd = rate;
                    if (cur == "INR") eurInr = rate;
                }

                if (eurUsd is > 0 && eurInr is > 0)
                {
                    usdInr = Math.Round(eurInr.Value / eurUsd.Value, 4);
                    sources.Add("ECB FX XML");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "ECB reference FX fetch failed");
            }
        }

        if (!string.IsNullOrWhiteSpace(_options.FredApiKey))
        {
            brent = await FetchFredLatestAsync("DCOILBRENTEU", ct);
            wti = await FetchFredLatestAsync("DCOILWTICO", ct);
            us10y = await FetchFredLatestAsync("DGS10", ct);
            if (brent.HasValue || wti.HasValue || us10y.HasValue) sources.Add("FRED API");
        }

        if (sources.Count == 0)
        {
            return null;
        }

        var populated = (usdInr.HasValue ? 1 : 0) + (brent.HasValue ? 1 : 0) + (wti.HasValue ? 1 : 0) + (us10y.HasValue ? 1 : 0);
        var quality = populated >= 4 ? DataQualityStatus.Valid : DataQualityStatus.Partial;

        return new MacroSnapshot(
            GiftNifty: null,
            GiftNiftyChangePct: null,
            UsSp500ChangePct: null,
            UsNasdaqChangePct: null,
            NikkeiChangePct: null,
            HangSengChangePct: null,
            UsdInr: usdInr,
            UsdInrChangePct: null,
            BrentCrude: brent,
            WtiCrude: wti,
            Us10YearYield: us10y,
            India10YearYield: null,
            Provider: string.Join(" + ", sources),
            Quality: quality,
            CapturedAtUtc: now);
    }

    private async Task<decimal?> FetchFredLatestAsync(string seriesId, CancellationToken ct)
    {
        try
        {
            var url = $"https://api.stlouisfed.org/fred/series/observations?series_id={seriesId}&api_key={_options.FredApiKey}&file_type=json&sort_order=desc&limit=5";
            var json = await _http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("observations", out var obs)) return null;
            foreach (var row in obs.EnumerateArray())
            {
                var valStr = row.TryGetProperty("value", out var v) ? v.GetString() : null;
                if (decimal.TryParse(valStr, NumberStyles.Any, CultureInfo.InvariantCulture, out var val))
                    return val;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "FRED series {SeriesId} fetch failed", seriesId);
        }
        return null;
    }
}
