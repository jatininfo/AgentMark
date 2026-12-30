namespace TradingAgent.Domain.Universal;

public enum DataQualityStatus
{
    Valid = 0,
    Stale = 1,
    Missing = 2,
    Partial = 3,
    Conflicted = 4,
    Invalid = 5,
    Provisional = 6
}

public enum ScannerRunStatus
{
    Queued = 0,
    Running = 1,
    Completed = 2,
    Partial = 3,
    Failed = 4,
    Cancelled = 5,
    SkippedNoSession = 6
}

public enum CandidateLifecycleStage
{
    Discovery = 0,
    Watch = 1,
    EarlyRecovery = 2,
    ConfirmedRecovery = 3,
    Breakout = 4,
    TradeIn = 5,
    Exit = 6,
    Invalidated = 7
}

public enum NewsVerificationStatus
{
    Fact = 0,
    Attributed = 1,
    Unverified = 2
}

public enum NewsSeverity
{
    Low = 0,
    Medium = 1,
    High = 2,
    Critical = 3
}

public sealed record DataQualityIssue(
    string Dataset,
    DataQualityStatus Status,
    string Reason,
    DateTimeOffset? DataTimestampUtc = null,
    string? Provider = null);

public sealed record NormalizedQuote(
    string InstrumentId,
    string Symbol,
    string Exchange,
    decimal LastTradedPrice,
    decimal Open,
    decimal High,
    decimal Low,
    decimal PreviousClose,
    long? Volume,
    decimal? Turnover,
    decimal? BidPrice,
    decimal? AskPrice,
    long? OpenInterest,
    long? PreviousOpenInterest,
    DateTimeOffset ExchangeTimestampUtc,
    DateTimeOffset RetrievedAtUtc,
    string Provider,
    DataQualityStatus Quality)
{
    public decimal ChangePct => PreviousClose > 0m ? Math.Round((LastTradedPrice - PreviousClose) / PreviousClose * 100m, 2) : 0m;
}

public sealed record NormalizedCandle(
    string InstrumentId,
    string Symbol,
    string Interval,
    DateTimeOffset StartTimeUtc,
    DateTimeOffset EndTimeUtc,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    long Volume,
    string Provider,
    DataQualityStatus Quality);

public sealed record ProviderRegistryEntry(
    string ProviderId,
    string ProviderName,
    string ProviderType,
    bool Enabled,
    int Priority,
    bool IsPrimary,
    IReadOnlyList<string> SupportedDatasets,
    int RateLimitPerSecond,
    string HealthStatus,
    DateTimeOffset? LastSuccessUtc,
    string? LastError,
    DateTimeOffset? LastCheckedUtc,
    string SecretReference,
    bool IsConfigured);

public sealed record TradingSessionInfo(
    DateOnly SessionDateIst,
    bool IsTradingDay,
    bool IsHoliday,
    string? HolidayName,
    bool IsSpecialSession,
    TimeOnly MarketOpenIst,
    TimeOnly MarketCloseIst,
    TimeOnly PreOpenStartIst,
    TimeOnly DerivativesCloseIst,
    string Source,
    DateTimeOffset UpdatedAtUtc);

public sealed record MarketBreadthSnapshot(
    DateOnly SessionDateIst,
    string Universe,
    int Advancers,
    int Decliners,
    int Unchanged,
    decimal AdvanceDeclineRatio,
    int New52WeekHighs,
    int New52WeekLows,
    int AboveSma20,
    int AboveSma50,
    int AboveSma200,
    int TotalEvaluated,
    string Provider,
    DataQualityStatus Quality,
    DateTimeOffset CapturedAtUtc);

public sealed record SectorSnapshot(
    string SectorName,
    string Symbol,
    decimal LastPrice,
    decimal ChangePct,
    decimal RelativeStrengthVsNifty,
    string TrendLabel,
    string Provider,
    DataQualityStatus Quality,
    DateTimeOffset CapturedAtUtc);

