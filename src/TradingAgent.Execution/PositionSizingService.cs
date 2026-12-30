using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Models;

namespace TradingAgent.Execution;

public sealed class PositionSizingService
{
    private readonly RiskOptions _riskOptions;
    private readonly StrategyOptions _strategyOptions;

    public PositionSizingService(IOptions<RiskOptions> riskOptions, IOptions<StrategyOptions> strategyOptions)
    {
        _riskOptions = riskOptions.Value;
        _strategyOptions = strategyOptions.Value;
    }

    public int CalculateLots(decimal optionLtp, decimal hardSlPct, int lotSize, decimal indiaVix)
    {
        if (optionLtp <= 0m || hardSlPct <= 0m || lotSize <= 0) return 0;

        var riskBudgetInr = _riskOptions.EffectiveMaxLossPerTradeInr;
        var riskPerLotInr = optionLtp * hardSlPct * lotSize;
        if (riskPerLotInr <= 0m) return 0;

        var lotsByRisk = (int)Math.Floor(riskBudgetInr / riskPerLotInr);
        var costPerLotInr = optionLtp * lotSize;
        var maxCapitalInr = _riskOptions.EffectiveMaxCapitalPerTradeInr;
        var lotsByCapital = costPerLotInr > 0m ? (int)Math.Floor(maxCapitalInr / costPerLotInr) : lotsByRisk;

        // Even with 1-lot floor override, never exceed the per-trade capital cap (max 25%).
        if (lotsByCapital < 1) return 0;

        var rawLots = Math.Min(lotsByRisk, lotsByCapital);

        // Spec §4.3: Halve calculated lot size when VIX < 11.0 or VIX > 24.0.
        if (indiaVix < _strategyOptions.LowVixThreshold || indiaVix > _strategyOptions.HighVixThreshold)
        {
            rawLots = rawLots / 2;
        }

        if (rawLots < 1)
        {
            return _riskOptions.AllowOneLotFloorOverride ? 1 : 0;
        }

        return rawLots;
    }

    public decimal CalculateMaxRiskInr(decimal optionLtp, decimal hardSlPct, int lots, int lotSize) =>
        Math.Round(optionLtp * hardSlPct * lots * lotSize, 2);
}
