using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Execution;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class DynamicStrikeSelectorAndSizingTests
{
    [Fact]
    public void DynamicStrikeSelector_PicksNextWeekly_WhenExpiryDteLessThanTwo()
    {
        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.GetLotSize("NIFTY", 65).Returns(65);
        var sizing = new PositionSizingService(Options.Create(new RiskOptions()), Options.Create(new StrategyOptions()));
        var selector = new DynamicStrikeSelector(Options.Create(new StrategyOptions()), Options.Create(new TradingOptions()), sizing, scripMaster, NullLogger<DynamicStrikeSelector>.Instance);

        var today = new DateOnly(2026, 12, 24);
        var currentExpiry = new DateOnly(2026, 12, 25); // DTE = 1
        var nextExpiry = new DateOnly(2027, 1, 1);

        var signal = CreateSignal(TradeDirection.LongCE, rvol: 2.0m, vixSlope: 0.5m);
        var currentChain = CreateChain(currentExpiry, 25800m, [new StrikeSeed("C1", 25750m, OptionType.Call, 120m, 0.61m, 0.0012m, -18m, 10m, 200_000, 119.8m, 120.2m)]);
        var nextChain = CreateChain(nextExpiry, 25800m, [new StrikeSeed("N1", 25750m, OptionType.Call, 210m, 0.60m, 0.0010m, -10m, 14m, 180_000, 209.7m, 210.3m)]);

        var selected = selector.SelectContract(signal, currentChain, nextChain, today);

        Assert.NotNull(selected);
        Assert.Equal(StrikeRegime.ExpiryRisk, selected!.Regime);
        Assert.True(selected.UseNextWeeklyExpiry);
        Assert.Equal("N1", selected.SecurityId);
        Assert.Equal(15, selected.TimeStopMinutes);
        Assert.Equal(0.15m, selected.HardSlPct);
    }

    [Fact]
    public void DynamicStrikeSelector_PicksVixDecayItm_WhenVixSlopeNegative()
    {
        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.GetLotSize("NIFTY", 65).Returns(65);
        var sizing = new PositionSizingService(Options.Create(new RiskOptions()), Options.Create(new StrategyOptions()));
        var selector = new DynamicStrikeSelector(Options.Create(new StrategyOptions()), Options.Create(new TradingOptions()), sizing, scripMaster, NullLogger<DynamicStrikeSelector>.Instance);

        var today = new DateOnly(2026, 12, 21);
        var expiry = new DateOnly(2026, 12, 28); // DTE = 5

        var signal = CreateSignal(TradeDirection.ShortPE, rvol: 2.3m, vixSlope: -1.35m);
        var chain = CreateChain(expiry, 25800m,
        [
            new StrikeSeed("ATM", 25800m, OptionType.Put, 140m, -0.50m, 0.0011m, -12m, 12m, 300_000, 139.8m, 140.2m),
            new StrikeSeed("ITM", 25900m, OptionType.Put, 182.5m, -0.64m, 0.0011m, -11m, 10m, 250_000, 182.2m, 182.8m)
        ]);

        var selected = selector.SelectContract(signal, chain, null, today);

        Assert.NotNull(selected);
        Assert.Equal(StrikeRegime.VixDecay, selected!.Regime);
        Assert.Equal("ITM", selected.SecurityId);
        Assert.Equal(1.25m, selected.TargetOneRrRatio);
    }

    [Fact]
    public void DynamicStrikeSelector_FiltersIlliquidAndWideSpreadStrikes()
    {
        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.GetLotSize("NIFTY", 65).Returns(65);
        var sizing = new PositionSizingService(Options.Create(new RiskOptions()), Options.Create(new StrategyOptions()));
        var selector = new DynamicStrikeSelector(Options.Create(new StrategyOptions()), Options.Create(new TradingOptions()), sizing, scripMaster, NullLogger<DynamicStrikeSelector>.Instance);

        var today = new DateOnly(2026, 12, 21);
        var expiry = new DateOnly(2026, 12, 28);
        var signal = CreateSignal(TradeDirection.LongCE, rvol: 2.5m, vixSlope: 0.4m);
        var chain = CreateChain(expiry, 25800m,
        [
            new StrikeSeed("LOW_OI", 25800m, OptionType.Call, 140m, 0.51m, 0.0012m, -10m, 10m, 20_000, 139.9m, 140.1m),
            new StrikeSeed("WIDE", 25800m, OptionType.Call, 140m, 0.51m, 0.0012m, -10m, 10m, 200_000, 138.0m, 141.0m)
        ]);

        var selected = selector.SelectContract(signal, chain, null, today);
        Assert.Null(selected);
    }

    [Fact]
    public void PositionSizingService_HalvesLotsOnHighVix()
    {
        var sizing = new PositionSizingService(
            Options.Create(new RiskOptions { CapitalInr = 500_000m, MaxRiskPerTradePct = 0.015m }),
            Options.Create(new StrategyOptions()));

        // Risk budget = 7500; risk/lot = 100 * 0.15 * 65 = 975 => 7 lots normal, 3 lots when VIX > 24.
        Assert.Equal(7, sizing.CalculateLots(100m, 0.15m, 65, 14m));
        Assert.Equal(3, sizing.CalculateLots(100m, 0.15m, 65, 26m));
    }

    private sealed record StrikeSeed(string Id, decimal Strike, OptionType Type, decimal Ltp, decimal Delta, decimal Gamma, decimal Theta, decimal Vega, long Oi, decimal Bid, decimal Ask);

    private static SignalEvent CreateSignal(TradeDirection dir, decimal rvol, decimal vixSlope) =>
        new(Guid.NewGuid(), "VSqueeze", "NIFTY", "FUT", dir, 25800m, 25750m, 25760m, 25770m, 25780m, 25790m, 4, 0.85m, rvol, 25m, 14m, vixSlope, "OI unwind", DateTime.UtcNow);

    private static OptionChainSnapshot CreateChain(DateOnly expiry, decimal spot, StrikeSeed[] seeds) =>
        new("NIFTY", "13", "IDX_I", expiry, spot, DateTime.UtcNow,
            seeds.Select(s => new OptionStrikeData(s.Id, s.Strike, s.Type, s.Ltp, s.Ltp, 14m, s.Oi, s.Oi, 10000, s.Bid, 100, s.Ask, 100, s.Ltp, new OptionGreeks(s.Delta, s.Theta, s.Gamma, s.Vega))).ToList());
}