public sealed record FundamentalSnapshot(
    string Symbol,
    decimal? DebtToEquity,
    decimal? InterestCoverage,
    decimal? OperatingCashFlowCr,
    decimal? FreeCashFlowCr,
    decimal? RocePct,
    decimal? RoePct,
    decimal? RevenueGrowthPct,
    decimal? ProfitGrowthPct,
    decimal? OperatingMarginPct,
    decimal? PeRatio,
    decimal? PbRatio,
    decimal? MarketCapCr,
    decimal? Week52High,
    decimal? Week52Low,
    string Provider,
    DataQualityStatus Quality,
    DateTimeOffset AsOfUtc);

public sealed record MacroSnapshot(
    decimal? GiftNifty,
    decimal? GiftNiftyChangePct,
    decimal? UsSp500ChangePct,
    decimal? UsNasdaqChangePct,
    decimal? NikkeiChangePct,
    decimal? HangSengChangePct,
    decimal? UsdInr,
    decimal? UsdInrChangePct,
    decimal? BrentCrude,
    decimal? WtiCrude,
    decimal? Us10YearYield,
    decimal? India10YearYield,
    string Provider,
    DataQualityStatus Quality,
    DateTimeOffset CapturedAtUtc);

public sealed record FiiDiiSnapshot(
    DateOnly SessionDateIst,
    decimal? FiiBuyCr,
    decimal? FiiSellCr,
    decimal? FiiNetCr,
    decimal? DiiBuyCr,
    decimal? DiiSellCr,
    decimal? DiiNetCr,
    string Provider,
    DataQualityStatus Quality,
    DateTimeOffset CapturedAtUtc);

public sealed record NewsIntelligenceItem(
    Guid EventId,
    string Headline,
    string Source,
    string? Url,
    string? Excerpt,
    DateTimeOffset PublishedAtUtc,
    DateTimeOffset IngestedAtUtc,
    DateTimeOffset? ExpiresAtUtc,
    string Geography,
    string Category,
    decimal CredibilityScore,
    NewsSeverity Severity,
    decimal SentimentScore,
    decimal IndiaSensitivityScore,
    NewsVerificationStatus VerificationStatus,
    IReadOnlyList<string> AffectedEntities,
    IReadOnlyList<string> AffectedSectors,
    IReadOnlyList<string> AffectedCommodities,
    string ContentHash,
    string Impact = "NEUTRAL",
    string ImpactColor = "AMBER");

public sealed record SetupScore(
    decimal TechnicalScore,
    decimal FundamentalScore,
    decimal SentimentScore,
    decimal VolumeScore,
    decimal LiquidityScore,
    decimal RawScore,
    decimal MaxPossibleScore,
    decimal MissingDataPenalty,
    decimal DataCoveragePct,
    decimal CombinedScore,
    string Explanation);

public sealed record RiskAssessment(
    string Decision,
    decimal CapitalInr,
    decimal MaxAllowedLossInr,
    decimal StopPoints,
    int LotSize,
    int RecommendedLots,
    decimal GrossRiskInr,
    decimal EstimatedChargesInr,
    decimal EstimatedSlippageInr,
    decimal TotalRiskInr,
    decimal RewardRiskRatio,
    string Assumptions,
    IReadOnlyList<string> RejectionReasons,
    string RiskConfigVersion);

public sealed record ScannerDefinitionInfo(
    string ScannerId,
    string DisplayName,
    string Category,
    string Description,
    string RuleVersion,
    bool Enabled,
    string ScheduleDescription,
    IReadOnlyList<string> RequiredDatasets,
    bool RecommendationsOnly);

public sealed record ScannerCandidateResult(
    Guid CandidateId,
    string InstrumentId,
    string Symbol,
    string Direction,
    decimal? ReferencePrice,
    decimal? EntryLower,
    decimal? EntryUpper,
    decimal? StopLoss,
    decimal? Target1,
    decimal? Target2,
    decimal? RewardRisk,
    SetupScore Score,
    RiskAssessment? Risk,
    CandidateLifecycleStage Stage,
    string TradeDecision,
    string Explanation,
    IReadOnlyList<string> Evidence,
    IReadOnlyList<string> MissingFields,
    IReadOnlyList<string> InvalidationConditions,
    string Provider,
    DataQualityStatus Quality,
    DateTimeOffset DataTimestampUtc,
    string MetadataJson = "{}");

