using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.MarketData;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class CandleAggregatorAndOiTests
{
    [Fact]
    public void CandleAggregator_ComputesDeltaVolumeAndResetsVwapOnNewSession()
    {
        var agg = new CandleAggregator();
        var t1 = IstTime.ToUtc(new DateTime(2026, 12, 24, 9, 16, 0));
        var t2 = IstTime.ToUtc(new DateTime(2026, 12, 24, 9, 17, 0));
        var t3 = IstTime.ToUtc(new DateTime(2026, 12, 24, 9, 21, 0));
        var nextDay = IstTime.ToUtc(new DateTime(2026, 12, 25, 9, 16, 0));

        agg.OnTick(new Tick("FUT1", 25000m, 1000, t1, 0, 0));
        var c1 = agg.OnTick(new Tick("FUT1", 25020m, 1500, t2, 0, 0)); // delta = 500
        Assert.Contains(c1, c => c.Timeframe == CandleTimeframe.OneMinute);

        var c5 = agg.OnTick(new Tick("FUT1", 25050m, 2000, t3, 0, 0)); // delta = 500, closes 09:15 5m candle
        var fiveMin = Assert.Single(c5, c => c.Timeframe == CandleTimeframe.FiveMinutes);
        Assert.Equal(25000m, fiveMin.Open);
        Assert.Equal(25020m, fiveMin.High);
        Assert.Equal(500, fiveMin.Volume);
        Assert.True(agg.GetSessionVwap("FUT1") > 25000m);

        agg.OnTick(new Tick("FUT1", 25500m, 300, nextDay, 0, 0));
        Assert.Equal(25500m, agg.GetSessionVwap("FUT1"));
    }

    [Fact]
    public void OptionChainSnapshotStore_DetectsLongCeCallOiUnwinding()
    {
        var store = new OptionChainSnapshotStore(SystemClock.Instance);
        var expiry = new DateOnly(2026, 12, 31);
        var t0 = new DateTime(2026, 12, 25, 4, 30, 0, DateTimeKind.Utc);
        var t15 = t0.AddMinutes(15);

        store.RecordSnapshot(BuildChain("NIFTY", expiry, t0, 25800m, ceOiAtm: 500_000, ceOiOtm: 400_000, peOiAtm: 450_000, peOiOtm: 350_000));
        store.RecordSnapshot(BuildChain("NIFTY", expiry, t15, 25805m, ceOiAtm: 460_000, ceOiOtm: 390_000, peOiAtm: 480_000, peOiOtm: 360_000));

        var eval = store.EvaluateOiUnwinding("NIFTY", 25805m, TradeDirection.LongCE, 15, 1.5m);
        Assert.True(eval.IsCatalystPresent);
        Assert.True(eval.CallOiChange15m < 0);
    }

    [Fact]
    public void OptionChainSnapshotStore_DetectsShortPeCallDominance()
    {
        var store = new OptionChainSnapshotStore(SystemClock.Instance);
        var expiry = new DateOnly(2026, 12, 31);
        var t0 = new DateTime(2026, 12, 25, 4, 30, 0, DateTimeKind.Utc);
        var t15 = t0.AddMinutes(15);

        store.RecordSnapshot(BuildChain("NIFTY", expiry, t0, 25800m, ceOiAtm: 500_000, ceOiOtm: 400_000, peOiAtm: 450_000, peOiOtm: 350_000));
        store.RecordSnapshot(BuildChain("NIFTY", expiry, t15, 25795m, ceOiAtm: 590_000, ceOiOtm: 400_000, peOiAtm: 470_000, peOiOtm: 350_000));

        var eval = store.EvaluateOiUnwinding("NIFTY", 25795m, TradeDirection.ShortPE, 15, 1.5m);
        Assert.True(eval.IsCatalystPresent);
        Assert.True(eval.CallOiChange15m >= eval.PutOiChange15m * 1.5m);
    }

    private static OptionChainSnapshot BuildChain(
        string underlying, DateOnly expiry, DateTime ts, decimal spot,
        long ceOiAtm, long ceOiOtm, long peOiAtm, long peOiOtm)
    {
        var strikes = new List<OptionStrikeData>
        {
            new("1", 25750m, OptionType.Call, 180, 180, 13, 300_000, 300_000, 1000, 179.5m, 100, 180.5m, 100, 170, new OptionGreeks(0.62m, -12m, 0.0011m, 10m)),
            new("2", 25750m, OptionType.Put, 110, 110, 13, peOiOtm, peOiOtm, 1000, 109.5m, 100, 110.5m, 100, 115, new OptionGreeks(-0.38m, -11m, 0.0011m, 10m)),
            new("3", 25800m, OptionType.Call, 140, 140, 13, ceOiAtm, ceOiAtm, 1000, 139.8m, 100, 140.2m, 100, 135, new OptionGreeks(0.52m, -14m, 0.0012m, 12m)),
            new("4", 25800m, OptionType.Put, 130, 130, 13, peOiAtm, peOiAtm, 1000, 129.8m, 100, 130.2m, 100, 132, new OptionGreeks(-0.48m, -13m, 0.0012m, 12m)),
            new("5", 25850m, OptionType.Call, 105, 105, 13, ceOiOtm, ceOiOtm, 1000, 104.8m, 100, 105.2m, 100, 100, new OptionGreeks(0.41m, -13m, 0.0011m, 11m)),
            new("6", 25850m, OptionType.Put, 165, 165, 13, 350_000, 350_000, 1000, 164.8m, 100, 165.2m, 100, 160, new OptionGreeks(-0.59m, -12m, 0.0011m, 11m))
        };
        return new OptionChainSnapshot(underlying, "13", "IDX_I", expiry, spot, ts, strikes);
    }
}
