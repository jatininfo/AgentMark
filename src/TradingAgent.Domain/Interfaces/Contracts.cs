using System.Threading.Channels;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Models;

namespace TradingAgent.Domain.Interfaces;

public interface IDhanScripMasterService
{
    Task SyncAsync(CancellationToken ct = default);
    ScripInstrument? GetCurrentMonthFuture(string underlying, DateOnly asOfIst);
    IReadOnlyList<DateOnly> GetUpcomingOptionExpiries(string underlying, DateOnly asOfIst);
    ScripInstrument? GetOptionContract(string underlying, DateOnly expiry, decimal strike, OptionType optionType);
    ScripInstrument? GetBySecurityId(string securityId);
    int GetLotSize(string underlying, int fallback);
    IReadOnlyList<ScripInstrument> AllInstruments { get; }
    DateTime? LastSyncedAtUtc { get; }
}

public sealed record AiPerformanceSnapshot(
    int SampleCount,
    decimal WinRatePct,
    decimal AveragePnlInr,
    decimal CalibratedScore,
    string Summary);

public sealed record PositionProtectionUpdateResult(
    bool Succeeded,
    string Message,
    PositionState? Position = null);

public interface IAiPerformanceFeedbackService
{
    Task<AiPerformanceSnapshot> GetSnapshotAsync(
        int rawScore,
        DateTime asOfUtc,
        int lookbackTrades,
        int minimumSamples,
        CancellationToken ct = default);
}

public interface IAiGateEvaluator
{
    AiGateDecision Evaluate(
        AiEnrichmentResult aiResult,
        AiPerformanceSnapshot feedback,
        RiskOptions options);
}

public interface IDhanRestClient
{
    Task<bool> CheckProfileHealthAsync(CancellationToken ct = default);
    Task<FundLimitSnapshot> GetFundLimitAsync(CancellationToken ct = default);
    Task<IReadOnlyList<BrokerPosition>> GetPositionsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<DateOnly>> GetOptionExpiryListAsync(int underlyingScrip, string underlyingSeg, CancellationToken ct = default);
    Task<OptionChainSnapshot> GetOptionChainAsync(int underlyingScrip, string underlyingSeg, DateOnly expiryDate, string underlyingSymbol, CancellationToken ct = default);
    Task<IReadOnlyList<Candle>> GetIntradayHistoricalAsync(string securityId, string exchangeSegment, string instrument, int intervalMinutes, DateTime fromUtc, DateTime toUtc, CancellationToken ct = default);
    Task<IReadOnlyList<Candle>> GetDailyHistoricalAsync(string securityId, string exchangeSegment, string instrument, DateOnly fromDate, DateOnly toDate, int expiryCode = 0, CancellationToken ct = default);
    Task<IReadOnlyList<Candle>> GetRollingOptionHistoricalAsync(string securityId, string exchangeSegment, string instrument, int intervalMinutes, string expiryFlag, int expiryCode, string strike, OptionType optionType, DateOnly fromDate, DateOnly toDate, CancellationToken ct = default);
    Task<OrderResult> PlaceOrderAsync(OrderRequest request, CancellationToken ct = default);
    Task<OrderResult> ModifyOrderAsync(string brokerOrderId, OrderType orderType, int quantity, decimal price, decimal triggerPrice, string validity = "DAY", CancellationToken ct = default);
    Task<bool> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default);
    Task<OrderResult?> GetOrderByCorrelationIdAsync(string correlationId, CancellationToken ct = default);
    Task<IReadOnlyList<OrderUpdateEvent>> GetOrderBookAsync(CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, DhanEquityQuote>> GetEquityMarketQuotesAsync(IReadOnlyCollection<string> securityIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<string, DhanEquityQuote>>(new Dictionary<string, DhanEquityQuote>());
}

public sealed record DhanEquityQuote(
    string SecurityId,
    decimal Ltp,
    decimal Open,
    decimal High,
    decimal Low,
    decimal PreviousClose,
    long? Volume);

public interface IMarketFeedStatus
{
    bool IsMarketFeedConnected { get; }
    bool IsOrderFeedConnected { get; }
    DateTime? LastMarketTickAtUtc { get; }
    short? LastMarketDisconnectCode => null;
}

public interface ITelegramHealthCheck
{
    Task<(bool Configured, bool Healthy, string Detail)> CheckHealthAsync(CancellationToken ct = default);
}

public interface IMarketFeedSubscriptionManager
{
    Task SubscribeAsync(IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)> instruments, int requestCode = 21, CancellationToken ct = default);
    Task UnsubscribeAsync(IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)> instruments, CancellationToken ct = default);
}