public sealed record ScannerRunRecord(
    Guid RunId,
    string ScannerId,
    string DisplayName,
    DateOnly SessionDateIst,
    string RuleVersion,
    string ConfigVersion,
    ScannerRunStatus Status,
    int CandidatesFound,
    int CandidatesRejected,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset CompletedAtUtc,
    string TriggerSource,
    string TraceId,
    IReadOnlyList<DataQualityIssue> DataQualityIssues,
    IReadOnlyList<ScannerCandidateResult> Candidates,
    string? SummaryJson = null);

public sealed record ScannerContext(
    Guid RunId,
    string ScannerId,
    DateOnly SessionDateIst,
    string ConfigurationVersion,
    DateTimeOffset RequestedAtUtc,
    string TriggerSource,
    string TraceId);

public sealed record SmcStructureItem(
    string ConceptType,
    string Direction,
    string Timeframe,
    decimal PriceLow,
    decimal PriceHigh,
    DateTimeOffset CandleTimeUtc,
    string DetectionRule,
    string Status,
    decimal InvalidationPrice,
    bool IsActive);

public sealed record VolumeProfileResult(
    decimal PointOfControl,
    decimal ValueAreaHigh,
    decimal ValueAreaLow,
    decimal SessionVwap,
    decimal AnchoredVwap,
    decimal VwapUpperBand,
    decimal VwapLowerBand,
    IReadOnlyList<(decimal PriceLevel, long Volume, string NodeType)> Bins,
    bool IsOhlcvApproximation,
    string Disclaimer);

public sealed record OiMoverItem(
    string Symbol,
    string Segment,
    string Direction,
    decimal LastPrice,
    decimal PriceChangePct,
    long OpenInterest,
    long OiChange,
    decimal OiChangePct,
    string Interpretation,
    string Provider,
    DateTimeOffset CapturedAtUtc);

public sealed record WatchlistDto(
    Guid WatchlistId,
    string Name,
    string Description,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int ItemCount);

public sealed record WatchlistItemDto(
    Guid ItemId,
    Guid WatchlistId,
    string Symbol,
    string ScannerId,
    string Direction,
    decimal ReferencePrice,
    decimal? CurrentPrice,
    decimal? StopLoss,
    decimal? Target1,
    decimal? OriginalScore,
    decimal? LatestScore,
    CandidateLifecycleStage Stage,
    decimal? ReturnPct,
    decimal? NiftyRelativeReturnPct,
    decimal? MaxFavourableExcursionPct,
    decimal? MaxAdverseExcursionPct,
    string? InvalidationReason,
    string Provider,
    DateTimeOffset FirstRecommendedAtUtc,
    DateTimeOffset LastUpdatedAtUtc);

public sealed record BacktestRunSummary(
    Guid BacktestId,
    string ScannerId,
    string Symbol,
    string RuleVersion,
    DateOnly FromDate,
    DateOnly ToDate,
    int TotalTrades,
    int Wins,
    int Losses,
    decimal WinRatePct,
    decimal ProfitFactor,
    decimal ExpectancyInr,
    decimal MaxDrawdownInr,
    decimal TotalNetPnlInr,
    decimal ReturnOnRiskPct,
    decimal FalsePositiveRatePct,
    decimal CostPerLotInr,
    string Assumptions,
    DateTimeOffset ExecutedAtUtc);

public sealed record MarketBasketItemDto(
    Guid ItemId,
    Guid BasketId,
    string Symbol,
    string SecurityId,
    string ExchangeSegment,
    string DisplayName,
    DateTimeOffset AddedAtUtc);

public sealed record MarketBasketDto(
    Guid BasketId,
    string Name,
    string Description,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<MarketBasketItemDto> Items);
