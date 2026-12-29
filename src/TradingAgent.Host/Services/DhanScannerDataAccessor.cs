using Microsoft.Extensions.Options;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
using TradingAgent.Scanners;

namespace TradingAgent.Host.Services;

/// <summary>
/// Normalized data access facade bridging existing DhanHQ v2 services, Redis LTP cache,
/// news/macro repositories, and pluggable providers into the 12 Universal Market Intelligence scanners.
/// </summary>
public sealed class DhanScannerDataAccessor : IScannerDataAccessor
{
    private readonly IDhanRestClient _dhanRest;
    private readonly IDhanScripMasterService _scripMaster;
    private readonly ICandleFeed _candleFeed;
    private readonly IOptionChainSnapshotStore _oiStore;
    private readonly IVixProvider _vix;
    private readonly IRedisStateService _redis;
    private readonly IFundamentalsProvider _fundamentals;
    private readonly IFiiDiiProvider _fiiDii;
    private readonly IUniversalRepository _repo;
    private readonly TradingOptions _tradingOpt;
    private readonly DhanOptions _dhanOpt;
    private readonly UniversalEngineOptions _umeOpt;
    private readonly INseMcpClient? _nseMcp;
    private readonly NseMcpOptions _nseMcpOpt;
    private readonly IClock _clock;

    public string PrimaryUnderlying => _tradingOpt.PrimaryUnderlying;
    public IReadOnlyList<string> EquityUniverse => _umeOpt.DefaultEquityUniverse;

    public DhanScannerDataAccessor(
        IDhanRestClient dhanRest,
        IDhanScripMasterService scripMaster,
        ICandleFeed candleFeed,
        IOptionChainSnapshotStore oiStore,
        IVixProvider vix,
        IRedisStateService redis,
        IFundamentalsProvider fundamentals,
        IFiiDiiProvider fiiDii,
        IUniversalRepository repo,
        IOptions<TradingOptions> tradingOpt,
        IOptions<DhanOptions> dhanOpt,
        IOptions<UniversalEngineOptions> umeOpt,
        IClock clock,
        INseMcpClient? nseMcp = null,
        IOptions<NseMcpOptions>? nseMcpOpt = null)
    {
        _dhanRest = dhanRest;
        _scripMaster = scripMaster;
        _candleFeed = candleFeed;
        _oiStore = oiStore;
        _vix = vix;
        _redis = redis;
        _fundamentals = fundamentals;
        _fiiDii = fiiDii;
        _repo = repo;
        _tradingOpt = tradingOpt.Value;
        _dhanOpt = dhanOpt.Value;
        _umeOpt = umeOpt.Value;
        _clock = clock;
        _nseMcp = nseMcp;
        _nseMcpOpt = nseMcpOpt?.Value ?? new NseMcpOptions();
    }

    public async Task<IReadOnlyList<NormalizedQuote>> GetEquityQuotesAsync(CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var quotes = new List<NormalizedQuote>();
        var missing = new List<string>();

        foreach (var symbol in _umeOpt.DefaultEquityUniverse)
        {
            var scrip = FindEquityScrip(symbol);
            if (scrip is null)
            {
                missing.Add(symbol);
                continue;
            }
            var ltp = await _redis.GetLtpAsync(scrip.SecurityId, ct);
            if (!ltp.HasValue || ltp.Value <= 0m)
            {
                missing.Add(symbol);
                continue;
            }

            quotes.Add(new NormalizedQuote(
                scrip.SecurityId, symbol, "NSE",
                ltp.Value, ltp.Value, ltp.Value, ltp.Value, ltp.Value,
                null, null, null, null, null, null,
                now, now, "DhanHQ", DataQualityStatus.Valid));
        }

        // Seamless fallback to official NSE MCP bulk EOD quote snapshot for symbols missing in DhanHQ/Redis cache.
        if (missing.Count > 0 && _nseMcp is { IsEnabled: true } && _nseMcpOpt.UseAsFallbackForDhan)
        {
            try
            {
                var mcpQuotes = await _nseMcp.GetBulkQuotesAsync(missing, ct);
                var existingSymbols = quotes.Select(q => q.Symbol).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var mq in mcpQuotes)
                {
                    if (existingSymbols.Add(mq.Symbol))
                    {
                        quotes.Add(mq);
                    }
                }
            }
            catch
            {
                // Keep DhanHQ quotes only if NSE MCP is temporarily unreachable.
            }
        }