public interface ITickPublisher
{
    ValueTask PublishAsync(Tick tick, CancellationToken ct = default);
}

public interface ICandleFeed
{
    ChannelReader<Candle> ClosedCandles { get; }
    IReadOnlyList<Candle> GetHistory(string securityId, CandleTimeframe timeframe);
    decimal GetSessionVwap(string securityId);
    void WarmUp(string securityId, IEnumerable<Candle> historicalFiveMinuteCandles);
}

public interface IOptionChainSnapshotStore
{
    void RecordSnapshot(OptionChainSnapshot snapshot);
    OptionChainSnapshot? GetLatest(string underlying);
    int GetSnapshotCount(string underlying) => GetLatest(underlying) is null ? 0 : 1;
    OiChangeEvaluation EvaluateOiUnwinding(string underlying, decimal futuresPrice, TradeDirection direction, int lookbackMinutes, decimal dominanceRatio);
}

public interface IVixProvider
{
    decimal CurrentVix { get; }
    decimal Vix5DaySlope { get; }
    string RegimeLabel { get; }
    Task RefreshAsync(CancellationToken ct = default);
}

public sealed record StrategyDescriptor(
    string StrategyId,
    string DisplayName,
    string Category,
    string Description,
    string Version,
    CandleTimeframe Timeframe,
    bool Enabled,
    int SignalsGeneratedToday,
    DateTime? LastEvaluatedAtUtc,
    DateTime? LastSignalAtUtc,
    string? LastOutcomeReason);

public interface IStrategy
{
    string Name { get; }
    string StrategyId => Name;
    string DisplayName => Name;
    string Category => "Intraday";
    string Description => "Plug-and-play candle strategy module.";
    string Version => "1.0.0";
    CandleTimeframe Timeframe => CandleTimeframe.FiveMinutes;
    bool EnabledByDefault => true;

    SignalEvent? EvaluateCandleClose(Candle closedCandle, IReadOnlyList<Candle> candleHistory, decimal sessionVwap);
    StrategyEvaluationResult EvaluateWithDiagnostics(Candle closedCandle, IReadOnlyList<Candle> candleHistory, decimal sessionVwap) =>
        new(EvaluateCandleClose(closedCandle, candleHistory, sessionVwap), null);
}

public interface IStrategyRegistry
{
    IReadOnlyList<StrategyDescriptor> GetStrategies();
    StrategyDescriptor? GetStrategy(string strategyId);
    bool IsEnabled(string strategyId);
    StrategyDescriptor SetEnabled(string strategyId, bool enabled);
    IReadOnlyList<IStrategy> GetEnabledStrategies();
    void RecordEvaluation(string strategyId, DateTime utcNow, bool signalGenerated, string? outcomeReason = null);
}

public sealed record StrikeSelectionResult(SelectedContract? Contract, string? FailureReason);

public interface IDynamicStrikeSelector
{
    SelectedContract? SelectContract(SignalEvent signal, OptionChainSnapshot currentExpiryChain, OptionChainSnapshot? nextExpiryChain, DateOnly tradingDateIst);
    StrikeSelectionResult SelectContractWithDiagnostics(SignalEvent signal, OptionChainSnapshot currentExpiryChain, OptionChainSnapshot? nextExpiryChain, DateOnly tradingDateIst)
    {
        var c = SelectContract(signal, currentExpiryChain, nextExpiryChain, tradingDateIst);
        return new(c, c is null ? "No contract passed DynamicStrikeSelector gates" : null);
    }
}

public interface IAiEnrichmentAgent
{
    Task<AiEnrichmentResult> EnrichAsync(SignalEvent signal, SelectedContract contract, CancellationToken ct = default);

    Task<AiEnrichmentResult> EnrichScannerCandidateAsync(
        string scannerId,
        TradingAgent.Domain.Universal.ScannerCandidateResult candidate,
        SelectedContract contract,
        CancellationToken ct = default)
        => Task.FromResult(new AiEnrichmentResult(
            true,
            Math.Clamp((int)Math.Round(candidate.Score.CombinedScore / 10m, MidpointRounding.AwayFromZero), 1, 10),
            [candidate.Explanation],
            UsedFallback: true,
            FallbackReason: "Scanner AI enrichment not overridden"));
}

