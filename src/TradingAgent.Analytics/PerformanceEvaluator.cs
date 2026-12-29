using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.Analytics;

public sealed record TradePerformanceItem(
    Guid PositionId,
    Guid ProposalId,
    Guid? SignalId,
    string StrategyName,
    string ExecutionMode,
    string Underlying,
    string TradingSymbol,
    string Direction,
    string EntryWindow,
    string Outcome,
    bool IsClosed,
    int InitialQuantity,
    int Lots,
    decimal EntryPrice,
    decimal? ExitPrice,
    decimal CurrentLtp,
    decimal HardSlPrice,
    decimal Target1Price,
    decimal MaxRiskInr,
    decimal GrossPnlInr,
    decimal EstimatedCostInr,
    decimal NetPnlInr,
    decimal ReturnPct,
    decimal RMultiple,
    decimal MfePct,
    decimal MaePct,
    bool IsTarget1Hit,
    bool IsBreakevenMoved,
    string ExitReason,
    double? DurationMinutes,
    decimal? SignalRvol,
    decimal? SignalVix,
    int? SqueezeBarsCount,
    decimal? CandleClosePosition,
    int? AiConfidenceScore,
    string? Regime,
    DateTime OpenedAtUtc,
    DateTime? ClosedAtUtc);

public sealed record GateCountItem(string GateStage, int Count, decimal PctOfTotal);
public sealed record BucketPerformanceItem(string Key, int Trades, int Wins, int Losses, decimal WinRatePct, decimal NetPnlInr, decimal AvgRMultiple);
public sealed record EquityPointItem(string DateIst, decimal NetPnlInr, decimal CumulativeNetPnlInr, int Trades, int Wins);

public sealed record StrategyPerformanceSummary(
    string StrategyName,
    string SourceType,
    int TotalEvaluations,
    int SignalsPassed,
    int SignalsBlocked,
    decimal SignalPassRatePct,
    int ProposalsTotal,
    int ProposalsFilled,
    int ProposalsRejected,
    int ProposalsExpired,
    int ProposalsRiskAborted,
    decimal ProposalFillRatePct,
    int TotalTrades,
    int OpenTrades,
    int ClosedTrades,
    int Wins,
    int Losses,
    int Breakeven,
    decimal WinRatePct,
    decimal GrossProfitInr,
    decimal GrossLossInr,
    decimal TotalGrossPnlInr,
    decimal TotalEstimatedCostInr,
    decimal TotalNetPnlInr,
    decimal UnrealizedNetPnlInr,
    decimal ProfitFactor,
    decimal ExpectancyInr,
    decimal ExpectancyR,
    decimal AvgWinInr,
    decimal AvgLossInr,
    decimal PayoffRatio,
    decimal BestTradeInr,
    decimal WorstTradeInr,
    decimal AvgRMultiple,
    decimal MaxDrawdownInr,
    decimal MaxDrawdownPct,
    int MaxConsecutiveWins,
    int MaxConsecutiveLosses,
    double AvgDurationMinutes,
    decimal AvgMfePct,
    decimal AvgMaePct,
    IReadOnlyList<GateCountItem> GateBreakdown,
    IReadOnlyList<BucketPerformanceItem> ByDirection,
    IReadOnlyList<BucketPerformanceItem> ByExitReason,
    IReadOnlyList<BucketPerformanceItem> ByEntryWindow,
    IReadOnlyList<EquityPointItem> EquityCurve);

public sealed record PerformanceEvaluationReport(
    StrategyPerformanceSummary Overall,
    IReadOnlyList<StrategyPerformanceSummary> ByStrategy,
    IReadOnlyList<TradePerformanceItem> Trades,
    IReadOnlyList<string> AvailableStrategies,
    DateTime GeneratedAtUtc);

