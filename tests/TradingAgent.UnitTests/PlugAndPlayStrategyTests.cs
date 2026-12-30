using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Strategies;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class PlugAndPlayStrategyTests
{
    [Fact]
    public void StrategyRegistry_DiscoversAndTogglesPlugAndPlayStrategiesWithPersistence()
    {
        var s1 = new VwapMomentumStrategy(
            Options.Create(new StrategyOptions()),
            Substitute.For<IVixProvider>(),
            NullLogger<VwapMomentumStrategy>.Instance);
        var s2 = new OpeningRangeBreakoutStrategy(
            Options.Create(new StrategyOptions()),
            Substitute.For<IVixProvider>(),
            NullLogger<OpeningRangeBreakoutStrategy>.Instance);

        string? persisted = "{\"VWAP_MOMENTUM\":true,\"ORB_5M_BREAKOUT\":false}";
        var registry = new StrategyRegistry(
            [s1, s2],
            NullLogger<StrategyRegistry>.Instance,
            _ => Task.FromResult<string?>(persisted),
            (json, _) =>
            {
                persisted = json;
                return Task.CompletedTask;
            });

        Assert.Equal(2, registry.GetStrategies().Count);
        Assert.True(registry.IsEnabled("VWAP_MOMENTUM"));
        Assert.False(registry.IsEnabled("ORB_5M_BREAKOUT"));
        Assert.Single(registry.GetEnabledStrategies());

        var toggled = registry.SetEnabled("ORB_5M_BREAKOUT", true);
        Assert.True(toggled.Enabled);
        Assert.Equal(2, registry.GetEnabledStrategies().Count);
        Assert.Contains("\"ORB_5M_BREAKOUT\":true", persisted);

        var now = DateTime.UtcNow;
        registry.RecordEvaluation("ORB_5M_BREAKOUT", now, true, "Signal: LongCE");
        var updated = registry.GetStrategy("ORB_5M_BREAKOUT");
        Assert.NotNull(updated);
        Assert.Equal(1, updated!.SignalsGeneratedToday);
        Assert.Equal("Signal: LongCE", updated.LastOutcomeReason);
    }

    [Fact]
    public void VwapMomentumStrategy_GeneratesSignalOnBullishVwapEmaBreakout()
    {
        var vix = Substitute.For<IVixProvider>();
        vix.CurrentVix.Returns(13.5m);
        vix.Vix5DaySlope.Returns(-0.02m);

        var strategy = new VwapMomentumStrategy(
            Options.Create(new StrategyOptions { MorningWindowStartIst = new TimeOnly(9, 15), MorningWindowEndIst = new TimeOnly(15, 15) }),
            vix,
            NullLogger<VwapMomentumStrategy>.Instance);

        // 25 closed 5m candles from 09:20 to 11:20 IST (03:50 to 05:50 UTC) trending up with final high-RVOL breakout
        var startUtc = new DateTime(2026, 12, 30, 3, 50, 0, DateTimeKind.Utc);
        var candles = new List<Candle>();
        for (int i = 0; i < 24; i++)
        {
            var t = startUtc.AddMinutes(i * 5);
            var close = 24000m + i * 2m;
            candles.Add(new Candle("13", CandleTimeframe.FiveMinutes, close - 2m, close + 2m, close - 3m, close, 1000L, t, true));
        }
        var lastStart = startUtc.AddMinutes(24 * 5);
        var breakout = new Candle("13", CandleTimeframe.FiveMinutes, 24048m, 24075m, 24046m, 24072m, 2500L, lastStart, true);
        candles.Add(breakout);

        var eval = strategy.EvaluateWithDiagnostics(breakout, candles, 24030m);
        Assert.NotNull(eval.Signal);
        Assert.Equal("VWAP_MOMENTUM", eval.Signal!.StrategyName);
        Assert.Equal(TradeDirection.LongCE, eval.Signal.Direction);
    }
}
