using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Strategies;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class VSqueezeStrategyTests
{
    [Theory]
    [InlineData(9, 20, false)]
    [InlineData(9, 35, true)]
    [InlineData(11, 15, true)]
    [InlineData(12, 0, false)]
    [InlineData(13, 30, true)]
    [InlineData(14, 45, true)]
    [InlineData(14, 50, false)]
    public void EntryWindowFilter_EnforcesActiveIstWindows(int hour, int minute, bool expected)
    {
        var filter = new EntryWindowFilter(new StrategyOptions());
        var utc = IstTime.ToUtc(new DateTime(2026, 12, 25, hour, minute, 0));
        Assert.Equal(expected, filter.IsEntryAllowed(utc, out _));
    }

    [Fact]
    public void VSqueezeStrategy_EmitsLongCeSignal_WhenAllGatesAlign()
    {
        var vix = Substitute.For<IVixProvider>();
        vix.CurrentVix.Returns(14.5m);
        vix.Vix5DaySlope.Returns(0.8m);

        var oiStore = Substitute.For<IOptionChainSnapshotStore>();
        oiStore.EvaluateOiUnwinding(Arg.Any<string>(), Arg.Any<decimal>(), TradeDirection.LongCE, 15, 1.5m)
            .Returns(new OiChangeEvaluation(true, -25000, 40000, -4.5m, 8.0m, "Call OI unwound"));

        var strategy = new VSqueezeOptionStrategy(
            Options.Create(new StrategyOptions()),
            vix,
            oiStore,
            NullLogger<VSqueezeOptionStrategy>.Instance);

        var candles = BuildSqueezeThenBreakoutSeries(bullish: true);
        var last = candles[^1];
        var vwap = 25010m;

        var signal = strategy.EvaluateCandleClose(last, candles, vwap);

        Assert.NotNull(signal);
        Assert.Equal(TradeDirection.LongCE, signal!.Direction);
        Assert.True(signal.Rvol >= 1.8m);
        Assert.True(signal.CandleClosePosition >= 0.70m);
        Assert.True(signal.SqueezeBarsCount >= 3);
    }

    [Fact]
    public void VSqueezeStrategy_BlocksTrade_WhenOiCatalystMissing()
    {
        var vix = Substitute.For<IVixProvider>();
        vix.CurrentVix.Returns(14.5m);
        vix.Vix5DaySlope.Returns(0.8m);

        var oiStore = Substitute.For<IOptionChainSnapshotStore>();
        oiStore.EvaluateOiUnwinding(Arg.Any<string>(), Arg.Any<decimal>(), Arg.Any<TradeDirection>(), 15, 1.5m)
            .Returns(new OiChangeEvaluation(false, 10000, 5000, 2m, 1m, "No OI unwinding"));

        var strategy = new VSqueezeOptionStrategy(
            Options.Create(new StrategyOptions()),
            vix,
            oiStore,
            NullLogger<VSqueezeOptionStrategy>.Instance);

        var candles = BuildSqueezeThenBreakoutSeries(bullish: true);
        var signal = strategy.EvaluateCandleClose(candles[^1], candles, 25010m);

        Assert.Null(signal);
    }

    private static List<Candle> BuildSqueezeThenBreakoutSeries(bool bullish)
    {
        var list = new List<Candle>();
        var baseIst = new DateTime(2026, 12, 25, 8, 0, 0);

        // First 18 bars: wide volatility swings to keep ATR/KC expanded.
        for (var i = 0; i < 18; i++)
        {
            var swing = (i % 2 == 0) ? 45m : -45m;
            var open = 25000m;
            var close = 25000m + swing;
            list.Add(new Candle("FUT", CandleTimeframe.FiveMinutes, open, Math.Max(open, close) + 20m, Math.Min(open, close) - 20m, close, 1000, IstTime.ToUtc(baseIst.AddMinutes(i * 5)), true));
        }

        // Next 12 bars: tight consolidation so BB(20,2) contracts inside KC(20, 1.5*ATR20).
        for (var i = 18; i < 30; i++)
        {
            list.Add(new Candle("FUT", CandleTimeframe.FiveMinutes, 25000m, 25002m, 24998m, 25000.5m, 1000, IstTime.ToUtc(baseIst.AddMinutes(i * 5)), true));
        }

        // Breakout bar at 10:30 IST (active morning window).
        var breakoutIst = new DateTime(2026, 12, 25, 10, 25, 0); // closes at 10:30 IST
        if (bullish)
        {
            list.Add(new Candle("FUT", CandleTimeframe.FiveMinutes, 25001m, 25090m, 24999m, 25088m, 2500, IstTime.ToUtc(breakoutIst), true));
        }
        else
        {
            list.Add(new Candle("FUT", CandleTimeframe.FiveMinutes, 24999m, 25001m, 24910m, 24912m, 2500, IstTime.ToUtc(breakoutIst), true));
        }

        return list;
    }
}
