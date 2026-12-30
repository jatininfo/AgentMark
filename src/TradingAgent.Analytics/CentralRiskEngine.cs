using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Analytics;

public interface ICentralRiskEngine
{
    RiskAssessment EvaluateOptionTrade(
        decimal entryPremium,
        decimal? stopPointsOverride,
        decimal? targetPriceOverride,
        int lotSizeFromInstrumentMaster,
        int requestedLots,
        bool mandatoryDataValid,
        bool underlyingConfirmed,
        bool liquidityValid);

    RiskAssessment EvaluateEquityTrade(
        decimal entryPrice,
        decimal stopLoss,
        decimal target1,
        bool mandatoryDataValid);
}

/// <summary>
/// Single unified Central Risk Engine backed by RiskOptions (shared with existing execution pipeline).
/// Scanners can never override central risk limits.
/// </summary>
public sealed class CentralRiskEngine : ICentralRiskEngine
{
    private const string ConfigVersion = "unified-risk-v1";
    private readonly RiskOptions _risk;

    public CentralRiskEngine(IOptions<RiskOptions> risk)
    {
        _risk = risk.Value;
    }

    public RiskAssessment EvaluateOptionTrade(
        decimal entryPremium,
        decimal? stopPointsOverride,
        decimal? targetPriceOverride,
        int lotSizeFromInstrumentMaster,
        int requestedLots,
        bool mandatoryDataValid,
        bool underlyingConfirmed,
        bool liquidityValid)
    {
        var reasons = new List<string>();
        var lotSize = Math.Max(1, lotSizeFromInstrumentMaster);
        var lots = Math.Max(1, requestedLots);
        var stopPts = stopPointsOverride is > 0 ? stopPointsOverride.Value : _risk.PreferredOptionStopPoints;
        var maxLoss = _risk.EffectiveMaxLossPerTradeInr;

        var grossRisk = Math.Round(stopPts * lotSize * lots, 2);
        var charges = _risk.IncludeChargesInRisk ? Math.Round(_risk.BacktestCostPerLotRoundTripInr * lots, 2) : 0m;
        var slippage = _risk.IncludeSlippageInRisk && entryPremium > 0m
            ? Math.Round(entryPremium * _risk.MaxSlippagePct * lotSize * lots, 2)
            : 0m;
        var totalRisk = grossRisk + charges + slippage;

        var rewardPts = targetPriceOverride.HasValue && entryPremium > 0m
            ? Math.Max(0m, targetPriceOverride.Value - entryPremium)
            : stopPts * _risk.MinimumRewardRisk;
        var rr = stopPts > 0m ? Math.Round(rewardPts / stopPts, 2) : 0m;

        var maxTradeCapital = _risk.EffectiveMaxCapitalPerTradeInr;
        var notional = entryPremium * lotSize * lots;
        string decision;
        if (!mandatoryDataValid)
        {
            decision = "NO_TRADE";
            reasons.Add("Mandatory market/option-chain data is stale, missing, or invalid.");
        }
        else if (!underlyingConfirmed)
        {
            decision = "WATCH";
            reasons.Add("Underlying trend/breakout confirmation pending.");
        }
        else if (!liquidityValid)
        {
            decision = "NO_TRADE";
            reasons.Add("Option liquidity or bid-ask spread failed threshold.");
        }
        else if (totalRisk > maxLoss)
        {
            decision = "NO_TRADE";
            reasons.Add($"Total planned loss ₹{totalRisk:N0} exceeds max allowed ₹{maxLoss:N0} (includes charges/slippage).");
        }
        else if (notional > maxTradeCapital)
        {
            decision = "NO_TRADE";
            reasons.Add($"Premium notional ₹{notional:N0} exceeds per-trade capital cap ₹{maxTradeCapital:N0} ({_risk.EffectivePerTradeCapitalPct * 100m:0.##}% max).");
        }
        else if (rr < _risk.MinimumRewardRisk)
        {
            decision = "NO_TRADE";
            reasons.Add($"Reward/risk {rr:0.00} is below minimum {_risk.MinimumRewardRisk:0.00}.");
        }
        else
        {
            decision = "CONFIRMED_TRADE_CANDIDATE";
        }

        return new RiskAssessment(
            decision,
            _risk.CapitalInr,
            maxLoss,
            stopPts,
            lotSize,
            lots,
            grossRisk,
            charges,
            slippage,
            totalRisk,
            rr,
            $"Charges=₹{_risk.BacktestCostPerLotRoundTripInr:0}/lot RT, Slippage={_risk.MaxSlippagePct * 100:0.0}%, LotSize from Instrument Master ({lotSize}). Estimates may differ from actual fills.",
            reasons,
            ConfigVersion);
    }

    public RiskAssessment EvaluateEquityTrade(
        decimal entryPrice,
        decimal stopLoss,
        decimal target1,
        bool mandatoryDataValid)
    {
        var reasons = new List<string>();
        var stopPts = Math.Max(0.05m, Math.Abs(entryPrice - stopLoss));
        var rewardPts = Math.Max(0m, Math.Abs(target1 - entryPrice));
        var rr = Math.Round(rewardPts / stopPts, 2);
        var maxLoss = _risk.EffectiveMaxLossPerTradeInr;
        var maxTradeCapital = _risk.EffectiveMaxCapitalPerTradeInr;
        var qty = Math.Max(1, (int)Math.Floor(maxLoss / stopPts));
        var maxQtyByCap = entryPrice > 0m ? (int)Math.Floor(maxTradeCapital / entryPrice) : 0;
        var finalQty = Math.Max(0, Math.Min(qty, maxQtyByCap));
        var grossRisk = Math.Round(stopPts * finalQty, 2);

        string decision;
        if (!mandatoryDataValid)
        {
            decision = "NO_TRADE";
            reasons.Add("Mandatory market data is stale, missing, or invalid.");
        }
        else if (finalQty < 1)
        {
            decision = "NO_TRADE";
            reasons.Add($"Share price ₹{entryPrice:N2} exceeds per-trade capital cap ₹{maxTradeCapital:N0} ({_risk.EffectivePerTradeCapitalPct * 100m:0.##}% max).");
        }
        else if (rr < _risk.MinimumRewardRisk)
        {
            decision = "WATCH";
            reasons.Add($"Reward/risk {rr:0.00} is below minimum {_risk.MinimumRewardRisk:0.00}.");
        }
        else
        {
            decision = "CONFIRMED_TRADE_CANDIDATE";
        }

        return new RiskAssessment(
            decision, _risk.CapitalInr, maxLoss, stopPts, 1, finalQty,
            grossRisk, 0m, 0m, grossRisk, rr,
            "Cash equity sizing uses unified RiskOptions capital and max-loss cap. Read-only recommendation.",
            reasons, ConfigVersion);
    }
}
