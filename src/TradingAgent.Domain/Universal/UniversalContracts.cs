namespace TradingAgent.Domain.Universal;

public interface IMarketDataProvider
{
    string ProviderId { get; }
    string ProviderName { get; }
    int Priority { get; }
    bool IsConfigured { get; }
    IReadOnlyList<string> SupportedDatasets { get; }
    Task<(bool Healthy, string Detail)> CheckHealthAsync(CancellationToken ct = default);
    Task<NormalizedQuote?> GetQuoteAsync(string symbol, CancellationToken ct = default);
    Task<IReadOnlyList<NormalizedQuote>> GetQuotesAsync(IReadOnlyCollection<string> symbols, CancellationToken ct = default);
    Task<IReadOnlyList<NormalizedCandle>> GetHistoricalAsync(string symbol, DateTimeOffset fromUtc, DateTimeOffset toUtc, string interval, CancellationToken ct = default);
}

public interface IDerivativesDataProvider
{
    string ProviderId { get; }
    bool IsConfigured { get; }
    Task<IReadOnlyList<OiMoverItem>> GetOiMoversAsync(string underlying, CancellationToken ct = default);
}

public interface INewsProvider
{
    string ProviderId { get; }
    string ProviderName { get; }
    bool IsConfigured { get; }
    Task<IReadOnlyList<NewsIntelligenceItem>> FetchLatestAsync(DateTimeOffset? sinceUtc, CancellationToken ct = default);
}

public interface IMacroDataProvider
{
    string ProviderId { get; }
    string ProviderName { get; }
    bool IsConfigured { get; }
    Task<MacroSnapshot?> GetLatestMacroAsync(CancellationToken ct = default);
}

public interface IFundamentalsProvider
{
    string ProviderId { get; }
    string ProviderName { get; }
    bool IsConfigured { get; }
    Task<FundamentalSnapshot?> GetFundamentalsAsync(string symbol, CancellationToken ct = default);
}

public interface IFiiDiiProvider
{
    string ProviderId { get; }
    string ProviderName { get; }
    bool IsConfigured { get; }
    Task<FiiDiiSnapshot?> GetLatestFlowsAsync(CancellationToken ct = default);
}

public interface ITradingCalendar
{
    TradingSessionInfo GetSession(DateOnly dateIst);
    DateOnly GetLatestCompletedSession(DateTimeOffset nowUtc);
    bool IsTradingDay(DateOnly dateIst);
    bool IsMarketOpen(DateTimeOffset nowUtc);
    IReadOnlyList<TradingSessionInfo> GetUpcomingHolidays(DateOnly fromDateIst, int count = 15);
}

public interface IDataQualityService
{
    DataQualityStatus EvaluateQuoteFreshness(NormalizedQuote? quote, DateTimeOffset nowUtc, int? maxAgeSeconds = null);
    DataQualityStatus EvaluateTimestampFreshness(DateTimeOffset? timestampUtc, DateTimeOffset nowUtc, int maxAgeSeconds);
    IReadOnlyList<DataQualityIssue> ValidateCandles(IReadOnlyList<NormalizedCandle> candles, string datasetName);
    bool IsTradeEligible(IReadOnlyList<DataQualityIssue> issues, bool allowPartial);
}

public interface IProviderRegistry
{
    IReadOnlyList<ProviderRegistryEntry> GetAllProviders();
    Task<IReadOnlyList<ProviderRegistryEntry>> RefreshHealthAsync(CancellationToken ct = default);
    Task<ProviderRegistryEntry?> TestProviderAsync(string providerId, CancellationToken ct = default);
    void RecordSuccess(string providerId);
    void RecordError(string providerId, string error);
    void UpsertConfiguration(string providerId, bool enabled, int priority, bool isPrimary);
}

public interface IScanner
{
    ScannerDefinitionInfo Definition { get; }
    Task<ScannerRunRecord> ExecuteAsync(ScannerContext context, CancellationToken ct = default);
}

public interface IScannerOrchestrator
{
    IReadOnlyList<ScannerDefinitionInfo> GetScanners();
    ScannerDefinitionInfo? GetScanner(string scannerId);
    Task<ScannerRunRecord> RunScannerAsync(string scannerId, string triggerSource = "manual", DateOnly? sessionDateIst = null, CancellationToken ct = default);
    bool CancelRun(Guid runId);
    void UpdateScannerEnabled(string scannerId, bool enabled);
    IReadOnlyList<Guid> GetActiveRunIds();
}

public sealed record ScannerTradeActionResult(bool Succeeded, string Action, Guid? ProposalId, string Message);