/// <summary>
/// Pure, deterministic evaluator computing both trade-level and strategy-level performance
/// metrics (net P&L, R-multiples, MFE/MAE, drawdown, expectancy, payoff ratio, signal gate funnel).
/// </summary>
public static class PerformanceEvaluator
{
    public static PerformanceEvaluationReport Evaluate(
        IReadOnlyList<PositionState> positions,
        IReadOnlyList<TradeProposal> proposals,
        IReadOnlyList<StrategySignalLogRecord> signals,
        IReadOnlyDictionary<string, decimal> liveLtps,
        decimal capitalInr,
        decimal costPerLotRoundTripInr,
        DateTime nowUtc,
        string? strategyFilter = null,
        string? modeFilter = null)
    {
        var proposalsById = proposals.ToDictionary(p => p.ProposalId);
        var signalsById = signals
            .GroupBy(s => s.SignalId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.RecordedAtUtc).First());
        var signalsByProposalId = signals
            .Where(s => s.ProposalId.HasValue)
            .GroupBy(s => s.ProposalId!.Value)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.RecordedAtUtc).First());

        // Map each trade position to rich trade-level performance item
        var allTrades = positions
            .Select(p => BuildTradeItem(p, proposalsById, signalsById, signalsByProposalId, liveLtps, costPerLotRoundTripInr))
            .OrderByDescending(t => t.ClosedAtUtc ?? t.OpenedAtUtc)
            .ToList();

        // Collect all known strategy / scanner names across signals, proposals, and trades
        var availableStrategies = signals.Select(s => s.StrategyName)
            .Concat(allTrades.Select(t => t.StrategyName))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n.Equals("VSqueezeOptionStrategy", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Apply optional filters
        IEnumerable<StrategySignalLogRecord> filteredSignals = signals;
        IEnumerable<TradePerformanceItem> filteredTrades = allTrades;
        if (!string.IsNullOrWhiteSpace(modeFilter) && !modeFilter.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            filteredSignals = filteredSignals.Where(s => s.ExecutionMode.Equals(modeFilter, StringComparison.OrdinalIgnoreCase));
            filteredTrades = filteredTrades.Where(t => t.ExecutionMode.Equals(modeFilter, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(strategyFilter) && !strategyFilter.Equals("all", StringComparison.OrdinalIgnoreCase))
        {
            filteredSignals = filteredSignals.Where(s => s.StrategyName.Equals(strategyFilter, StringComparison.OrdinalIgnoreCase));
            filteredTrades = filteredTrades.Where(t => t.StrategyName.Equals(strategyFilter, StringComparison.OrdinalIgnoreCase));
        }

        var filteredSignalsList = filteredSignals.ToList();
        var filteredTradesList = filteredTrades.ToList();
        var filteredProposalIds = filteredTradesList.Select(t => t.ProposalId)
            .Concat(filteredSignalsList.Where(s => s.ProposalId.HasValue).Select(s => s.ProposalId!.Value))
            .ToHashSet();
        var filteredProposalsList = string.IsNullOrWhiteSpace(strategyFilter) || strategyFilter.Equals("all", StringComparison.OrdinalIgnoreCase)
            ? proposals.ToList()
            : proposals.Where(p => filteredProposalIds.Contains(p.ProposalId)).ToList();

        var overall = BuildStrategySummary("ALL", "PORTFOLIO", filteredSignalsList, filteredProposalsList, filteredTradesList, capitalInr);

        var strategyNames = filteredSignalsList.Select(s => s.StrategyName)
            .Concat(filteredTradesList.Select(t => t.StrategyName))
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n.Equals("VSqueezeOptionStrategy", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var byStrategy = strategyNames.Select(name =>
        {
            var stratSignals = filteredSignalsList.Where(s => s.StrategyName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            var stratTrades = filteredTradesList.Where(t => t.StrategyName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
            var propIds = stratTrades.Select(t => t.ProposalId)
                .Concat(stratSignals.Where(s => s.ProposalId.HasValue).Select(s => s.ProposalId!.Value))
                .ToHashSet();
            var stratProposals = name.Equals("VSqueezeOptionStrategy", StringComparison.OrdinalIgnoreCase) && stratSignals.All(s => !s.ProposalId.HasValue)
                ? proposals.ToList()
                : proposals.Where(p => propIds.Contains(p.ProposalId)).ToList();
            var isScanner = stratSignals.Count > 0 && stratSignals.All(s => s.GateStage.Equals("SCANNER", StringComparison.OrdinalIgnoreCase));
            return BuildStrategySummary(name, isScanner ? "SCANNER" : "STRATEGY", stratSignals, stratProposals, stratTrades, capitalInr);
        }).ToList();

        return new PerformanceEvaluationReport(overall, byStrategy, filteredTradesList, availableStrategies, nowUtc);
    }

    private static TradePerformanceItem BuildTradeItem(
        PositionState p,
        IReadOnlyDictionary<Guid, TradeProposal> proposalsById,
        IReadOnlyDictionary<Guid, StrategySignalLogRecord> signalsById,
        IReadOnlyDictionary<Guid, StrategySignalLogRecord> signalsByProposalId,
        IReadOnlyDictionary<string, decimal> liveLtps,
        decimal costPerLotRoundTripInr)
    {
        proposalsById.TryGetValue(p.ProposalId, out var proposal);
        StrategySignalLogRecord? sig = null;
        if (!signalsByProposalId.TryGetValue(p.ProposalId, out sig) && proposal is not null)
        {
            signalsById.TryGetValue(proposal.SignalId, out sig);
        }

        var lots = p.LotSize > 0 ? Math.Max(1, p.InitialQuantity / p.LotSize) : 1;
        var currentLtp = liveLtps.TryGetValue(p.OptionSecurityId, out var ltp) && ltp > 0m
            ? ltp
            : (p.ExitPrice ?? p.EntryPrice);

        var grossPnl = p.IsClosed
            ? p.RealizedPnlInr
            : p.RealizedPnlInr + ((currentLtp - p.EntryPrice) * p.RemainingQuantity);
        var cost = Math.Round(lots * costPerLotRoundTripInr, 2);
        var netPnl = Math.Round(grossPnl - cost, 2);
        var notional = p.EntryPrice * Math.Max(1, p.InitialQuantity);
        var returnPct = notional > 0m ? Math.Round(netPnl / notional * 100m, 2) : 0m;

        var initialRisk = p.MaxRiskInr > 0m
            ? p.MaxRiskInr
            : (proposal is { MaxRiskInr: > 0m } ? proposal.MaxRiskInr : Math.Round(p.EntryPrice * p.HardSlPct * Math.Max(1, p.InitialQuantity), 2));
        var rMultiple = initialRisk > 0m ? Math.Round(netPnl / initialRisk, 2) : 0m;

        var mfe = p.MaxFavorableExcursionPct;
        var mae = p.MaxAdverseExcursionPct;
        if (!p.IsClosed && p.EntryPrice > 0m)
        {
            var curRet = Math.Round((currentLtp - p.EntryPrice) / p.EntryPrice * 100m, 2);
            mfe = Math.Max(mfe, curRet);
            mae = Math.Min(mae, curRet);
        }
        else if (p.IsClosed && mfe == 0m && mae == 0m && p.ExitPrice.HasValue && p.EntryPrice > 0m)
        {
            var exitRet = Math.Round((p.ExitPrice.Value - p.EntryPrice) / p.EntryPrice * 100m, 2);
            if (exitRet > 0m) mfe = exitRet;
            if (exitRet < 0m) mae = exitRet;
        }

        var openIst = IstTime.TimeOfDayIst(p.OpenedAtUtc);
        var entryWindow = openIst < new TimeOnly(12, 0) ? "Morning" : "Afternoon";
        var outcome = !p.IsClosed ? "OPEN" : (netPnl > 0m ? "WIN" : (netPnl < 0m ? "LOSS" : "BREAKEVEN"));
        var duration = p.ClosedAtUtc.HasValue
            ? Math.Round(Math.Max(0, (p.ClosedAtUtc.Value - p.OpenedAtUtc).TotalMinutes), 1)
            : (double?)null;

        var strategyName = !string.IsNullOrWhiteSpace(sig?.StrategyName) ? sig!.StrategyName : p.StrategyName;
        var execMode = string.IsNullOrWhiteSpace(p.ExecutionMode) ? "PAPER" : p.ExecutionMode;

        return new TradePerformanceItem(
            p.PositionId,
            p.ProposalId,
            sig?.SignalId ?? proposal?.SignalId,
            strategyName,
            execMode,
            p.Underlying,
            p.TradingSymbol,
            p.Direction.ToString(),
            entryWindow,
            outcome,
            p.IsClosed,
            p.InitialQuantity,
            lots,
            p.EntryPrice,
            p.ExitPrice,
            currentLtp,
            p.HardSlPrice,
            p.Target1Price,
            Math.Round(initialRisk, 2),
            Math.Round(grossPnl, 2),
            cost,
            netPnl,
            returnPct,
            rMultiple,
            mfe,
            mae,
            p.IsTarget1Hit,
            p.IsBreakevenMoved,
            p.IsClosed ? p.ExitReason.ToString() : "OPEN",
            duration,
            sig?.Rvol,
            sig?.Vix,
            sig?.SqueezeBarsCount,
            sig?.CandleClosePosition,
            proposal?.AiConfidenceScore,
            proposal?.Contract.Regime.ToString(),
            p.OpenedAtUtc,
            p.ClosedAtUtc);
    }

    private static StrategyPerformanceSummary BuildStrategySummary(
        string name,
        string sourceType,
        IReadOnlyList<StrategySignalLogRecord> signals,
        IReadOnlyList<TradeProposal> proposals,
        IReadOnlyList<TradePerformanceItem> trades,
        decimal capitalInr)
    {
        var totalEvals = signals.Count;
        var passedSignals = signals.Count(s => s.PassedFilters);
        var blockedSignals = totalEvals - passedSignals;
        var passRate = totalEvals > 0 ? Math.Round(passedSignals * 100m / totalEvals, 1) : 0m;

        var gateBreakdown = signals
            .GroupBy(s => string.IsNullOrWhiteSpace(s.GateStage) ? (s.PassedFilters ? "PASSED" : "BLOCKED") : s.GateStage.ToUpperInvariant())
            .OrderByDescending(g => g.Count())
            .Select(g => new GateCountItem(g.Key, g.Count(), totalEvals > 0 ? Math.Round(g.Count() * 100m / totalEvals, 1) : 0m))
            .ToList();

        var propTotal = proposals.Count;
        var propFilled = proposals.Count(p => p.Status == ProposalStatus.Filled);
        var propRejected = proposals.Count(p => p.Status == ProposalStatus.Rejected);
        var propExpired = proposals.Count(p => p.Status == ProposalStatus.Expired);
        var propRiskAborted = proposals.Count(p => p.Status == ProposalStatus.AbortedByRiskGate);
        var propFillRate = propTotal > 0 ? Math.Round(propFilled * 100m / propTotal, 1) : 0m;

        var closed = trades.Where(t => t.IsClosed).OrderBy(t => t.ClosedAtUtc ?? t.OpenedAtUtc).ToList();
        var open = trades.Where(t => !t.IsClosed).ToList();
        var wins = closed.Where(t => t.NetPnlInr > 0m).ToList();
        var losses = closed.Where(t => t.NetPnlInr < 0m).ToList();
        var breakevens = closed.Count - wins.Count - losses.Count;

        var grossProfit = Math.Round(wins.Sum(t => t.NetPnlInr), 2);
        var grossLoss = Math.Round(Math.Abs(losses.Sum(t => t.NetPnlInr)), 2);
        var totalGross = Math.Round(closed.Sum(t => t.GrossPnlInr), 2);
        var totalCost = Math.Round(closed.Sum(t => t.EstimatedCostInr), 2);
        var totalNet = Math.Round(closed.Sum(t => t.NetPnlInr), 2);
        var unrealizedNet = Math.Round(open.Sum(t => t.NetPnlInr), 2);

        var winRate = closed.Count > 0 ? Math.Round(wins.Count * 100m / closed.Count, 1) : 0m;
        var avgWin = wins.Count > 0 ? Math.Round(wins.Average(t => t.NetPnlInr), 2) : 0m;
        var avgLoss = losses.Count > 0 ? Math.Round(losses.Average(t => t.NetPnlInr), 2) : 0m;
        var payoffRatio = avgLoss < 0m ? Math.Round(avgWin / Math.Abs(avgLoss), 2) : (avgWin > 0m ? 99m : 0m);
        var profitFactor = grossLoss > 0m ? Math.Round(grossProfit / grossLoss, 2) : (grossProfit > 0m ? 99m : 0m);
        var expectancyInr = closed.Count > 0 ? Math.Round(totalNet / closed.Count, 2) : 0m;
        var expectancyR = closed.Count > 0 ? Math.Round(closed.Average(t => t.RMultiple), 2) : 0m;
        var best = closed.Count > 0 ? Math.Round(closed.Max(t => t.NetPnlInr), 2) : 0m;
        var worst = closed.Count > 0 ? Math.Round(closed.Min(t => t.NetPnlInr), 2) : 0m;

        // Equity curve & peak-to-trough max drawdown on closed trades
        decimal peak = 0m;
        decimal cum = 0m;
        decimal maxDd = 0m;
        int curWinStreak = 0, curLossStreak = 0, maxWinStreak = 0, maxLossStreak = 0;

        foreach (var t in closed)
        {
            cum += t.NetPnlInr;
            if (cum > peak) peak = cum;
            var dd = peak - cum;
            if (dd > maxDd) maxDd = dd;

            if (t.NetPnlInr > 0m)
            {
                curWinStreak++;
                curLossStreak = 0;
                if (curWinStreak > maxWinStreak) maxWinStreak = curWinStreak;
            }
            else if (t.NetPnlInr < 0m)
            {
                curLossStreak++;
                curWinStreak = 0;
                if (curLossStreak > maxLossStreak) maxLossStreak = curLossStreak;
            }
        }

        var maxDdPct = capitalInr > 0m ? Math.Round(maxDd / capitalInr * 100m, 2) : 0m;
        var durations = closed.Where(t => t.DurationMinutes.HasValue).Select(t => t.DurationMinutes!.Value).ToList();
        var avgDuration = durations.Count > 0 ? Math.Round(durations.Average(), 1) : 0d;
        var avgMfe = closed.Count > 0 ? Math.Round(closed.Average(t => t.MfePct), 2) : 0m;
        var avgMae = closed.Count > 0 ? Math.Round(closed.Average(t => t.MaePct), 2) : 0m;

        decimal dayCum = 0m;
        var equityCurve = closed
            .GroupBy(t => IstTime.TodayIst(t.ClosedAtUtc ?? t.OpenedAtUtc))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var dayNet = Math.Round(g.Sum(t => t.NetPnlInr), 2);
                dayCum += dayNet;
                return new EquityPointItem(
                    g.Key.ToString("yyyy-MM-dd"),
                    dayNet,
                    Math.Round(dayCum, 2),
                    g.Count(),
                    g.Count(t => t.NetPnlInr > 0m));
            }).ToList();

        return new StrategyPerformanceSummary(
            name,
            sourceType,
            totalEvals,
            passedSignals,
            blockedSignals,
            passRate,
            propTotal,
            propFilled,
            propRejected,
            propExpired,
            propRiskAborted,
            propFillRate,
            trades.Count,
            open.Count,
            closed.Count,
            wins.Count,
            losses.Count,
            breakevens,
            winRate,
            grossProfit,
            grossLoss,
            totalGross,
            totalCost,
            totalNet,
            unrealizedNet,
            profitFactor,
            expectancyInr,
            expectancyR,
            avgWin,
            avgLoss,
            payoffRatio,
            best,
            worst,
            expectancyR,
            Math.Round(maxDd, 2),
            maxDdPct,
            maxWinStreak,
            maxLossStreak,
            avgDuration,
            avgMfe,
            avgMae,
            gateBreakdown,
            BuildBuckets(closed, t => t.Direction),
            BuildBuckets(closed, t => t.ExitReason),
            BuildBuckets(closed, t => t.EntryWindow),
            equityCurve);
    }

    private static IReadOnlyList<BucketPerformanceItem> BuildBuckets(
        IReadOnlyList<TradePerformanceItem> closed,
        Func<TradePerformanceItem, string> keySelector) =>
        closed
            .GroupBy(keySelector)
            .OrderByDescending(g => g.Count())
            .Select(g =>
            {
                var w = g.Count(t => t.NetPnlInr > 0m);
                var l = g.Count(t => t.NetPnlInr < 0m);
                return new BucketPerformanceItem(
                    g.Key,
                    g.Count(),
                    w,
                    l,
                    Math.Round(w * 100m / g.Count(), 1),
                    Math.Round(g.Sum(t => t.NetPnlInr), 2),
                    Math.Round(g.Average(t => t.RMultiple), 2));
            })
            .ToList();
}
