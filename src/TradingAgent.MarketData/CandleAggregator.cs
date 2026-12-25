using System.Collections.Concurrent;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.MarketData;

/// <summary>
/// Aggregates ticks into 1-minute and 5-minute OHLCV candles with daily 09:15 IST Session VWAP reset.
/// Converts cumulative Dhan day volume into per-candle delta volume automatically.
/// </summary>
public sealed class CandleAggregator
{
    private sealed class SymbolState
    {
        public RingBuffer<Candle> OneMinHistory { get; } = new(500);
        public RingBuffer<Candle> FiveMinHistory { get; } = new(500);
        public CandleBuilder? ActiveOneMin;
        public CandleBuilder? ActiveFiveMin;
        public long? LastCumulativeVolume;
        public DateOnly? CurrentSessionDateIst;
        public decimal CumulativePriceVolume;
        public long CumulativeVwapVolume;
        public decimal SessionVwap;
        public readonly object Sync = new();
    }

    private sealed class CandleBuilder
    {
        public required DateTime OpenTimeUtc { get; init; }
        public required CandleTimeframe Timeframe { get; init; }
        public required string SecurityId { get; init; }
        public decimal Open { get; set; }
        public decimal High { get; set; }
        public decimal Low { get; set; }
        public decimal Close { get; set; }
        public long Volume { get; set; }

        public Candle Build(bool isClosed) =>
            new(SecurityId, Timeframe, Open, High, Low, Close, Volume, OpenTimeUtc, isClosed);
    }

    private readonly ConcurrentDictionary<string, SymbolState> _states = new(StringComparer.Ordinal);

    public IReadOnlyList<Candle> OnTick(Tick tick)
    {
        if (tick.Ltp <= 0m) return [];

        var state = _states.GetOrAdd(tick.SecurityId, _ => new SymbolState());
        var closed = new List<Candle>(2);

        lock (state.Sync)
        {
            var tickDateIst = IstTime.TodayIst(tick.LastTradedTimeUtc);

            // Reset session VWAP and cumulative day volume tracker at start of each IST trading session.
            if (state.CurrentSessionDateIst != tickDateIst)
            {
                if (state.CurrentSessionDateIst is not null)
                {
                    FlushActive(state, closed);
                }
                state.CurrentSessionDateIst = tickDateIst;
                state.CumulativePriceVolume = 0m;
                state.CumulativeVwapVolume = 0L;
                state.SessionVwap = tick.Ltp;
                state.LastCumulativeVolume = null;
            }

            long deltaVolume = 0;
            if (tick.Volume > 0)
            {
                if (state.LastCumulativeVolume.HasValue)
                {
                    deltaVolume = tick.Volume >= state.LastCumulativeVolume.Value
                        ? tick.Volume - state.LastCumulativeVolume.Value
                        : tick.Volume;
                }
                state.LastCumulativeVolume = tick.Volume;
            }

            // Update Session VWAP only for regular market hours (>= 09:15 IST).
            var istTimeOfDay = IstTime.TimeOfDayIst(tick.LastTradedTimeUtc);
            if (istTimeOfDay >= new TimeOnly(9, 15, 0) && deltaVolume > 0)
            {
                state.CumulativePriceVolume += tick.Ltp * deltaVolume;
                state.CumulativeVwapVolume += deltaVolume;
                state.SessionVwap = state.CumulativeVwapVolume > 0
                    ? state.CumulativePriceVolume / state.CumulativeVwapVolume
                    : tick.Ltp;
            }
            else if (state.CumulativeVwapVolume == 0)
            {
                state.SessionVwap = tick.Ltp;
            }

            var oneMinBucket = TruncateToBucketUtc(tick.LastTradedTimeUtc, 1);
            var fiveMinBucket = TruncateToBucketUtc(tick.LastTradedTimeUtc, 5);

            var c1 = UpdateBuilder(ref state.ActiveOneMin, state.OneMinHistory, tick.SecurityId, CandleTimeframe.OneMinute, oneMinBucket, tick.Ltp, deltaVolume);
            if (c1 is not null) closed.Add(c1);

            var c5 = UpdateBuilder(ref state.ActiveFiveMin, state.FiveMinHistory, tick.SecurityId, CandleTimeframe.FiveMinutes, fiveMinBucket, tick.Ltp, deltaVolume);
            if (c5 is not null) closed.Add(c5);
        }

        return closed;
    }

