using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.DhanClient;

public sealed class DhanScripMasterService : IDhanScripMasterService
{
    private readonly HttpClient _httpClient;
    private readonly DhanOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<DhanScripMasterService> _logger;

    private volatile List<ScripInstrument> _instruments = [];
    private volatile Dictionary<string, ScripInstrument> _bySecurityId = new(StringComparer.Ordinal);

    public IReadOnlyList<ScripInstrument> AllInstruments => _instruments;
    public DateTime? LastSyncedAtUtc { get; private set; }

    public DhanScripMasterService(
        HttpClient httpClient,
        IOptions<DhanOptions> options,
        IClock clock,
        ILogger<DhanScripMasterService> logger)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task SyncAsync(CancellationToken ct = default)
    {
        _logger.LogInformation("Downloading DhanHQ Scrip Master from {Url}", _options.ScripMasterCsvUrl);
        using var response = await _httpClient.GetAsync(_options.ScripMasterCsvUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        var csv = await reader.ReadToEndAsync(ct);
        LoadFromCsv(csv);
        LastSyncedAtUtc = _clock.UtcNow;
        _logger.LogInformation("DhanHQ Scrip Master synced: {Count} NSE F&O instruments indexed", _instruments.Count);
    }

    public void LoadFromCsv(string csvContent)
    {
        var list = new List<ScripInstrument>(16_384);
        var byId = new Dictionary<string, ScripInstrument>(16_384, StringComparer.Ordinal);

        using var reader = new StringReader(csvContent);
        var headerLine = reader.ReadLine();
        if (string.IsNullOrWhiteSpace(headerLine)) return;

        var headers = headerLine.Split(',')
            .Select((h, i) => (Name: h.Trim().ToUpperInvariant(), Index: i))
            .ToDictionary(x => x.Name, x => x.Index, StringComparer.Ordinal);

        int Idx(string col) => headers.TryGetValue(col, out var i) ? i : -1;

        var exchIdx = Idx("SEM_EXM_EXCH_ID");
        var segIdx = Idx("SEM_SEGMENT");
        var secIdIdx = Idx("SEM_SMST_SECURITY_ID");
        var instIdx = Idx("SEM_INSTRUMENT_NAME");
        var tradingSymIdx = Idx("SEM_TRADING_SYMBOL");
        var customSymIdx = Idx("SEM_CUSTOM_SYMBOL");
        var lotIdx = Idx("SEM_LOT_UNITS");
        var expiryIdx = Idx("SEM_EXPIRY_DATE");
        var strikeIdx = Idx("SEM_STRIKE_PRICE");
        var optTypeIdx = Idx("SEM_OPTION_TYPE");
        var tickIdx = Idx("SEM_TICK_SIZE");
        var symbolNameIdx = Idx("SM_SYMBOL_NAME");

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cols = line.Split(',');

            var exchange = GetCol(cols, exchIdx);
            var segment = GetCol(cols, segIdx);
            var instName = GetCol(cols, instIdx);

            // Index NSE Derivatives (FUTIDX/OPTIDX/FUTSTK/OPTSTK) + IDX_I spot indices.
            var isNseDeriv = exchange.Equals("NSE", StringComparison.OrdinalIgnoreCase)
                             && segment.Equals("D", StringComparison.OrdinalIgnoreCase)
                             && (instName.Equals("FUTIDX", StringComparison.OrdinalIgnoreCase)
                                 || instName.Equals("OPTIDX", StringComparison.OrdinalIgnoreCase)
                                 || instName.Equals("FUTSTK", StringComparison.OrdinalIgnoreCase)
                                 || instName.Equals("OPTSTK", StringComparison.OrdinalIgnoreCase));

            var isIndex = segment.Equals("I", StringComparison.OrdinalIgnoreCase)
                          || instName.Equals("INDEX", StringComparison.OrdinalIgnoreCase);

            var isNseEquity = exchange.Equals("NSE", StringComparison.OrdinalIgnoreCase)
                              && segment.Equals("E", StringComparison.OrdinalIgnoreCase)
                              && (instName.Equals("EQUITY", StringComparison.OrdinalIgnoreCase)
                                  || instName.Equals("EQ", StringComparison.OrdinalIgnoreCase)
                                  || instName.Equals("ES", StringComparison.OrdinalIgnoreCase));

            if (!isNseDeriv && !isIndex && !isNseEquity) continue;

            var securityId = GetCol(cols, secIdIdx);
            if (string.IsNullOrWhiteSpace(securityId)) continue;

            var tradingSymbol = GetCol(cols, tradingSymIdx);
            var symbolName = GetCol(cols, symbolNameIdx);
            var customSymbol = GetCol(cols, customSymIdx);
            var underlying = ExtractUnderlying(symbolName, tradingSymbol, customSymbol);

            DateOnly? expiry = ParseExpiryDate(GetCol(cols, expiryIdx));
            decimal? strike = ParseDecimal(GetCol(cols, strikeIdx));
            OptionType? optType = ParseOptionType(GetCol(cols, optTypeIdx));
            var lotSize = (int)Math.Max(1, Math.Round(ParseDecimal(GetCol(cols, lotIdx)) ?? 1m));
            var tickSize = ParseDecimal(GetCol(cols, tickIdx)) ?? 0.05m;

            var instrument = new ScripInstrument(
                securityId,
                exchange,
                segment,
                instName,
                symbolName,
                tradingSymbol,
                underlying,
                expiry,
                strike,
                optType,
                lotSize,
                tickSize);

            list.Add(instrument);
            byId[securityId] = instrument;
        }

        _instruments = list;
        _bySecurityId = byId;
    }

