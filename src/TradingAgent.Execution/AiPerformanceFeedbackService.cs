using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Interfaces;

namespace TradingAgent.Execution;

public sealed class AiPerformanceFeedbackService : IAiPerformanceFeedbackService
{
    private readonly ITradeProposalRepository _proposals;
    private readonly IPositionRepository _positions;
    private readonly ILogger<AiPerformanceFeedbackService> _logger;

    public AiPerformanceFeedbackService(
        ITradeProposalRepository proposals,
        IPositionRepository positions,
        ILogger<AiPerformanceFeedbackService> logger)
    {
        _proposals = proposals;
        _positions = positions;
        _logger = logger;
    }

    public async Task<AiPerformanceSnapshot> GetSnapshotAsync(
        int rawScore,
        DateTime asOfUtc,
        int lookbackTrades,
        int minimumSamples,
        CancellationToken ct = default)
    {
        rawScore = Math.Clamp(rawScore, 1, 10);
        lookbackTrades = Math.Clamp(lookbackTrades, 1, 10_000);
        minimumSamples = Math.Clamp(minimumSamples, 1, lookbackTrades);

        var proposals = await _proposals.GetRecentAsync(lookbackTrades, ct);
        var positions = await _positions.GetRecentAsync(lookbackTrades, ct);
        var closed = positions.Where(p => p.IsClosed && p.ClosedAtUtc.HasValue && p.ClosedAtUtc.Value < asOfUtc).ToList();
        var proposalById = proposals
            .Where(p => p.CreatedAtUtc < asOfUtc)
            .ToDictionary(p => p.ProposalId);
        var outcomes = closed
            .Where(p => proposalById.ContainsKey(p.ProposalId))
            .Select(p => (Proposal: proposalById[p.ProposalId], Pnl: p.RealizedPnlInr))
            .Where(x => Math.Clamp(x.Proposal.AiConfidenceScore, 1, 10) == rawScore)
            .ToList();

        var sampleCount = outcomes.Count;
        if (sampleCount == 0)
            return new AiPerformanceSnapshot(0, 0m, 0m, rawScore, "No historical outcomes available for this AI score.");

        var winRate = outcomes.Count(x => x.Pnl > 0m) * 100m / sampleCount;
        var averagePnl = outcomes.Average(x => x.Pnl);
        if (sampleCount < minimumSamples)
            return new AiPerformanceSnapshot(sampleCount, winRate, averagePnl, rawScore,
                $"Insufficient historical samples ({sampleCount}/{minimumSamples}); raw score retained.");

        var outcomeScore = Math.Clamp(winRate / 10m, 1m, 10m);
        var calibrated = Math.Clamp(rawScore * 0.70m + outcomeScore * 0.30m, 1m, 10m);
        _logger.LogDebug("Calibrated AI score {RawScore} to {CalibratedScore} from {SampleCount} outcomes", rawScore, calibrated, sampleCount);
        return new AiPerformanceSnapshot(sampleCount, winRate, averagePnl, calibrated,
            $"Calibrated from {sampleCount} historical outcomes for raw score {rawScore}.");
    }
}
