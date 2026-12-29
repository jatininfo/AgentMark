using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.MarketData.Universal;

/// <summary>
/// Standards-compliant Streamable-HTTP MCP (JSON-RPC 2.0) client for NSE's official free endpoints:
/// - "bhavcopy": https://mcp.nseindia.in/bhavcopy/cm/mcp (EOD history, breadth, mood, 52W, corporate actions)
/// - "cmmkt":    https://mcp.nseindia.in/cmmkt/mcp (1-3 min delayed live quotes, indices, movers)
///
/// Handles both application/json and text/event-stream (SSE) responses, optional Mcp-Session-Id headers,
/// polite per-server rate limiting, dynamic tools/list discovery, and 3-month history chunking.
/// Missing or unparseable upstream fields remain null/empty — never fabricated.
/// </summary>
public sealed class NseMcpClient : INseMcpClient
{
    public const string BhavcopyKey = "bhavcopy";
    public const string MarketLiveKey = "cmmkt";

    private sealed class ServerGate
    {
        public SemaphoreSlim Lock { get; } = new(1, 1);
        public DateTimeOffset LastRequestUtc { get; set; } = DateTimeOffset.MinValue;
        public string? SessionId { get; set; }
        public bool Initialized { get; set; }
    }

    private readonly HttpClient _http;
    private readonly NseMcpOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<NseMcpClient> _logger;
    private readonly ConcurrentDictionary<string, ServerGate> _gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresAtUtc, NseMcpRawResult Result)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private long _rpcId;

    public bool IsEnabled => _options.Enabled
        && !string.IsNullOrWhiteSpace(_options.BhavcopyEndpoint)
        && !string.IsNullOrWhiteSpace(_options.MarketLiveEndpoint);

    public string BhavcopyEndpoint => _options.BhavcopyEndpoint;
    public string MarketLiveEndpoint => _options.MarketLiveEndpoint;

    public NseMcpClient(
        HttpClient http,
        IOptions<NseMcpOptions> options,
        IClock clock,
        ILogger<NseMcpClient> logger)
    {
        _http = http;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task<NseMcpHealthReport> CheckHealthAsync(CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        if (!IsEnabled)
        {
            var disabledBhav = new NseMcpServerStatus(BhavcopyKey, BhavcopyEndpoint, false, false, 0, null, "Disabled via NseMcp:Enabled=false", now);
            var disabledLive = new NseMcpServerStatus(MarketLiveKey, MarketLiveEndpoint, false, false, 0, null, "Disabled via NseMcp:Enabled=false", now);
            return new NseMcpHealthReport(false, false, disabledBhav, disabledLive, now);
        }

        var bhavTask = ProbeServerAsync(BhavcopyKey, ct);
        var liveTask = ProbeServerAsync(MarketLiveKey, ct);
        await Task.WhenAll(bhavTask, liveTask);

        var bhav = await bhavTask;
        var live = await liveTask;
        return new NseMcpHealthReport(true, bhav.Healthy || live.Healthy, bhav, live, now);
    }

    public async Task<IReadOnlyList<NseMcpToolInfo>> ListToolsAsync(string server = "all", CancellationToken ct = default)
    {
        if (!IsEnabled) return [];
        var servers = server.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? new[] { BhavcopyKey, MarketLiveKey }
            : [NormalizeServerKey(server)];

        var all = new List<NseMcpToolInfo>();
        foreach (var key in servers)
        {
            try
            {
                var doc = await SendRpcAsync(key, "tools/list", new Dictionary<string, object?>(), ct);
                if (doc is null) continue;
                using (doc)
                {
                    if (doc.RootElement.TryGetProperty("result", out var result)
                        && result.TryGetProperty("tools", out var tools)
                        && tools.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var t in tools.EnumerateArray())
                        {
                            var name = GetString(t, "name") ?? string.Empty;
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            var desc = GetString(t, "description") ?? string.Empty;
                            var schema = t.TryGetProperty("inputSchema", out var s) ? s.Clone() : JsonDocument.Parse("{}").RootElement;
                            all.Add(new NseMcpToolInfo(key, name, desc, schema));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "NSE MCP tools/list failed for server {Server}", key);
            }
        }

        return all;
    }

    public async Task<NseMcpRawResult> CallToolAsync(
        string server,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null,
        CancellationToken ct = default)
    {
        var key = NormalizeServerKey(server);
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        if (!IsEnabled)
        {
            return new NseMcpRawResult(key, toolName, false, null, null, "NSE MCP is disabled.", now);
        }

        var args = arguments ?? new Dictionary<string, object?>();
        var cacheKey = $"{key}:{toolName}:{JsonSerializer.Serialize(args)}";
        if (_options.CacheTtlSeconds > 0
            && _cache.TryGetValue(cacheKey, out var cached)
            && cached.ExpiresAtUtc > now)
        {
            return cached.Result;
        }

        try
        {
            var payload = new Dictionary<string, object?>
            {
                ["name"] = toolName,
                ["arguments"] = args
            };
            using var doc = await SendRpcAsync(key, "tools/call", payload, ct);
            if (doc is null)
            {
                return new NseMcpRawResult(key, toolName, false, null, null, "Empty response from NSE MCP server.", now);
            }

            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                var errMsg = GetString(err, "message") ?? err.GetRawText();
                return new NseMcpRawResult(key, toolName, false, null, null, errMsg, now);
            }

            if (!doc.RootElement.TryGetProperty("result", out var result))
            {
                return new NseMcpRawResult(key, toolName, false, doc.RootElement.GetRawText(), null, "Missing 'result' in MCP response.", now);
            }

            var isError = result.TryGetProperty("isError", out var ie) && ie.ValueKind == JsonValueKind.True;
            string? text = null;
            if (result.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in content.EnumerateArray())
                {
                    if (GetString(item, "type") == "text")
                    {
                        text = GetString(item, "text");
                        break;
                    }
                }
            }

            JsonElement? parsedData = null;
            if (!string.IsNullOrWhiteSpace(text))
            {
                try
                {
                    using var inner = JsonDocument.Parse(text);
                    parsedData = inner.RootElement.Clone();
                }
                catch
                {
                    // Plain-text tool output (e.g. a single number or message) — preserve RawText.
                }
            }

            var res = new NseMcpRawResult(key, toolName, !isError, text, parsedData, isError ? (text ?? "Tool returned error.") : null, now);
            if (!isError && _options.CacheTtlSeconds > 0)
            {
                var ttl = key == BhavcopyKey ? TimeSpan.FromSeconds(Math.Max(_options.CacheTtlSeconds, 300)) : TimeSpan.FromSeconds(_options.CacheTtlSeconds);
                _cache[cacheKey] = (now.Add(ttl), res);
            }
            return res;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "NSE MCP call failed: {Server}/{Tool}", key, toolName);
            return new NseMcpRawResult(key, toolName, false, null, null, ex.Message, now);
        }
    }

    public async Task<NormalizedQuote?> GetEquityQuoteAsync(string symbol, CancellationToken ct = default)
    {
        var sym = symbol.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(sym)) return null;

        var live = await CallToolAsync(MarketLiveKey, "cm_get_stock_quote", new Dictionary<string, object?> { ["symbol"] = sym }, ct);
        if (live.Succeeded && live.Data.HasValue)
        {
            var q = ParseQuoteObject(live.Data.Value, sym, live.RetrievedAtUtc, "NSE_MCP_LIVE", DataQualityStatus.Provisional);
            if (q is not null) return q;
        }

        // Fallback to EOD bulk quote from Bhavcopy server (e.g., after market hours)
        var bulk = await GetBulkQuotesAsync([sym], ct);
        return bulk.FirstOrDefault();
    }

    public async Task<IReadOnlyList<NormalizedQuote>> GetBulkQuotesAsync(IReadOnlyCollection<string> symbols, CancellationToken ct = default)
    {
        var clean = symbols.Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().Take(50).ToList();
        if (clean.Count == 0 || !IsEnabled) return [];

        var res = await CallToolAsync(BhavcopyKey, "get_bulk_quote", new Dictionary<string, object?> { ["symbols"] = clean }, ct);
        if (!res.Succeeded || !res.Data.HasValue) return [];

        var list = ExtractArray(res.Data.Value, "quotes", "data", "stocks", "results", "items");
        var outList = new List<NormalizedQuote>();
        foreach (var el in list)
        {
            var sym = GetString(el, "symbol", "SYMBOL") ?? string.Empty;
            var q = ParseQuoteObject(el, sym, res.RetrievedAtUtc, "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid);
            if (q is not null) outList.Add(q);
        }

        return outList;
    }

    public async Task<NormalizedQuote?> GetIndexQuoteAsync(string indexName, CancellationToken ct = default)
    {
        var idx = indexName.Trim();
        if (string.IsNullOrWhiteSpace(idx)) return null;

        var res = await CallToolAsync(MarketLiveKey, "cm_get_index_quote", new Dictionary<string, object?> { ["index"] = idx, ["symbol"] = idx }, ct);
        if (!res.Succeeded || !res.Data.HasValue) return null;
        return ParseQuoteObject(res.Data.Value, idx, res.RetrievedAtUtc, "NSE_MCP_LIVE", DataQualityStatus.Provisional);
    }

    public async Task<IReadOnlyList<NormalizedCandle>> GetStockHistoryAsync(
        string symbol,
        int lookbackDays,
        DateOnly? endDate = null,
        CancellationToken ct = default)
    {
        var sym = symbol.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(sym) || !IsEnabled) return [];

        var clampedDays = Math.Clamp(lookbackDays, 5, 1825);
        var targetStart = (endDate ?? IstTime.TodayIst(_clock.UtcNow)).AddDays(-clampedDays);
        var cursorEnd = endDate;
        var seenDates = new HashSet<DateOnly>();
        var candles = new List<NormalizedCandle>();

        // NSE Bhavcopy MCP caps get_stock_history to 3 months per call; chain backward via next_end_date or earliest date.
        var maxChunks = Math.Clamp((clampedDays / 80) + 2, 1, 20);
        for (var chunk = 0; chunk < maxChunks; chunk++)
        {
            var args = new Dictionary<string, object?>
            {
                ["symbol"] = sym,
                ["months"] = 3
            };
            if (cursorEnd.HasValue) args["end_date"] = cursorEnd.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var res = await CallToolAsync(BhavcopyKey, "get_stock_history", args, ct);
            if (!res.Succeeded || !res.Data.HasValue) break;

            var rows = ExtractArray(res.Data.Value, "history", "data", "records", "rows", "candles");
            if (rows.Count == 0) break;

            DateOnly? earliestInChunk = null;
            var addedInChunk = 0;

            foreach (var row in rows)
            {
                var dateStr = GetString(row, "date", "TIMESTAMP", "tradeDate", "trading_date");
                if (!TryParseDateOnly(dateStr, out var tradeDate)) continue;
                if (tradeDate < targetStart || !seenDates.Add(tradeDate)) continue;

                var open = GetDecimal(row, "open", "OPEN");
                var high = GetDecimal(row, "high", "HIGH");
                var low = GetDecimal(row, "low", "LOW");
                var close = GetDecimal(row, "close", "CLOSE", "ltp");
                if (!close.HasValue || close.Value <= 0m) continue;

                var o = open ?? close.Value;
                var h = high ?? close.Value;
                var l = low ?? close.Value;
                var vol = GetLong(row, "volume", "TOTTRDQTY", "totalTradedVolume") ?? 0L;

                // IST EOD date anchored to UTC midnight+03:45 (09:15 IST session open) .. +10:00 (15:30 IST close)
                var startUtc = new DateTimeOffset(tradeDate.ToDateTime(new TimeOnly(3, 45)), TimeSpan.Zero);
                var endUtc = new DateTimeOffset(tradeDate.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero);

                candles.Add(new NormalizedCandle(
                    sym, sym, "1d", startUtc, endUtc, o, h, l, close.Value, vol,
                    "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid));

                addedInChunk++;
                if (!earliestInChunk.HasValue || tradeDate < earliestInChunk.Value)
                {
                    earliestInChunk = tradeDate;
                }
            }

            if (addedInChunk == 0) break;

            // Check explicit pagination token from NSE MCP first
            var nextEndStr = res.Data.Value.ValueKind == JsonValueKind.Object
                ? GetString(res.Data.Value, "next_end_date", "nextEndDate")
                : null;
            if (TryParseDateOnly(nextEndStr, out var nextEnd) && nextEnd >= targetStart)
            {
                cursorEnd = nextEnd;
                continue;
            }

            if (earliestInChunk.HasValue && earliestInChunk.Value > targetStart)
            {
                cursorEnd = earliestInChunk.Value.AddDays(-1);
                continue;
            }

            break;
        }

        return candles.OrderBy(c => c.StartTimeUtc).ToList();
    }

    public async Task<IReadOnlyList<NormalizedCandle>> GetIndexHistoryAsync(
        string indexName,
        int lookbackDays,
        DateOnly? endDate = null,
        CancellationToken ct = default)
    {
        var normalizedIndex = MapNseIndexName(indexName);
        if (string.IsNullOrWhiteSpace(normalizedIndex) || !IsEnabled) return [];

        var clampedDays = Math.Clamp(lookbackDays, 5, 1825);
        var targetStart = (endDate ?? IstTime.TodayIst(_clock.UtcNow)).AddDays(-clampedDays);
        var cursorEnd = endDate;
        var seenDates = new HashSet<DateOnly>();
        var candles = new List<NormalizedCandle>();

        // NSE Bhavcopy MCP get_index_history supports up to 12 months per call.
        var maxChunks = Math.Clamp((clampedDays / 320) + 2, 1, 8);
        for (var chunk = 0; chunk < maxChunks; chunk++)
        {
            var months = Math.Clamp((int)Math.Ceiling((cursorEnd ?? IstTime.TodayIst(_clock.UtcNow)).DayNumber - targetStart.DayNumber > 0
                ? ((cursorEnd ?? IstTime.TodayIst(_clock.UtcNow)).DayNumber - targetStart.DayNumber) / 30.0
                : 3), 1, 12);

            var args = new Dictionary<string, object?>
            {
                ["index"] = normalizedIndex,
                ["months"] = months
            };
            if (cursorEnd.HasValue) args["end_date"] = cursorEnd.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var res = await CallToolAsync(BhavcopyKey, "get_index_history", args, ct);
            if (!res.Succeeded || !res.Data.HasValue) break;

            var rows = ExtractArray(res.Data.Value, "history", "data", "records", "rows", "candles");
            if (rows.Count == 0) break;

            DateOnly? earliestInChunk = null;
            var addedInChunk = 0;

            foreach (var row in rows)
            {
                var dateStr = GetString(row, "date", "TIMESTAMP", "tradeDate", "trading_date");
                if (!TryParseDateOnly(dateStr, out var tradeDate)) continue;
                if (tradeDate < targetStart || !seenDates.Add(tradeDate)) continue;

                var open = GetDecimal(row, "open", "OPEN");
                var high = GetDecimal(row, "high", "HIGH");
                var low = GetDecimal(row, "low", "LOW");
                var close = GetDecimal(row, "close", "CLOSE", "ltp", "last");
                if (!close.HasValue || close.Value <= 0m) continue;

                var o = open ?? close.Value;
                var h = high ?? close.Value;
                var l = low ?? close.Value;
                var vol = GetLong(row, "volume", "TOTTRDQTY", "totalTradedVolume") ?? 0L;

                var startUtc = new DateTimeOffset(tradeDate.ToDateTime(new TimeOnly(3, 45)), TimeSpan.Zero);
                var endUtc = new DateTimeOffset(tradeDate.ToDateTime(new TimeOnly(10, 0)), TimeSpan.Zero);

                candles.Add(new NormalizedCandle(
                    indexName.Trim().ToUpperInvariant(), normalizedIndex, "1d", startUtc, endUtc, o, h, l, close.Value, vol,
                    "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid));

                addedInChunk++;
                if (!earliestInChunk.HasValue || tradeDate < earliestInChunk.Value)
                {
                    earliestInChunk = tradeDate;
                }
            }

            if (addedInChunk == 0) break;

            var nextEndStr = res.Data.Value.ValueKind == JsonValueKind.Object
                ? GetString(res.Data.Value, "next_end_date", "nextEndDate")
                : null;
            if (TryParseDateOnly(nextEndStr, out var nextEnd) && nextEnd >= targetStart)
            {
                cursorEnd = nextEnd;
                continue;
            }

            if (earliestInChunk.HasValue && earliestInChunk.Value > targetStart)
            {
                cursorEnd = earliestInChunk.Value.AddDays(-1);
                continue;
            }

            break;
        }

        return candles.OrderBy(c => c.StartTimeUtc).ToList();
    }

    public static string MapNseIndexName(string symbol)
    {
        var key = symbol.Trim().ToUpperInvariant();
        return key switch
        {
            "NIFTY" or "NIFTY50" or "NIFTY 50" => "NIFTY 50",
            "BANKNIFTY" or "NIFTYBANK" or "BANK NIFTY" or "NIFTY BANK" => "NIFTY BANK",
            "FINNIFTY" or "NIFTY FIN SERVICE" => "NIFTY FIN SERVICE",
            "MIDCPNIFTY" or "NIFTY MIDCAP SELECT" => "NIFTY MIDCAP SELECT",
            "INDIAVIX" or "INDIA VIX" or "VIX" => "INDIA VIX",
            _ => symbol.Trim().ToUpperInvariant()
        };
    }

    public async Task<MarketBreadthSnapshot?> GetMarketBreadthAsync(DateOnly? date = null, CancellationToken ct = default)
    {
        var args = new Dictionary<string, object?>();
        if (date.HasValue) args["date"] = date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var res = await CallToolAsync(BhavcopyKey, "get_market_breadth", args, ct);
        if (!res.Succeeded || !res.Data.HasValue) return null;

        var root = res.Data.Value;
        var obj = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("breadth", out var inner) && inner.ValueKind == JsonValueKind.Object
            ? inner
            : root;

        var adv = (int)(GetLong(obj, "advances", "advancers", "ADVANCES", "adv") ?? 0);
        var dec = (int)(GetLong(obj, "declines", "decliners", "DECLINES", "dec") ?? 0);
        var unch = (int)(GetLong(obj, "unchanged", "UNCHANGED", "unch") ?? 0);
        var total = (int)(GetLong(obj, "total", "totalStocks", "total_stocks") ?? (adv + dec + unch));
        if (total <= 0) return null;

        var ratio = GetDecimal(obj, "adRatio", "advanceDeclineRatio", "ad_ratio", "ratio")
            ?? (dec > 0 ? Math.Round((decimal)adv / dec, 2) : adv);

        var dStr = GetString(obj, "date", "tradeDate") ?? GetString(root, "date");
        var sessionDate = TryParseDateOnly(dStr, out var parsedDate) ? parsedDate : (date ?? IstTime.TodayIst(_clock.UtcNow));

        return new MarketBreadthSnapshot(
            sessionDate,
            "NSE_CM_BHAVCOPY",
            adv,
            dec,
            unch,
            Math.Round(ratio, 2),
            (int)(GetLong(obj, "new52WeekHighs", "week52Highs", "high52w") ?? 0),
            (int)(GetLong(obj, "new52WeekLows", "week52Lows", "low52w") ?? 0),
            (int)(GetLong(obj, "aboveSma20", "above20Dma") ?? 0),
            (int)(GetLong(obj, "aboveSma50", "above50Dma") ?? 0),
            (int)(GetLong(obj, "aboveSma200", "above200Dma") ?? 0),
            total,
            "NSE_MCP_BHAVCOPY",
            DataQualityStatus.Valid,
            res.RetrievedAtUtc);
    }

    public async Task<NseMcpMarketMoodResult?> GetMarketMoodAsync(DateOnly? date = null, CancellationToken ct = default)
    {
        var args = new Dictionary<string, object?>();
        if (date.HasValue) args["date"] = date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var res = await CallToolAsync(BhavcopyKey, "get_market_mood", args, ct);
        if (!res.Succeeded || !res.Data.HasValue) return null;

        var d = res.Data.Value;
        decimal? vix = GetDecimal(d, "vix", "indiaVix", "india_vix");
        decimal? vixChg = GetDecimal(d, "vixChangePct", "vix_change_pct");
        int? adv = GetLong(d, "advances", "advancers") is { } a ? (int)a : null;
        int? dec = GetLong(d, "declines", "decliners") is { } dc ? (int)dc : null;
        int? unch = GetLong(d, "unchanged") is { } u ? (int)u : null;
        if (d.TryGetProperty("breadth", out var b) && b.ValueKind == JsonValueKind.Object)
        {
            adv ??= GetLong(b, "advances", "advancers") is { } ba ? (int)ba : null;
            dec ??= GetLong(b, "declines", "decliners") is { } bd ? (int)bd : null;
            unch ??= GetLong(b, "unchanged") is { } bu ? (int)bu : null;
        }
        var ratio = GetDecimal(d, "adRatio", "advanceDeclineRatio", "ad_ratio")
            ?? (adv.HasValue && dec.HasValue && dec.Value > 0 ? Math.Round((decimal)adv.Value / dec.Value, 2) : null);

        return new NseMcpMarketMoodResult(
            GetString(d, "date", "tradeDate"),
            vix,
            vixChg,
            adv,
            dec,
            unch,
            ratio,
            d.GetRawText(),
            res.RetrievedAtUtc);
    }

    public async Task<NseMcpMoversResult> GetTopMoversAsync(string source = "live", int limit = 10, DateOnly? date = null, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var lim = Math.Clamp(limit, 1, 50);

        if (source.Equals("bhavcopy", StringComparison.OrdinalIgnoreCase))
        {
            var gArgs = new Dictionary<string, object?> { ["type"] = "gainers", ["limit"] = lim };
            var lArgs = new Dictionary<string, object?> { ["type"] = "losers", ["limit"] = lim };
            if (date.HasValue)
            {
                var ds = date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                gArgs["date"] = ds;
                lArgs["date"] = ds;
            }

            var gRes = await CallToolAsync(BhavcopyKey, "get_top_movers", gArgs, ct);
            var lRes = await CallToolAsync(BhavcopyKey, "get_top_movers", lArgs, ct);
            var gainers = gRes.Succeeded && gRes.Data.HasValue ? ParseMoverArray(gRes.Data.Value, "gainers", "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid, now) : [];
            var losers = lRes.Succeeded && lRes.Data.HasValue ? ParseMoverArray(lRes.Data.Value, "losers", "NSE_MCP_BHAVCOPY", DataQualityStatus.Valid, now) : [];
            var err = (!gRes.Succeeded ? gRes.Error : null) ?? (!lRes.Succeeded ? lRes.Error : null);
            return new NseMcpMoversResult("bhavcopy", gainers.Take(lim).ToList(), losers.Take(lim).ToList(), err, now);
        }

        var res = await CallToolAsync(MarketLiveKey, "nse_get_market_movers", new Dictionary<string, object?> { ["limit"] = lim }, ct);
        if (!res.Succeeded || !res.Data.HasValue)
        {
            return new NseMcpMoversResult("live", [], [], res.Error ?? "Failed fetching live movers.", now);
        }

        var g = ParseMoverArray(res.Data.Value, "gainers", "NSE_MCP_LIVE", DataQualityStatus.Provisional, now);
        var l = ParseMoverArray(res.Data.Value, "losers", "NSE_MCP_LIVE", DataQualityStatus.Provisional, now);
        return new NseMcpMoversResult("live", g.Take(lim).ToList(), l.Take(lim).ToList(), null, now);
    }

    public Task<NseMcpRawResult> Get52WeekHighLowAsync(string symbol, CancellationToken ct = default) =>
        CallToolAsync(BhavcopyKey, "get_52_week_high_low", new Dictionary<string, object?> { ["symbol"] = symbol.Trim().ToUpperInvariant() }, ct);

    public Task<NseMcpRawResult> GetCorporateActionsAsync(string symbol, CancellationToken ct = default) =>
        CallToolAsync(BhavcopyKey, "get_corporate_actions", new Dictionary<string, object?> { ["symbol"] = symbol.Trim().ToUpperInvariant() }, ct);

    public Task<NseMcpRawResult> GetIndexSnapshotAsync(DateOnly? date = null, CancellationToken ct = default)
    {
        var args = new Dictionary<string, object?>();
        if (date.HasValue) args["date"] = date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        return CallToolAsync(BhavcopyKey, "get_index_snapshot", args, ct);
    }

    private async Task<NseMcpServerStatus> ProbeServerAsync(string key, CancellationToken ct)
    {
        var endpoint = GetEndpoint(key);
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var sw = Stopwatch.StartNew();
        try
        {
            var tools = await ListToolsAsync(key, ct);
            sw.Stop();
            return new NseMcpServerStatus(key, endpoint, true, tools.Count > 0, tools.Count, sw.ElapsedMilliseconds,
                tools.Count > 0 ? null : "Connected but returned 0 tools.", now);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new NseMcpServerStatus(key, endpoint, true, false, 0, sw.ElapsedMilliseconds, ex.Message, now);
        }
    }

    private async Task<JsonDocument?> SendRpcAsync(string serverKey, string method, object parameters, CancellationToken ct)
    {
        var gate = _gates.GetOrAdd(serverKey, _ => new ServerGate());
        await gate.Lock.WaitAsync(ct);
        try
        {
            // Polite minimum spacing per server endpoint
            var minGap = TimeSpan.FromMilliseconds(Math.Max(0, _options.MinRequestIntervalMs));
            var elapsed = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero) - gate.LastRequestUtc;
            if (elapsed < minGap)
            {
                await Task.Delay(minGap - elapsed, ct);
            }

            if (!gate.Initialized && method != "initialize")
            {
                await TryInitializeAsync(serverKey, gate, ct);
            }

            return await SendRpcInternalAsync(serverKey, gate, method, parameters, ct);
        }
        finally
        {
            gate.Lock.Release();
        }
    }

    private async Task TryInitializeAsync(string serverKey, ServerGate gate, CancellationToken ct)
    {
        try
        {
            var initParams = new
            {
                protocolVersion = "2025-03-26",
                capabilities = new { },
                clientInfo = new { name = "AgentMark", version = "1.0.0" }
            };
            using var doc = await SendRpcInternalAsync(serverKey, gate, "initialize", initParams, ct);
            gate.Initialized = true;
        }
        catch (Exception ex)
        {
            // Stateless Streamable-HTTP MCP servers may not require initialize — proceed gracefully.
            _logger.LogDebug(ex, "NSE MCP initialize handshake skipped/failed for {Server}", serverKey);
            gate.Initialized = true;
        }
    }

    private async Task<JsonDocument?> SendRpcInternalAsync(string serverKey, ServerGate gate, string method, object parameters, CancellationToken ct)
    {
        var endpoint = GetEndpoint(serverKey);
        var id = Interlocked.Increment(ref _rpcId);
        var body = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id,
            method,
            @params = parameters
        });

        using var req = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        req.Headers.Accept.Clear();
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (!string.IsNullOrWhiteSpace(gate.SessionId))
        {
            req.Headers.TryAddWithoutValidation("Mcp-Session-Id", gate.SessionId);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 3, 60)));

        gate.LastRequestUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        using var res = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, timeoutCts.Token);
        if (res.Headers.TryGetValues("Mcp-Session-Id", out var sidVals))
        {
            var sid = sidVals.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(sid)) gate.SessionId = sid;
        }

        var raw = await res.Content.ReadAsStringAsync(timeoutCts.Token);
        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"NSE MCP HTTP {(int)res.StatusCode}: {Truncate(raw)}");
        }

        var jsonText = ExtractJsonFromPossibleSse(raw);
        return string.IsNullOrWhiteSpace(jsonText) ? null : JsonDocument.Parse(jsonText);
    }

    public static string ExtractJsonFromPossibleSse(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('{') || trimmed.StartsWith('['))
        {
            return trimmed;
        }

        // SSE stream: pick the last non-empty data: JSON payload
        string? lastData = null;
        foreach (var line in trimmed.Split('\n'))
        {
            var l = line.Trim();
            if (l.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var payload = l[5..].Trim();
                if (payload.StartsWith('{') || payload.StartsWith('['))
                {
                    lastData = payload;
                }
            }
        }
        return lastData ?? trimmed;
    }

    private string GetEndpoint(string serverKey) =>
        serverKey.Equals(MarketLiveKey, StringComparison.OrdinalIgnoreCase)
            ? _options.MarketLiveEndpoint
            : _options.BhavcopyEndpoint;

    private static string NormalizeServerKey(string server) =>
        server.Contains("live", StringComparison.OrdinalIgnoreCase) || server.Contains("cmmkt", StringComparison.OrdinalIgnoreCase)
            ? MarketLiveKey
            : BhavcopyKey;

    private static NormalizedQuote? ParseQuoteObject(JsonElement root, string fallbackSymbol, DateTimeOffset retrievedAt, string provider, DataQualityStatus quality)
    {
        var obj = root;
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("stock", out var s) && s.ValueKind == JsonValueKind.Object) obj = s;
            else if (root.TryGetProperty("quote", out var q) && q.ValueKind == JsonValueKind.Object) obj = q;
            else if (root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object) obj = d;
        }
        if (obj.ValueKind != JsonValueKind.Object) return null;

        var symbol = GetString(obj, "symbol", "SYMBOL", "index", "indexName") ?? fallbackSymbol;
        var ltp = GetDecimal(obj, "lastTradedPrice", "ltp", "close", "lastPrice", "last", "CLOSE", "LTP");
        if (!ltp.HasValue || ltp.Value <= 0m) return null;

        var open = GetDecimal(obj, "openPrice", "open", "OPEN") ?? ltp.Value;
        var high = GetDecimal(obj, "highPrice", "high", "dayHigh", "HIGH") ?? ltp.Value;
        var low = GetDecimal(obj, "lowPrice", "low", "dayLow", "LOW") ?? ltp.Value;
        var prevClose = GetDecimal(obj, "preClosePrice", "prevClose", "previousClose", "PREVCLOSE") ?? ltp.Value;
        var vol = GetLong(obj, "volume", "totalTradedVolume", "TOTTRDQTY");
        var turnover = GetDecimal(obj, "totalTradedValue", "turnover", "TOTTRDVAL");

        var tsStr = GetString(obj, "latestTimestamp", "updatedAt", "timestamp", "date") ?? GetString(root, "updatedAt", "timestamp");
        var exchTs = DateTimeOffset.TryParse(tsStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedTs)
            ? parsedTs
            : retrievedAt;

        return new NormalizedQuote(
            symbol, symbol, "NSE",
            ltp.Value, open, high, low, prevClose,
            vol, turnover, null, null, null, null,
            exchTs, retrievedAt, provider, quality);
    }

    private static IReadOnlyList<NormalizedQuote> ParseMoverArray(JsonElement root, string bucketKey, string provider, DataQualityStatus quality, DateTimeOffset now)
    {
        var list = root.ValueKind == JsonValueKind.Array
            ? root.EnumerateArray().Select(x => x).ToList()
            : ExtractArray(root, bucketKey, $"top_{bucketKey}", "data", "stocks", "items", "movers");

        var result = new List<NormalizedQuote>();
        foreach (var el in list)
        {
            var q = ParseQuoteObject(el, string.Empty, now, provider, quality);
            if (q is not null && !string.IsNullOrWhiteSpace(q.Symbol))
            {
                result.Add(q);
            }
        }
        return result;
    }

    private static List<JsonElement> ExtractArray(JsonElement root, params string[] keys)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            return root.EnumerateArray().ToList();
        }
        if (root.ValueKind != JsonValueKind.Object) return [];

        foreach (var key in keys)
        {
            if (root.TryGetProperty(key, out var prop) && prop.ValueKind == JsonValueKind.Array)
            {
                return prop.EnumerateArray().ToList();
            }
        }
        return [];
    }

    private static string? GetString(JsonElement el, params string[] names)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (el.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.String) return p.GetString();
                if (p.ValueKind == JsonValueKind.Number) return p.GetRawText();
            }
        }
        return null;
    }

    private static decimal? GetDecimal(JsonElement el, params string[] names)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (el.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d)) return d;
                if (p.ValueKind == JsonValueKind.String && decimal.TryParse(p.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var ds)) return ds;
            }
        }
        return null;
    }

    private static long? GetLong(JsonElement el, params string[] names)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
        {
            if (el.TryGetProperty(n, out var p))
            {
                if (p.ValueKind == JsonValueKind.Number && p.TryGetInt64(out var l)) return l;
                if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var d)) return (long)d;
                if (p.ValueKind == JsonValueKind.String && long.TryParse(p.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var ls)) return ls;
            }
        }
        return null;
    }

    private static bool TryParseDateOnly(string? raw, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (DateOnly.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out date)) return true;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt))
        {
            date = DateOnly.FromDateTime(dt);
            return true;
        }
        return false;
    }

    private static string Truncate(string s, int max = 200) =>
        string.IsNullOrWhiteSpace(s) ? "empty" : (s.Length > max ? s[..max] + "..." : s);
}