        return quotes;
    }

    public async Task<IReadOnlyList<NormalizedCandle>> GetHistoricalCandlesAsync(string symbol, string interval, int lookbackDays, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var todayIst = IstTime.TodayIst(now.UtcDateTime);

        // Primary underlying intraday candles come straight from in-memory ICandleFeed first (zero API overhead).
        if (symbol.Equals(_tradingOpt.PrimaryUnderlying, StringComparison.OrdinalIgnoreCase) && interval is "5m" or "1m")
        {
            var fut = _scripMaster.GetCurrentMonthFuture(symbol, todayIst);
            if (fut is not null)
            {
                var tf = interval == "1m" ? CandleTimeframe.OneMinute : CandleTimeframe.FiveMinutes;
                var mem = _candleFeed.GetHistory(fut.SecurityId, tf);
                if (mem.Count > 0)
                {
                    var span = interval == "1m" ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(5);
                    return mem.Select(c => new NormalizedCandle(
                        fut.SecurityId, fut.TradingSymbol, interval,
                        new DateTimeOffset(DateTime.SpecifyKind(c.OpenTimeUtc, DateTimeKind.Utc)),
                        new DateTimeOffset(DateTime.SpecifyKind(c.OpenTimeUtc, DateTimeKind.Utc)).Add(span),
                        c.Open, c.High, c.Low, c.Close, c.Volume, "DhanHQ", DataQualityStatus.Valid)).ToList();
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(_dhanOpt.AccessToken) && !string.IsNullOrWhiteSpace(_dhanOpt.ClientId))
        {
            try
            {
                if (symbol.Equals(_tradingOpt.PrimaryUnderlying, StringComparison.OrdinalIgnoreCase) && interval == "1d")
                {
                    var daily = await _dhanRest.GetDailyHistoricalAsync(
                        _tradingOpt.PrimarySpotSecurityId, _tradingOpt.PrimarySpotSegment, "INDEX",
                        todayIst.AddDays(-Math.Clamp(lookbackDays, 30, 730)), todayIst, 0, ct);
                    if (daily.Count > 0) return MapCandles(_tradingOpt.PrimarySpotSecurityId, symbol, "1d", daily, TimeSpan.FromDays(1));
                }

                var eq = FindEquityScrip(symbol);
                if (eq is not null)
                {
                    if (interval == "1d")
                    {
                        var daily = await _dhanRest.GetDailyHistoricalAsync(
                            eq.SecurityId, "NSE_EQ", "EQUITY",
                            todayIst.AddDays(-Math.Clamp(lookbackDays, 30, 730)), todayIst, 0, ct);
                        if (daily.Count > 0) return MapCandles(eq.SecurityId, symbol, "1d", daily, TimeSpan.FromDays(1));
                    }
                    else
                    {
                        var mins = interval == "1m" ? 1 : 5;
                        var intra = await _dhanRest.GetIntradayHistoricalAsync(
                            eq.SecurityId, "NSE_EQ", "EQUITY", mins,
                            now.UtcDateTime.AddDays(-Math.Clamp(lookbackDays, 1, 10)), now.UtcDateTime, ct);
                        if (intra.Count > 0) return MapCandles(eq.SecurityId, symbol, interval, intra, TimeSpan.FromMinutes(mins));
                    }
                }
            }
            catch
            {
                // Fall through to NSE MCP Bhavcopy for daily candles if configured.
            }
        }

        // Daily EOD fallback via official NSE Bhavcopy MCP (indices & equities — unadjusted for splits/bonuses).
        if (interval == "1d" && _nseMcp is { IsEnabled: true } && _nseMcpOpt.UseAsFallbackForDhan)
        {
            try
            {
                if (IsIndexSymbol(symbol))
                {
                    return await _nseMcp.GetIndexHistoryAsync(symbol, lookbackDays, todayIst, ct);
                }
                return await _nseMcp.GetStockHistoryAsync(symbol, lookbackDays, todayIst, ct);
            }
            catch
            {
                return [];
            }
        }

        return [];
    }

    public Task<OptionChainSnapshot?> GetLatestOptionChainAsync(string underlying, CancellationToken ct = default) =>
        Task.FromResult(_oiStore.GetLatest(underlying));

    public int GetCurrentLotSize(string underlying) =>
        _scripMaster.GetLotSize(underlying, _tradingOpt.DefaultNiftyLotSize);

    public (decimal CurrentVix, decimal Slope5Day, string RegimeLabel) GetVixState() =>
        (_vix.CurrentVix, _vix.Vix5DaySlope, _vix.RegimeLabel);

    public Task<IReadOnlyList<OiMoverItem>> GetOiMoversAsync(CancellationToken ct = default)
    {
        var snap = _oiStore.GetLatest(_tradingOpt.PrimaryUnderlying);
        if (snap is null) return Task.FromResult<IReadOnlyList<OiMoverItem>>([]);

        var list = new List<OiMoverItem>();
        foreach (var s in snap.Strikes)
        {
            var oiChg = s.OpenInterest - s.PreviousOpenInterest;
            var oiChgPct = s.PreviousOpenInterest > 0 ? Math.Round((decimal)oiChg / s.PreviousOpenInterest * 100m, 2) : 0m;
            var pxChgPct = s.PreviousClosePrice > 0 ? Math.Round((s.LastPrice - s.PreviousClosePrice) / s.PreviousClosePrice * 100m, 2) : 0m;
            var interp = DerivativesAndBreadthAnalytics.ClassifyPriceOi(pxChgPct, oiChgPct);
            var side = s.OptionType == OptionType.Call ? "CE" : "PE";

            list.Add(new OiMoverItem(
                $"{snap.Underlying} {s.StrikePrice:0} {side}",
                "OPTIDX",
                side,
                s.LastPrice,
                pxChgPct,
                s.OpenInterest,
                oiChg,
                oiChgPct,
                interp,
                "DhanHQ",
                new DateTimeOffset(snap.CapturedAtUtc, TimeSpan.Zero)));
        }

        return Task.FromResult<IReadOnlyList<OiMoverItem>>(list.OrderByDescending(x => Math.Abs(x.OiChange)).Take(40).ToList());
    }

    public Task<FundamentalSnapshot?> GetFundamentalsAsync(string symbol, CancellationToken ct = default) =>
        _fundamentals.GetFundamentalsAsync(symbol, ct);

    public Task<IReadOnlyList<NewsIntelligenceItem>> GetRecentNewsAsync(int limit = 40, CancellationToken ct = default) =>
        _repo.GetNewsAsync(limit: limit, ct: ct);

    public Task<MacroSnapshot?> GetLatestMacroAsync(CancellationToken ct = default) =>
        _repo.GetLatestMacroSnapshotAsync(ct);

    public async Task<FiiDiiSnapshot?> GetLatestFiiDiiAsync(CancellationToken ct = default)
    {
        var live = await _fiiDii.GetLatestFlowsAsync(ct);
        if (live is not null) return live;
        var recent = await _repo.GetRecentFiiDiiAsync(1, ct);
        return recent.FirstOrDefault();
    }

    public Task<MarketBreadthSnapshot?> GetLatestBreadthAsync(CancellationToken ct = default) =>
        _repo.GetLatestBreadthAsync(ct);

    public Task<IReadOnlyList<SectorSnapshot>> GetLatestSectorsAsync(CancellationToken ct = default) =>
        _repo.GetLatestSectorsAsync(ct);

    public Task<IReadOnlyList<WatchlistItemDto>> GetWatchlistItemsAsync(CancellationToken ct = default) =>
        _repo.GetAllWatchlistItemsAsync(200, ct);

    public Task SaveBreadthAsync(MarketBreadthSnapshot snapshot, CancellationToken ct = default) =>
        _repo.SaveBreadthSnapshotAsync(snapshot, ct);

    public Task SaveSectorsAsync(IReadOnlyList<SectorSnapshot> sectors, CancellationToken ct = default) =>
        _repo.SaveSectorSnapshotsAsync(sectors, ct);

    private bool IsIndexSymbol(string symbol)
    {
        var s = symbol.Trim().ToUpperInvariant();
        return s.Equals(_tradingOpt.PrimaryUnderlying, StringComparison.OrdinalIgnoreCase)
               || s is "NIFTY" or "NIFTY50" or "NIFTY 50" or "BANKNIFTY" or "NIFTY BANK" or "BANK NIFTY"
                   or "FINNIFTY" or "MIDCPNIFTY" or "INDIAVIX" or "INDIA VIX";
    }

    private ScripInstrument? FindEquityScrip(string symbol) =>
        _scripMaster.AllInstruments.FirstOrDefault(i =>
            i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase)
            && (i.SymbolName.Equals(symbol, StringComparison.OrdinalIgnoreCase)
                || i.TradingSymbol.Equals(symbol, StringComparison.OrdinalIgnoreCase)));

    private static IReadOnlyList<NormalizedCandle> MapCandles(
        string secId, string symbol, string interval, IReadOnlyList<Candle> raw, TimeSpan duration) =>
        raw.Select(c => new NormalizedCandle(
            secId, symbol, interval,
            new DateTimeOffset(DateTime.SpecifyKind(c.OpenTimeUtc, DateTimeKind.Utc)),
            new DateTimeOffset(DateTime.SpecifyKind(c.OpenTimeUtc, DateTimeKind.Utc)).Add(duration),
            c.Open, c.High, c.Low, c.Close, c.Volume, "DhanHQ", DataQualityStatus.Valid)).ToList();
}
