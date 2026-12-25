using TradingAgent.Domain.Enums;

namespace TradingAgent.Domain.Models;

public sealed record Tick(
    string SecurityId,
    decimal Ltp,
    long Volume,
    DateTime LastTradedTimeUtc,
    decimal Bid,
    decimal Ask,
    long OpenInterest = 0,
    DhanExchangeSegment ExchangeSegment = DhanExchangeSegment.NseFno);

public sealed record Candle(
    string SecurityId,
    CandleTimeframe Timeframe,
    decimal Open,
    decimal High,
    decimal Low,
    decimal Close,
    long Volume,
    DateTime OpenTimeUtc,
    bool IsClosed);

public sealed record ScripInstrument(
    string SecurityId,
    string Exchange,
    string Segment,
    string InstrumentName,
    string SymbolName,
    string TradingSymbol,
    string UnderlyingSymbol,
    DateOnly? ExpiryDate,
    decimal? StrikePrice,
    OptionType? OptionType,
    int LotSize,
    decimal TickSize)
{
    public bool IsFuture => InstrumentName.Equals("FUTIDX", StringComparison.OrdinalIgnoreCase)
                            || InstrumentName.Equals("FUTSTK", StringComparison.OrdinalIgnoreCase);

    public bool IsOption => InstrumentName.Equals("OPTIDX", StringComparison.OrdinalIgnoreCase)
                            || InstrumentName.Equals("OPTSTK", StringComparison.OrdinalIgnoreCase);
}

public sealed record OptionGreeks(
    decimal Delta,
    decimal Theta,
    decimal Gamma,
    decimal Vega);

public sealed record OptionStrikeData(
    string SecurityId,
    decimal StrikePrice,
    OptionType OptionType,
    decimal LastPrice,
    decimal AveragePrice,
    decimal ImpliedVolatility,
    long OpenInterest,
    long PreviousOpenInterest,
    long Volume,
    decimal TopBidPrice,
    int TopBidQuantity,
    decimal TopAskPrice,
    int TopAskQuantity,
    decimal PreviousClosePrice,
    OptionGreeks? Greeks)
{
    public decimal BidAskSpreadPct => LastPrice > 0m ? (TopAskPrice - TopBidPrice) / LastPrice : decimal.MaxValue;
}

public sealed record OptionChainSnapshot(
    string Underlying,
    string UnderlyingSecurityId,
    string UnderlyingSegment,
    DateOnly ExpiryDate,
    decimal UnderlyingLastPrice,
    DateTime CapturedAtUtc,
    IReadOnlyList<OptionStrikeData> Strikes)
{
    public OptionStrikeData? FindStrike(decimal strikePrice, OptionType optionType) =>
        Strikes.FirstOrDefault(s => s.StrikePrice == strikePrice && s.OptionType == optionType);

    public decimal GetAtmStrike()
    {
        if (Strikes.Count == 0) return 0m;
        return Strikes
            .Select(s => s.StrikePrice)
            .Distinct()
            .OrderBy(k => Math.Abs(k - UnderlyingLastPrice))
            .First();
    }
}

public sealed record OiChangeEvaluation(
    bool IsCatalystPresent,
    long CallOiChange15m,
    long PutOiChange15m,
    decimal? CallOiChangePct15m,
    decimal? PutOiChangePct15m,
    string Reason);

public sealed record MarketContextSnapshot(
    decimal NiftySpotChangePct,
    decimal BankNiftySpotChangePct,
    decimal FuturesPrice,
    decimal SessionVwap,
    decimal IndiaVix,
    decimal Vix5DaySlope,
    DateTime CapturedAtUtc);

public sealed record NewsHeadline(
    string Source,
    string Title,
    DateTime PublishedAtUtc,
    string? Url = null);