    public ScripInstrument? GetCurrentMonthFuture(string underlying, DateOnly asOfIst)
    {
        return _instruments
            .Where(i => i.IsFuture
                        && i.UnderlyingSymbol.Equals(underlying, StringComparison.OrdinalIgnoreCase)
                        && i.ExpiryDate.HasValue
                        && i.ExpiryDate.Value >= asOfIst)
            .OrderBy(i => i.ExpiryDate!.Value)
            .FirstOrDefault();
    }

    public IReadOnlyList<DateOnly> GetUpcomingOptionExpiries(string underlying, DateOnly asOfIst)
    {
        return _instruments
            .Where(i => i.IsOption
                        && i.UnderlyingSymbol.Equals(underlying, StringComparison.OrdinalIgnoreCase)
                        && i.ExpiryDate.HasValue
                        && i.ExpiryDate.Value >= asOfIst)
            .Select(i => i.ExpiryDate!.Value)
            .Distinct()
            .OrderBy(d => d)
            .ToList();
    }

    public ScripInstrument? GetOptionContract(string underlying, DateOnly expiry, decimal strike, OptionType optionType)
    {
        return _instruments.FirstOrDefault(i =>
            i.IsOption
            && i.UnderlyingSymbol.Equals(underlying, StringComparison.OrdinalIgnoreCase)
            && i.ExpiryDate == expiry
            && i.StrikePrice.HasValue
            && Math.Abs(i.StrikePrice.Value - strike) < 0.01m
            && i.OptionType == optionType);
    }

    public ScripInstrument? GetBySecurityId(string securityId) =>
        _bySecurityId.TryGetValue(securityId, out var inst) ? inst : null;

    public int GetLotSize(string underlying, int fallback)
    {
        var fut = _instruments.FirstOrDefault(i =>
            (i.IsFuture || i.IsOption)
            && i.UnderlyingSymbol.Equals(underlying, StringComparison.OrdinalIgnoreCase)
            && i.LotSize > 0);
        return fut?.LotSize ?? fallback;
    }

    private static string GetCol(string[] cols, int index) =>
        index >= 0 && index < cols.Length ? cols[index].Trim().Trim('"') : string.Empty;

    private static string ExtractUnderlying(string symbolName, string tradingSymbol, string customSymbol)
    {
        if (!string.IsNullOrWhiteSpace(tradingSymbol))
        {
            var dash = tradingSymbol.IndexOf('-');
            if (dash > 0) return tradingSymbol[..dash].Trim().ToUpperInvariant();
        }
        if (!string.IsNullOrWhiteSpace(symbolName))
        {
            var first = symbolName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(first)) return first.Trim().ToUpperInvariant();
        }
        return customSymbol.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant() ?? string.Empty;
    }

    private static DateOnly? ParseExpiryDate(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var datePart = raw.Split(' ')[0];
        if (DateOnly.TryParseExact(datePart, ["yyyy-MM-dd", "dd-MM-yyyy", "dd-MMM-yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
        {
            return d;
        }
        return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? DateOnly.FromDateTime(dt)
            : null;
    }

    private static decimal? ParseDecimal(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        return decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) ? val : null;
    }

    private static OptionType? ParseOptionType(string raw) => raw.Trim().ToUpperInvariant() switch
    {
        "CE" or "CALL" => OptionType.Call,
        "PE" or "PUT" => OptionType.Put,
        _ => null
    };
}
