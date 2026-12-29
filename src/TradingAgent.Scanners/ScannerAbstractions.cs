using TradingAgent.Domain.Models;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Scanners;

/// <summary>
/// Normalized data access abstraction injected into all 12 scanners.
/// Scanners NEVER call broker or exchange APIs directly.
/// </summary>
public interface IScannerDataAccessor
{
    string PrimaryUnderlying { get; }
    IReadOnlyList<string> EquityUniverse { get; }
    Task<IReadOnlyList<NormalizedQuote>> GetEquityQuotesAsync(CancellationToken ct = default);
    Task<IReadOnlyList<NormalizedCandle>> GetHistoricalCandlesAsync(string symbol, string interval, int lookbackDays, CancellationToken ct = default);
    Task<OptionChainSnapshot?> GetLatestOptionChainAsync(string underlying, CancellationToken ct = default);
    int GetCurrentLotSize(string underlying);
    (decimal CurrentVix, decimal Slope5Day, string RegimeLabel) GetVixState();
    Task<IReadOnlyList<OiMoverItem>> GetOiMoversAsync(CancellationToken ct = default);
    Task<FundamentalSnapshot?> GetFundamentalsAsync(string symbol, CancellationToken ct = default);
    Task<IReadOnlyList<NewsIntelligenceItem>> GetRecentNewsAsync(int limit = 40, CancellationToken ct = default);
    Task<MacroSnapshot?> GetLatestMacroAsync(CancellationToken ct = default);
    Task<FiiDiiSnapshot?> GetLatestFiiDiiAsync(CancellationToken ct = default);
    Task<MarketBreadthSnapshot?> GetLatestBreadthAsync(CancellationToken ct = default);
    Task<IReadOnlyList<SectorSnapshot>> GetLatestSectorsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<WatchlistItemDto>> GetWatchlistItemsAsync(CancellationToken ct = default);
    Task SaveBreadthAsync(MarketBreadthSnapshot snapshot, CancellationToken ct = default);
    Task SaveSectorsAsync(IReadOnlyList<SectorSnapshot> sectors, CancellationToken ct = default);
}
