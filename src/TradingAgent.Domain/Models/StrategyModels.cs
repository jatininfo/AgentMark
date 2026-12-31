using TradingAgent.Domain.Enums;

namespace TradingAgent.Domain.Models;

public sealed record SignalEvent(
    Guid SignalId,
    string StrategyName,
    string Underlying,
    string FuturesSecurityId,
    TradeDirection Direction,
    decimal FuturesPrice,
    decimal StructuralSlFutures,
    decimal SessionVwap,
    decimal Ema20,
    decimal Ema9,
    decimal SqueezeBoundary,
    int SqueezeBarsCount,
    decimal CandleClosePosition,
    decimal Rvol,
    decimal Atr5m,
    decimal IndiaVix,
    decimal Vix5DaySlope,
    string OiCatalystReason,
    DateTime GeneratedAtUtc);

public sealed record SelectedContract(
    string SecurityId,
    string TradingSymbol,
    string Underlying,
    DateOnly ExpiryDate,
    int TradingDaysToExpiry,
    decimal StrikePrice,
    TradeDirection Direction,
    bool UseNextWeeklyExpiry,
    StrikeRegime Regime,
    decimal Ltp,
    decimal Delta,
    decimal Gamma,
    decimal Theta,
    decimal Vega,
    decimal ImpliedVolatility,
    long OpenInterest,
    decimal BidAskSpreadPct,
    int LotSize,
    decimal EfficiencyScore,
    int RecommendedLots,
    int TimeStopMinutes,
    decimal TimeStopTargetPct,
    decimal HardSlPct,
    decimal TargetOneRrRatio,
    string SelectionReason);

public sealed record AiEnrichmentResult(
    bool ApprovedForNotification,
    int ConfidenceScore,
    IReadOnlyList<string> SummaryRationale,
    bool UsedFallback,
    string? FallbackReason = null,
    bool ApprovedForExecution = true,
    AiAlignment Alignment = AiAlignment.Unknown);

public sealed record AiGateDecision(
    bool Allowed,
    AiApprovalMode Mode,
    int RawScore,
    decimal CalibratedScore,
    int MinimumScore,
    bool AiApproved,
    bool UsedFallback,
    AiAlignment Alignment,
    bool Disagreement,
    int HistoricalSampleCount,
    string Reason);

public sealed record TradeProposal(
    Guid ProposalId,
    Guid SignalId,
    string Underlying,
    TradeDirection Direction,
    SelectedContract Contract,
    int Quantity,
    int Lots,
    decimal EntryPrice,
    decimal HardSlPrice,
    decimal Target1Price,
    decimal StructuralSlFutures,
    decimal MaxRiskInr,
    int AiConfidenceScore,
    IReadOnlyList<string> AiRationale,
    ProposalStatus Status,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? DecidedAtUtc = null,
    string? DecisionNotes = null,
    long? TelegramMessageId = null,
    Guid? PortfolioId = null,
    AiApprovalMode AiApprovalMode = AiApprovalMode.Disabled,
    decimal AiCalibratedScore = 0m,
    int AiMinimumScore = 0,
    bool AiApprovedForExecution = true,
    bool AiUsedFallback = false,
    AiAlignment AiAlignment = AiAlignment.Unknown,
    bool AiDisagreement = false,
    int AiHistoricalSampleCount = 0,
    string? AiGateReason = null,
    bool AiGateAllowed = true);

public sealed record OrderRequest(
    string CorrelationId,
    string SecurityId,
    string TradingSymbol,
    DhanExchangeSegment ExchangeSegment,
    OrderSide Side,
    OrderType OrderType,
    int Quantity,
    decimal Price,
    decimal TriggerPrice = 0m,
    string ProductType = "INTRADAY",
    string Validity = "DAY");

public sealed record OrderResult(
    bool Succeeded,
    string CorrelationId,
    string? BrokerOrderId,
    BrokerOrderStatus Status,
    decimal? AverageFillPrice,
    int FilledQuantity,
    string? ErrorMessage = null,
    bool RequiresReconciliation = false);

public sealed record OrderUpdateEvent(
    string BrokerOrderId,
    string? CorrelationId,
    string SecurityId,
    OrderSide Side,
    BrokerOrderStatus Status,
    decimal AverageTradedPrice,
    int FilledQuantity,
    int RemainingQuantity,
    string? RejectionReason,
    DateTime UpdatedAtUtc);

