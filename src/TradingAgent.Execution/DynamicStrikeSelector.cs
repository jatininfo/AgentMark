using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.Execution;

/// <summary>
/// Selects the optimal option contract using the 4-priority Regime Matrix, liquidity/spread gates,
/// and Gamma-to-Decay Efficiency Score defined in spec §4.5.
/// </summary>
public sealed class DynamicStrikeSelector : IDynamicStrikeSelector
{
    private readonly StrategyOptions _strategyOptions;
    private readonly TradingOptions _tradingOptions;
    private readonly PositionSizingService _sizingService;
    private readonly IDhanScripMasterService _scripMaster;
    private readonly ILogger<DynamicStrikeSelector> _logger;

    public DynamicStrikeSelector(
        IOptions<StrategyOptions> strategyOptions,
        IOptions<TradingOptions> tradingOptions,
        PositionSizingService sizingService,
        IDhanScripMasterService scripMaster,
        ILogger<DynamicStrikeSelector> logger)
    {
        _strategyOptions = strategyOptions.Value;
        _tradingOptions = tradingOptions.Value;
        _sizingService = sizingService;
        _scripMaster = scripMaster;
        _logger = logger;
    }

    public SelectedContract? SelectContract(
        SignalEvent signal,
        OptionChainSnapshot currentExpiryChain,
        OptionChainSnapshot? nextExpiryChain,
        DateOnly tradingDateIst)
    {
        var currentDte = IstTime.TradingDaysBetween(tradingDateIst, currentExpiryChain.ExpiryDate);
        var spec = ResolveRegimeSpec(currentDte, signal.Vix5DaySlope, signal.Rvol);

        var targetChain = spec.UseNextWeekly && nextExpiryChain is not null
            ? nextExpiryChain
            : currentExpiryChain;

        var optType = signal.Direction == TradeDirection.LongCE ? OptionType.Call : OptionType.Put;
        var effectiveDte = IstTime.TradingDaysBetween(tradingDateIst, targetChain.ExpiryDate);

        // Pre-score liquidity & spread gates (§4.5).
        var liquidCandidates = targetChain.Strikes
            .Where(s => s.OptionType == optType
                        && s.OpenInterest >= _strategyOptions.MinOptionOpenInterest
                        && s.LastPrice > 0m
                        && s.Greeks is not null
                        && s.BidAskSpreadPct <= _strategyOptions.MaxBidAskSpreadPct)
            .ToList();

        if (liquidCandidates.Count == 0)
        {
            _logger.LogWarning("No option strikes passed liquidity/spread gates for {Underlying} {OptType} expiry {Expiry}",
                signal.Underlying, optType, targetChain.ExpiryDate);
            return null;
        }

        var inBand = liquidCandidates
            .Where(s =>
            {
                var absDelta = Math.Abs(s.Greeks!.Delta);
                return absDelta >= spec.MinAbsDelta && absDelta <= spec.MaxAbsDelta;
            })
            .ToList();

        var usedFallback = false;
        if (inBand.Count == 0)
        {
            // Fallback band [0.48, 0.72] from spec §4.5.
            usedFallback = true;
            inBand = liquidCandidates
                .Where(s =>
                {
                    var absDelta = Math.Abs(s.Greeks!.Delta);
                    return absDelta >= 0.48m && absDelta <= 0.72m;
                })
                .ToList();
        }

        if (inBand.Count == 0)
        {
            _logger.LogWarning("No liquid strikes in target or fallback delta band for {Underlying}", signal.Underlying);
            return null;
        }

        var best = inBand
            .Select(s => (Strike: s, Score: ComputeEfficiencyScore(s, signal.Atr5m, signal.Vix5DaySlope)))
            .OrderByDescending(x => x.Score)
            .First();

        var chosen = best.Strike;
        var lotSize = _scripMaster.GetLotSize(signal.Underlying, _tradingOptions.DefaultNiftyLotSize);
        var lots = _sizingService.CalculateLots(chosen.LastPrice, spec.HardSlPct, lotSize, signal.IndiaVix);
        if (lots <= 0)
        {
            _logger.LogWarning("Calculated lots is 0 for {Underlying} {Strike} {OptType} (strict risk cap)", signal.Underlying, chosen.StrikePrice, optType);
            return null;
        }

        var scrip = _scripMaster.GetBySecurityId(chosen.SecurityId);
        var tradingSymbol = scrip?.TradingSymbol
                            ?? $"{signal.Underlying} {chosen.StrikePrice:0} {(optType == OptionType.Call ? "CE" : "PE")}";

        var reason = $"{spec.Label}{(usedFallback ? " [Fallback Δ]" : "")} | Δ {chosen.Greeks!.Delta:0.00}, Γ {chosen.Greeks.Gamma:0.0000}, VIX 5D {signal.Vix5DaySlope:+0.00;-0.00;0.00}";

        return new SelectedContract(
            chosen.SecurityId,
            tradingSymbol,
            signal.Underlying,
            targetChain.ExpiryDate,
            effectiveDte,
            chosen.StrikePrice,
            signal.Direction,
            spec.UseNextWeekly && nextExpiryChain is not null,
            spec.Regime,
            chosen.LastPrice,
            chosen.Greeks.Delta,
            chosen.Greeks.Gamma,
            chosen.Greeks.Theta,
            chosen.Greeks.Vega,
            chosen.ImpliedVolatility,
            chosen.OpenInterest,
            Math.Round(chosen.BidAskSpreadPct, 5),
            lotSize,
            Math.Round(best.Score, 4),
            lots,
            spec.TimeStopMinutes,
            spec.TimeStopTargetPct,
            spec.HardSlPct,
            spec.TargetOneRrRatio,
            reason);
    }

