using System.Text.Json;

namespace TradingAgent.Domain.Universal;

public sealed record NseMcpToolInfo(
    string Server,
    string Name,
    string Description,
    JsonElement InputSchema);

public sealed record NseMcpServerStatus(
    string ServerKey,
    string Endpoint,
    bool Enabled,
    bool Healthy,
    int ToolCount,
    long? LatencyMs,
    string? Error,
    DateTimeOffset CheckedAtUtc);

public sealed record NseMcpHealthReport(
    bool Enabled,
    bool Healthy,
    NseMcpServerStatus Bhavcopy,
    NseMcpServerStatus MarketLive,
    DateTimeOffset CheckedAtUtc);

public sealed record NseMcpRawResult(
    string Server,
    string ToolName,
    bool Succeeded,
    string? RawText,
    JsonElement? Data,
    string? Error,
    DateTimeOffset RetrievedAtUtc,
    string Disclaimer = "NSE official MCP data: for informational/research use; live snapshots delayed 1-3 min; bhavcopy prices are unadjusted for splits/bonuses.");

public sealed record NseMcpMoversResult(
    string Source,
    IReadOnlyList<NormalizedQuote> Gainers,
    IReadOnlyList<NormalizedQuote> Losers,
    string? Error,
    DateTimeOffset RetrievedAtUtc);

public sealed record NseMcpMarketMoodResult(
    string? Date,
    decimal? Vix,
    decimal? VixChangePct,
    int? Advances,
    int? Declines,
    int? Unchanged,
    decimal? AdvanceDeclineRatio,
    string RawJson,
    DateTimeOffset RetrievedAtUtc);

/// <summary>
/// Client for NSE's official Streamable-HTTP MCP servers:
/// - Bhavcopy server: https://mcp.nseindia.in/bhavcopy/cm/mcp (EOD history, breadth, mood, 52W, corporate actions)
/// - CM Market Live server: https://mcp.nseindia.in/cmmkt/mcp (1-3 min delayed live quotes, indices, movers)
/// </summary>
public interface INseMcpClient
{
    bool IsEnabled { get; }
    string BhavcopyEndpoint { get; }
    string MarketLiveEndpoint { get; }

    Task<NseMcpHealthReport> CheckHealthAsync(CancellationToken ct = default);
    Task<IReadOnlyList<NseMcpToolInfo>> ListToolsAsync(string server = "all", CancellationToken ct = default);
    Task<NseMcpRawResult> CallToolAsync(string server, string toolName, IReadOnlyDictionary<string, object?>? arguments = null, CancellationToken ct = default);

    Task<NormalizedQuote?> GetEquityQuoteAsync(string symbol, CancellationToken ct = default);
    Task<IReadOnlyList<NormalizedQuote>> GetBulkQuotesAsync(IReadOnlyCollection<string> symbols, CancellationToken ct = default);
    Task<NormalizedQuote?> GetIndexQuoteAsync(string indexName, CancellationToken ct = default);
    Task<IReadOnlyList<NormalizedCandle>> GetStockHistoryAsync(string symbol, int lookbackDays, DateOnly? endDate = null, CancellationToken ct = default);
    Task<IReadOnlyList<NormalizedCandle>> GetIndexHistoryAsync(string indexName, int lookbackDays, DateOnly? endDate = null, CancellationToken ct = default);
    Task<MarketBreadthSnapshot?> GetMarketBreadthAsync(DateOnly? date = null, CancellationToken ct = default);
    Task<NseMcpMarketMoodResult?> GetMarketMoodAsync(DateOnly? date = null, CancellationToken ct = default);
    Task<NseMcpMoversResult> GetTopMoversAsync(string source = "live", int limit = 10, DateOnly? date = null, CancellationToken ct = default);
    Task<NseMcpRawResult> Get52WeekHighLowAsync(string symbol, CancellationToken ct = default);
    Task<NseMcpRawResult> GetCorporateActionsAsync(string symbol, CancellationToken ct = default);
    Task<NseMcpRawResult> GetIndexSnapshotAsync(DateOnly? date = null, CancellationToken ct = default);
}
