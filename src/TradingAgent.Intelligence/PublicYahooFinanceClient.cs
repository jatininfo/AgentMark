using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Intelligence;

public sealed class PublicYahooFinanceClient
{
    private readonly HttpClient _http;
    private readonly IClock _clock;
    private readonly ILogger<PublicYahooFinanceClient> _logger;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresUtc, IReadOnlyList<NormalizedCandle> Candles, decimal? High52, decimal? Low52)> _cache = new(StringComparer.OrdinalIgnoreCase);

    public PublicYahooFinanceClient(HttpClient http, IClock clock, ILogger<PublicYahooFinanceClient> logger)
    {
        _http = http;
        _clock = clock;
        _logger = logger;
    }

    public static string MapToYahooSymbol(string symbol)
    {
        var s = symbol.Trim().ToUpperInvariant();
        return s switch
        {
            "NIFTY" or "NIFTY50" or "NIFTY 50" => "^NSEI",
            "BANKNIFTY" or "BANK NIFTY" => "^NSEBANK",
            "FINNIFTY" => "^CNXFIN",
            "SENSEX" => "^BSESN",
            "INDIAVIX" or "INDIA VIX" => "^INDIAVIX",
            "GOLD" or "GC=F" => "GC=F",
            "SILVER" or "SI=F" => "SI=F",
            "CRUDEOIL" or "WTI" or "CL=F" => "CL=F",
            "BRENT" or "BZ=F" => "BZ=F",
            "NATURALGAS" or "NG=F" => "NG=F",
            "COPPER" or "HG=F" => "HG=F",
            _ when s.Contains('.') || s.Contains('^') || s.Contains('=') => s,
            _ => $"{s}.NS"
        };
    }

    public async Task<(IReadOnlyList<NormalizedCandle> Candles, decimal? High52, decimal? Low52)> GetDailyChartAsync(
        string symbol,
        CancellationToken ct = default)
    {
        var nowUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        if (_cache.TryGetValue(symbol, out var cached) && cached.ExpiresUtc > nowUtc)
        {
            return (cached.Candles, cached.High52, cached.Low52);
        }

        var yahooSym = MapToYahooSymbol(symbol);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get,
                $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(yahooSym)}?range=6mo&interval=1d");
            req.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (compatible; AgentMark/1.0)");
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(6));

            using var resp = await _http.SendAsync(req, cts.Token);
            if (!resp.IsSuccessStatusCode)
            {
                return ([], null, null);
            }

            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            var parsed = ParseChartJson(symbol, json);
            _cache[symbol] = (nowUtc.AddMinutes(10), parsed.Candles, parsed.High52, parsed.Low52);
            return parsed;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Yahoo Finance public chart fetch failed for {Symbol} ({YahooSymbol})", symbol, yahooSym);
            return ([], null, null);
        }
    }

    public static (IReadOnlyList<NormalizedCandle> Candles, decimal? High52, decimal? Low52) ParseChartJson(string symbol, string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("chart", out var chart) ||
            !chart.TryGetProperty("result", out var results) ||
            results.ValueKind != JsonValueKind.Array ||
            results.GetArrayLength() == 0)
        {
            return ([], null, null);
        }

        var r0 = results[0];
        decimal? high52 = null;
        decimal? low52 = null;
        if (r0.TryGetProperty("meta", out var meta))
        {
            if (meta.TryGetProperty("fiftyTwoWeekHigh", out var h52) && h52.ValueKind == JsonValueKind.Number)
                high52 = h52.GetDecimal();
            if (meta.TryGetProperty("fiftyTwoWeekLow", out var l52) && l52.ValueKind == JsonValueKind.Number)
                low52 = l52.GetDecimal();
        }

        if (!r0.TryGetProperty("timestamp", out var tsArr) ||
            !r0.TryGetProperty("indicators", out var ind) ||
            !ind.TryGetProperty("quote", out var qArr) ||
            qArr.ValueKind != JsonValueKind.Array ||
            qArr.GetArrayLength() == 0)
        {
            return ([], high52, low52);
        }

        var q0 = qArr[0];
        var opens = q0.GetProperty("open");
        var highs = q0.GetProperty("high");
        var lows = q0.GetProperty("low");
        var closes = q0.GetProperty("close");
        var volumes = q0.GetProperty("volume");

        var list = new List<NormalizedCandle>(tsArr.GetArrayLength());
        for (int i = 0; i < tsArr.GetArrayLength(); i++)
        {
            if (opens[i].ValueKind != JsonValueKind.Number ||
                highs[i].ValueKind != JsonValueKind.Number ||
                lows[i].ValueKind != JsonValueKind.Number ||
                closes[i].ValueKind != JsonValueKind.Number)
            {
                continue;
            }

            var t = DateTimeOffset.FromUnixTimeSeconds(tsArr[i].GetInt64());
            var vol = volumes[i].ValueKind == JsonValueKind.Number ? volumes[i].GetInt64() : 0L;
            var sym = symbol.Trim().ToUpperInvariant();
            list.Add(new NormalizedCandle(
                sym,
                sym,
                "1d",
                t,
                t.AddDays(1),
                opens[i].GetDecimal(),
                highs[i].GetDecimal(),
                lows[i].GetDecimal(),
                closes[i].GetDecimal(),
                vol,
                "YAHOO_FINANCE",
                DataQualityStatus.Provisional));
        }

        return (list, high52, low52);
    }
}