    public static decimal ComputeEfficiencyScore(OptionStrikeData strike, decimal atr5m, decimal vix5DaySlope)
    {
        var g = strike.Greeks!;
        var absDelta = Math.Abs(g.Delta);
        var absGamma = Math.Abs(g.Gamma);
        var absTheta = Math.Abs(g.Theta);
        var absVega = Math.Abs(g.Vega);
        var vixCompression = Math.Max(0m, -vix5DaySlope);

        var numerator = absDelta * (1m + absGamma * atr5m) * 100m;
        var denominator = strike.LastPrice * (absTheta + 1.5m * absVega * vixCompression + 0.0001m);
        return denominator > 0m ? numerator / denominator : 0m;
    }

    private static RegimeSpec ResolveRegimeSpec(int dteTradingDays, decimal vix5DaySlope, decimal rvol)
    {
        // Priority 1: Expiry Risk (DTE < 2 trading days)
        if (dteTradingDays < 2)
        {
            return new RegimeSpec(StrikeRegime.ExpiryRisk, 0.58m, 0.65m, true, 15, 0.07m, 0.15m, 1.25m, "ITM-1 (Expiry Risk Avoidance)");
        }

        // Priority 2: VIX-Decay (ΔVIX_5d < 0)
        if (vix5DaySlope < 0m)
        {
            return new RegimeSpec(StrikeRegime.VixDecay, 0.62m, 0.70m, false, 15, 0.07m, 0.15m, 1.25m, "ITM-1/2 (VIX-Decay Protection)");
        }

        // Priority 3: Explosive Expansion (ΔVIX_5d >= 0, RVOL >= 2.2x)
        if (rvol >= 2.2m)
        {
            return new RegimeSpec(StrikeRegime.ExplosiveExpansion, 0.48m, 0.55m, false, 20, 0.10m, 0.18m, 1.50m, "ATM (Explosive Expansion)");
        }

        // Priority 4: Standard Breakout (ΔVIX_5d >= 0, RVOL in [1.8, 2.2))
        return new RegimeSpec(StrikeRegime.StandardBreakout, 0.56m, 0.63m, false, 20, 0.08m, 0.16m, 1.50m, "ITM-1 (Standard Breakout)");
    }

    private sealed record RegimeSpec(
        StrikeRegime Regime,
        decimal MinAbsDelta,
        decimal MaxAbsDelta,
        bool UseNextWeekly,
        int TimeStopMinutes,
        decimal TimeStopTargetPct,
        decimal HardSlPct,
        decimal TargetOneRrRatio,
        string Label);
}
