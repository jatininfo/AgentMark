namespace TradingAgent.Domain.Enums;

public enum ExecutionMode
{
    Paper = 0,
    Live = 1
}

public enum AiApprovalMode
{
    Disabled = 0,
    Advisory = 1,
    BlockOnReject = 2,
    RequireApproval = 3
}

public enum AiAlignment
{
    Unknown = 0,
    Aligned = 1,
    Disagree = 2
}

public enum PortfolioType
{
    Virtual = 0,
    Real = 1
}

public enum PortfolioStatus
{
    Active = 0,
    Archived = 1
}

public enum PortfolioLedgerEntryType
{
    Deposit = 0,
    Withdrawal = 1,
    RealizedPnl = 2,
    TradeDebit = 3,
    TradeCredit = 4
}

public enum TradeDirection
{
    LongCE = 0,
    ShortPE = 1
}

public enum ProposalStatus
{
    Created = 0,
    Notified = 1,
    Approved = 2,
    Rejected = 3,
    Expired = 4,
    AbortedByRiskGate = 5,
    Executing = 6,
    Filled = 7,
    Failed = 8
}

public enum CandleTimeframe
{
    OneMinute = 1,
    FiveMinutes = 5,
    Daily = 1440
}

public enum OrderSide
{
    Buy = 0,
    Sell = 1
}

public enum OrderType
{
    Market = 0,
    Limit = 1,
    StopLoss = 2,
    StopLossMarket = 3
}

public enum BrokerOrderStatus
{
    Pending = 0,
    Transit = 1,
    Traded = 2,
    PartTraded = 3,
    Cancelled = 4,
    Rejected = 5,
    Expired = 6,
    Unknown = 7
}

public enum ExitReason
{
    None = 0,
    StructuralStopLoss = 1,
    HardPremiumStopLoss = 2,
    AdaptiveTimeStop = 3,
    TargetOnePartial = 4,
    RunnerEmaTrail = 5,
    BreakevenStop = 6,
    EndOfDaySquareOff = 7,
    ManualKillSwitch = 8,
    DailyDrawdownBreaker = 9
}

public enum StrikeRegime
{
    ExpiryRisk = 1,
    VixDecay = 2,
    ExplosiveExpansion = 3,
    StandardBreakout = 4
}

public enum OptionType
{
    Call = 0,
    Put = 1
}

public enum DhanExchangeSegment : byte
{
    IdxI = 0,
    NseEq = 1,
    NseFno = 2,
    NseCurrency = 3,
    BseEq = 4,
    McxComm = 5,
    BseCurrency = 7,
    BseFno = 8
}

public static class DhanExchangeSegmentExtensions
{
    public static string ToApiString(this DhanExchangeSegment segment) => segment switch
    {
        DhanExchangeSegment.IdxI => "IDX_I",
        DhanExchangeSegment.NseEq => "NSE_EQ",
        DhanExchangeSegment.NseFno => "NSE_FNO",
        DhanExchangeSegment.NseCurrency => "NSE_CURRENCY",
        DhanExchangeSegment.BseEq => "BSE_EQ",
        DhanExchangeSegment.McxComm => "MCX_COMM",
        DhanExchangeSegment.BseCurrency => "BSE_CURRENCY",
        DhanExchangeSegment.BseFno => "BSE_FNO",
        _ => throw new ArgumentOutOfRangeException(nameof(segment), segment, "Unsupported Dhan exchange segment")
    };

    public static DhanExchangeSegment ParseApiSegment(string value) => value.Trim().ToUpperInvariant() switch
    {
        "IDX_I" => DhanExchangeSegment.IdxI,
        "NSE_EQ" => DhanExchangeSegment.NseEq,
        "NSE_FNO" => DhanExchangeSegment.NseFno,
        "NSE_CURRENCY" => DhanExchangeSegment.NseCurrency,
        "BSE_EQ" => DhanExchangeSegment.BseEq,
        "MCX_COMM" => DhanExchangeSegment.McxComm,
        "BSE_CURRENCY" => DhanExchangeSegment.BseCurrency,
        "BSE_FNO" => DhanExchangeSegment.BseFno,
        _ => throw new ArgumentException($"Unknown Dhan exchange segment: {value}", nameof(value))
    };
}