public interface IScannerSignalExecutor
{
    Task<int> ExecuteConfirmedCandidatesAsync(ScannerRunRecord run, CancellationToken ct = default);
    Task<ScannerTradeActionResult> ExecuteOrProposeCandidateAsync(string scannerId, ScannerCandidateResult candidate, bool forceApproval = false, CancellationToken ct = default);
}

public interface IMarketRealtimePublisher
{
    Task PublishAsync(string group, string eventName, object payload, CancellationToken ct = default);
}

public interface IUniversalRepository
{
    Task SaveScannerRunAsync(ScannerRunRecord run, CancellationToken ct = default);
    Task<IReadOnlyList<ScannerRunRecord>> GetScannerRunsAsync(string? scannerId = null, int limit = 30, CancellationToken ct = default);
    Task<ScannerRunRecord?> GetScannerRunByIdAsync(Guid runId, CancellationToken ct = default);
    Task<ScannerCandidateResult?> GetCandidateByIdAsync(Guid candidateId, CancellationToken ct = default);
    Task<IReadOnlyList<(Guid RunId, string ScannerId, DateOnly SessionDateIst, ScannerCandidateResult Candidate)>> GetCandidatesByScannerAsync(string scannerId, int limit = 50, CancellationToken ct = default);

    Task SaveNewsItemsAsync(IReadOnlyList<NewsIntelligenceItem> items, CancellationToken ct = default);
    Task<IReadOnlyList<NewsIntelligenceItem>> GetNewsAsync(string? category = null, string? geography = null, int limit = 60, CancellationToken ct = default);

    Task SaveMacroSnapshotAsync(MacroSnapshot snapshot, CancellationToken ct = default);
    Task<MacroSnapshot?> GetLatestMacroSnapshotAsync(CancellationToken ct = default);

    Task SaveFiiDiiSnapshotAsync(FiiDiiSnapshot snapshot, CancellationToken ct = default);
    Task<IReadOnlyList<FiiDiiSnapshot>> GetRecentFiiDiiAsync(int limit = 15, CancellationToken ct = default);

    Task SaveBreadthSnapshotAsync(MarketBreadthSnapshot snapshot, CancellationToken ct = default);
    Task<MarketBreadthSnapshot?> GetLatestBreadthAsync(CancellationToken ct = default);

    Task SaveSectorSnapshotsAsync(IReadOnlyList<SectorSnapshot> sectors, CancellationToken ct = default);
    Task<IReadOnlyList<SectorSnapshot>> GetLatestSectorsAsync(CancellationToken ct = default);

    Task<IReadOnlyList<WatchlistDto>> GetWatchlistsAsync(CancellationToken ct = default);
    Task<WatchlistDto> CreateWatchlistAsync(string name, string description, CancellationToken ct = default);
    Task<(WatchlistDto? Watchlist, IReadOnlyList<WatchlistItemDto> Items)> GetWatchlistDetailAsync(Guid watchlistId, CancellationToken ct = default);
    Task<WatchlistItemDto?> AddWatchlistItemAsync(Guid watchlistId, string symbol, string scannerId, string direction, decimal referencePrice, decimal? stopLoss, decimal? target1, decimal? score, string provider, CancellationToken ct = default);
    Task<bool> DeleteWatchlistItemAsync(Guid watchlistId, Guid itemId, CancellationToken ct = default);
    Task<IReadOnlyList<WatchlistItemDto>> GetAllWatchlistItemsAsync(int limit = 200, CancellationToken ct = default);
    Task UpdateWatchlistItemPriceAsync(Guid itemId, decimal currentPrice, decimal? niftyReturnPct, CancellationToken ct = default);

    Task SaveBacktestRunAsync(BacktestRunSummary summary, CancellationToken ct = default);
    Task<IReadOnlyList<BacktestRunSummary>> GetBacktestRunsAsync(int limit = 30, CancellationToken ct = default);

    Task<IReadOnlyList<MarketBasketDto>> GetBasketsAsync(CancellationToken ct = default);
    Task<MarketBasketDto?> GetBasketByIdAsync(Guid basketId, CancellationToken ct = default);
    Task<MarketBasketDto> CreateBasketAsync(string name, string description, CancellationToken ct = default);
    Task<MarketBasketDto?> UpdateBasketAsync(Guid basketId, string name, string description, CancellationToken ct = default);
    Task<bool> DeleteBasketAsync(Guid basketId, CancellationToken ct = default);
    Task<MarketBasketItemDto?> AddBasketItemAsync(Guid basketId, string symbol, string securityId, string exchangeSegment, string displayName, CancellationToken ct = default);
    Task<bool> DeleteBasketItemAsync(Guid basketId, Guid itemId, CancellationToken ct = default);
}