public interface ISignalScoringWorkflow
{
    Task<AiEnrichmentResult> ScoreStrategySignalAsync(SignalEvent signal, SelectedContract contract, CancellationToken ct = default);
    Task<AiEnrichmentResult> ScoreScannerSignalAsync(string scannerId, TradingAgent.Domain.Universal.ScannerCandidateResult candidate, SelectedContract contract, CancellationToken ct = default);
}

public interface IPortfolioContextProvider
{
    Task<FundLimitSnapshot> GetFundLimitAsync(CancellationToken ct = default);
    Task<IReadOnlyList<BrokerPosition>> GetOpenPositionsAsync(CancellationToken ct = default);
    Task<DailyRiskState> GetDailyRiskStateAsync(CancellationToken ct = default);
}

public interface IMarketContextProvider
{
    Task<MarketContextSnapshot> GetMarketContextAsync(string underlying, CancellationToken ct = default);
}

public interface INewsContextProvider
{
    Task<IReadOnlyList<NewsHeadline>> GetRecentHeadlinesAsync(string underlying, CancellationToken ct = default);
}

public interface ITradeProposalRepository
{
    Task CreateAsync(TradeProposal proposal, CancellationToken ct = default);
    Task<TradeProposal?> GetByIdAsync(Guid proposalId, CancellationToken ct = default);
    Task UpdateStatusAsync(Guid proposalId, ProposalStatus status, string? notes = null, DateTime? decidedAtUtc = null, long? telegramMessageId = null, CancellationToken ct = default);
    Task<IReadOnlyList<TradeProposal>> GetExpiredNotifiedAsync(DateTime utcNow, CancellationToken ct = default);
    Task<IReadOnlyList<TradeProposal>> GetRecentAsync(int limit = 20, CancellationToken ct = default);
}

public interface IOrderAuditRepository
{
    Task AddAsync(OrderAuditRecord record, CancellationToken ct = default);
    Task<IReadOnlyList<OrderAuditRecord>> GetByProposalIdAsync(Guid proposalId, CancellationToken ct = default);
    Task<IReadOnlyList<OrderAuditRecord>> GetRecentAsync(int limit = 15, CancellationToken ct = default);
}

public interface IStrategySignalLogRepository
{
    Task AddAsync(StrategySignalLogRecord record, CancellationToken ct = default);
    Task<IReadOnlyList<StrategySignalLogRecord>> GetRecentAsync(int limit = 100, CancellationToken ct = default);
}

public interface IPositionRepository
{
    Task UpsertAsync(PositionState position, CancellationToken ct = default);
    Task<IReadOnlyList<PositionState>> GetOpenPositionsAsync(CancellationToken ct = default);
    Task<IReadOnlyList<PositionState>> GetRecentAsync(int limit = 100, CancellationToken ct = default);
    Task<PositionState?> GetByIdAsync(Guid positionId, CancellationToken ct = default);
}

public interface IPortfolioService
{
    Task<IReadOnlyList<Portfolio>> GetPortfoliosAsync(string ownerKey, CancellationToken ct = default);
    Task<Portfolio?> GetByIdAsync(Guid portfolioId, string ownerKey, CancellationToken ct = default);
    Task<Portfolio> CreateAsync(string ownerKey, CreatePortfolioRequest request, CancellationToken ct = default);
    Task<Portfolio> SelectAsync(Guid portfolioId, string ownerKey, CancellationToken ct = default);
    Task<Portfolio> GetExecutionPortfolioAsync(string ownerKey, ExecutionMode executionMode, CancellationToken ct = default);
    Task<PortfolioLedgerEntry> DepositAsync(Guid portfolioId, string ownerKey, PortfolioCashMovementRequest request, CancellationToken ct = default);
    Task<PortfolioLedgerEntry> WithdrawAsync(Guid portfolioId, string ownerKey, PortfolioCashMovementRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<PortfolioLedgerEntry>> GetLedgerAsync(Guid portfolioId, string ownerKey, int limit = 100, CancellationToken ct = default);
    Task<Portfolio> SetRiskLimitAsync(Guid portfolioId, string ownerKey, PortfolioRiskLimitRequest request, CancellationToken ct = default);
    Task<PortfolioSummary> GetSummaryAsync(Guid portfolioId, string ownerKey, CancellationToken ct = default);
    Task<bool> CanOpenPositionAsync(Guid portfolioId, string ownerKey, decimal requiredRiskInr, CancellationToken ct = default);
}

public interface IRedisStateService
{
    Task<bool> TryAcquireProposalLockAsync(Guid proposalId, TimeSpan ttl, CancellationToken ct = default);
    Task ReleaseProposalLockAsync(Guid proposalId, CancellationToken ct = default);
    Task SetCooldownAsync(string underlying, TimeSpan duration, CancellationToken ct = default);
    Task<bool> IsInCooldownAsync(string underlying, CancellationToken ct = default);
    Task SetLtpAsync(string securityId, decimal ltp, CancellationToken ct = default);
    Task<decimal?> GetLtpAsync(string securityId, CancellationToken ct = default);
    Task<decimal> AddDailyPnlAsync(DateOnly dateIst, decimal deltaInr, CancellationToken ct = default);
    Task<decimal> GetDailyPnlAsync(DateOnly dateIst, CancellationToken ct = default);
    Task<int> IncrementConsecutiveLossesAsync(DateOnly dateIst, CancellationToken ct = default);
    Task ResetConsecutiveLossesAsync(DateOnly dateIst, CancellationToken ct = default);
    Task<int> GetConsecutiveLossesAsync(DateOnly dateIst, CancellationToken ct = default);
    Task SetSystemHaltedAsync(bool halted, string? reason = null, CancellationToken ct = default);
    Task<(bool Halted, string? Reason)> GetSystemHaltedAsync(CancellationToken ct = default);
}

public interface IPreTradeRiskGate
{
    Task<RiskGateResult> ValidateAsync(TradeProposal proposal, int requestedLots, CancellationToken ct = default);
}

public interface IExecutionAdapter
{
    ExecutionMode Mode { get; }
    Task<OrderResult> PlaceOrderAsync(OrderRequest request, CancellationToken ct = default);
    Task<OrderResult> ModifyOrderAsync(string brokerOrderId, OrderType orderType, int quantity, decimal price, decimal triggerPrice, CancellationToken ct = default);
    Task<bool> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default);
    Task<OrderResult?> ReconcileOrderAsync(string correlationId, CancellationToken ct = default);
}