public sealed record FundLimitSnapshot(
    decimal AvailableBalance,
    decimal UtilizedMargin,
    decimal CollateralAmount,
    decimal WithdrawableBalance,
    DateTime CapturedAtUtc);

public sealed record BrokerPosition(
    string SecurityId,
    string TradingSymbol,
    string ExchangeSegment,
    int NetQuantity,
    decimal BuyAveragePrice,
    decimal SellAveragePrice,
    decimal RealizedProfit,
    decimal UnrealizedProfit);

public sealed record PositionState(
    Guid PositionId,
    Guid ProposalId,
    string Underlying,
    string FuturesSecurityId,
    string OptionSecurityId,
    string TradingSymbol,
    TradeDirection Direction,
    decimal EntryPrice,
    int InitialQuantity,
    int RemainingQuantity,
    int LotSize,
    decimal StructuralSlFutures,
    decimal SessionVwapAtEntry,
    decimal HardSlPrice,
    decimal Target1Price,
    decimal HardSlPct,
    int TimeStopMinutes,
    decimal TimeStopTargetPct,
    DateTime OpenedAtUtc,
    string? BrokerHardSlOrderId,
    bool IsTarget1Hit,
    bool IsBreakevenMoved,
    bool IsClosed,
    decimal RealizedPnlInr = 0m,
    decimal? ExitPrice = null,
    ExitReason ExitReason = ExitReason.None,
    DateTime? ClosedAtUtc = null,
    string StrategyName = "VSqueezeOptionStrategy",
    string ExecutionMode = "PAPER",
    decimal MaxFavorableExcursionPct = 0m,
    decimal MaxAdverseExcursionPct = 0m,
    decimal MaxRiskInr = 0m,
    Guid? PortfolioId = null,
    int BrokerExitFilledQuantity = 0);

public sealed record RiskGateResult(
    bool Allowed,
    string Reason,
    decimal? CurrentLtp = null,
    decimal? SlippagePct = null);

public sealed record DailyRiskState(
    DateOnly TradingDateIst,
    decimal RealizedPnlInr,
    decimal UnrealizedPnlInr,
    int ConsecutiveLosses,
    bool IsSystemHalted,
    string? HaltReason)
{
    public decimal TotalPnlInr => RealizedPnlInr + UnrealizedPnlInr;
}

public sealed record OrderAuditRecord(
    Guid AuditId,
    Guid ProposalId,
    string CorrelationId,
    string? BrokerOrderId,
    string SecurityId,
    string TradingSymbol,
    OrderSide Side,
    OrderType OrderType,
    int Quantity,
    decimal RequestedPrice,
    decimal TriggerPrice,
    decimal? FillPrice,
    BrokerOrderStatus Status,
    string ExecutionMode,
    string? ErrorMessage,
    DateTime CreatedAtUtc,
    Guid? PortfolioId = null);

public sealed record StrategySignalLogRecord(
    Guid LogId,
    Guid SignalId,
    string StrategyName,
    string Underlying,
    TradeDirection Direction,
    decimal FuturesPrice,
    decimal Rvol,
    decimal Vix,
    decimal Vix5DaySlope,
    bool PassedFilters,
    string OutcomeReason,
    DateTime RecordedAtUtc,
    string GateStage = "SIGNAL",
    string ExecutionMode = "PAPER",
    decimal SessionVwap = 0m,
    decimal Ema20 = 0m,
    int SqueezeBarsCount = 0,
    decimal CandleClosePosition = 0m,
    decimal Atr5m = 0m,
    Guid? ProposalId = null,
    decimal ExecutePrice = 0m,
    decimal StopLossPrice = 0m,
    decimal TargetPrice = 0m,
    decimal RiskRewardRatio = 0m);

public sealed record StrategyEvaluationResult(
    SignalEvent? Signal,
    StrategySignalLogRecord? AuditLog);

public sealed record SystemStatusSnapshot(
    ExecutionMode ExecutionMode,
    bool IsSystemHalted,
    string? HaltReason,
    bool MarketFeedConnected,
    bool OrderFeedConnected,
    int ActivePositionsCount,
    decimal DailyRealizedPnlInr,
    decimal DailyUnrealizedPnlInr,
    int ConsecutiveLosses,
    decimal IndiaVix,
    decimal Vix5DaySlope,
    string VixRegimeLabel,
    DateTime GeneratedAtUtc);