    public void WarmUpFiveMinuteCandles(string securityId, IEnumerable<Candle> historicalCandles)
    {
        var state = _states.GetOrAdd(securityId, _ => new SymbolState());
        lock (state.Sync)
        {
            var ordered = historicalCandles
                .Where(c => c.Timeframe == CandleTimeframe.FiveMinutes)
                .OrderBy(c => c.OpenTimeUtc)
                .ToList();

            if (ordered.Count == 0) return;

            state.FiveMinHistory.Clear();
            DateOnly? sessionDate = null;
            decimal cumPv = 0m;
            long cumVol = 0L;

            foreach (var c in ordered)
            {
                state.FiveMinHistory.Add(c with { IsClosed = true });

                var d = IstTime.TodayIst(c.OpenTimeUtc);
                if (sessionDate != d)
                {
                    sessionDate = d;
                    cumPv = 0m;
                    cumVol = 0L;
                }

                var typicalPrice = (c.High + c.Low + c.Close) / 3m;
                if (c.Volume > 0)
                {
                    cumPv += typicalPrice * c.Volume;
                    cumVol += c.Volume;
                }
            }

            state.CurrentSessionDateIst = sessionDate;
            state.CumulativePriceVolume = cumPv;
            state.CumulativeVwapVolume = cumVol;
            state.SessionVwap = cumVol > 0 ? cumPv / cumVol : ordered[^1].Close;
        }
    }

    public IReadOnlyList<Candle> GetHistory(string securityId, CandleTimeframe timeframe)
    {
        if (!_states.TryGetValue(securityId, out var state)) return [];
        return timeframe == CandleTimeframe.OneMinute
            ? state.OneMinHistory.Snapshot()
            : state.FiveMinHistory.Snapshot();
    }

    public decimal GetSessionVwap(string securityId)
    {
        if (!_states.TryGetValue(securityId, out var state)) return 0m;
        lock (state.Sync) return state.SessionVwap;
    }

    private static Candle? UpdateBuilder(
        ref CandleBuilder? active,
        RingBuffer<Candle> history,
        string securityId,
        CandleTimeframe timeframe,
        DateTime bucketOpenUtc,
        decimal price,
        long deltaVolume)
    {
        Candle? closedCandle = null;

        if (active is not null && active.OpenTimeUtc < bucketOpenUtc)
        {
            closedCandle = active.Build(isClosed: true);
            history.Add(closedCandle);
            active = null;
        }

        if (active is null)
        {
            active = new CandleBuilder
            {
                OpenTimeUtc = bucketOpenUtc,
                Timeframe = timeframe,
                SecurityId = securityId,
                Open = price,
                High = price,
                Low = price,
                Close = price,
                Volume = deltaVolume
            };
        }
        else
        {
            if (price > active.High) active.High = price;
            if (price < active.Low) active.Low = price;
            active.Close = price;
            active.Volume += deltaVolume;
        }

        return closedCandle;
    }

    private static void FlushActive(SymbolState state, List<Candle> closed)
    {
        if (state.ActiveOneMin is not null)
        {
            var c1 = state.ActiveOneMin.Build(true);
            state.OneMinHistory.Add(c1);
            closed.Add(c1);
            state.ActiveOneMin = null;
        }

        if (state.ActiveFiveMin is not null)
        {
            var c5 = state.ActiveFiveMin.Build(true);
            state.FiveMinHistory.Add(c5);
            closed.Add(c5);
            state.ActiveFiveMin = null;
        }
    }

    public static DateTime TruncateToBucketUtc(DateTime utcTime, int intervalMinutes)
    {
        var normalized = utcTime.Kind == DateTimeKind.Utc
            ? utcTime
            : DateTime.SpecifyKind(utcTime, DateTimeKind.Utc);
        var ticksPerBucket = TimeSpan.FromMinutes(intervalMinutes).Ticks;
        return new DateTime((normalized.Ticks / ticksPerBucket) * ticksPerBucket, DateTimeKind.Utc);
    }
}