public interface IPositionMonitor
{
    IReadOnlyCollection<PositionState> OpenPositions { get; }
    DateTime? GetLastTickUtc(string securityId) => null;
    decimal? GetLastLtp(string securityId) => null;
    Task RegisterPositionAsync(PositionState position, CancellationToken ct = default);
    Task OnOptionTickAsync(Tick tick, CancellationToken ct = default);
    Task OnFuturesCandleCloseAsync(Candle closedCandle, decimal ema9, CancellationToken ct = default);
    Task OnOrderUpdateAsync(OrderUpdateEvent orderUpdate, CancellationToken ct = default);
    Task<bool> SquareOffAsync(Guid positionId, ExitReason reason, CancellationToken ct = default);
    Task<PositionProtectionUpdateResult> UpdateProtectionLevelsAsync(Guid positionId, decimal? stopLoss, decimal? target, CancellationToken ct = default);
    Task SquareOffAllAsync(ExitReason reason, CancellationToken ct = default);
    Task RehydrateAsync(CancellationToken ct = default);
}

public interface ITelegramHitlService
{
    Task<long?> SendTradeProposalAsync(TradeProposal proposal, decimal availableMargin, decimal dailyPnl, CancellationToken ct = default);
    Task SendAlertAsync(string message, CancellationToken ct = default);
    Task UpdateProposalMessageAsync(long messageId, string statusText, CancellationToken ct = default);
}

public interface IProposalOrchestrator
{
    Task HandleSignalAsync(SignalEvent signal, CancellationToken ct = default);
    Task HandleUserDecisionAsync(Guid proposalId, bool approved, bool halfQuantity, long fromChatId, CancellationToken ct = default);
}

public interface IKillSwitchService
{
    Task ExecuteKillSwitchAsync(string reason, CancellationToken ct = default);
    Task ResumeAsync(CancellationToken ct = default);
}

public sealed record ExecutionSettingsSnapshot(
    ExecutionMode ExecutionMode,
    bool AutoExecuteInPaperMode,
    bool AutoExecuteInLiveMode,
    bool AutoExecuteScannerSignals,
    bool NotifyTelegramOnAllSignals,
    DateTime UpdatedAtUtc);

public interface IExecutionSettingsService
{
    ExecutionSettingsSnapshot Current { get; }
    Task<ExecutionSettingsSnapshot> LoadAsync(CancellationToken ct = default);
    Task<ExecutionSettingsSnapshot> UpdateAsync(
        ExecutionMode? executionMode = null,
        bool? autoExecuteInPaperMode = null,
        bool? autoExecuteInLiveMode = null,
        bool? autoExecuteScannerSignals = null,
        bool? notifyTelegramOnAllSignals = null,
        CancellationToken ct = default);
}
