using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Execution;

/// <summary>
/// Unified workflow step executed after signal generation (strategy or scanner)
/// to produce a normalized 1-10 AI confidence score and rationale before proposal/execution.
/// </summary>
public sealed class SignalScoringWorkflow : ISignalScoringWorkflow
{
    private readonly IAiEnrichmentAgent _aiAgent;
    private readonly ILogger<SignalScoringWorkflow> _logger;

    public SignalScoringWorkflow(
        IAiEnrichmentAgent aiAgent,
        ILogger<SignalScoringWorkflow> logger)
    {
        _aiAgent = aiAgent;
        _logger = logger;
    }

    public async Task<AiEnrichmentResult> ScoreStrategySignalAsync(
        SignalEvent signal,
        SelectedContract contract,
        CancellationToken ct = default)
    {
        try
        {
            var raw = await _aiAgent.EnrichAsync(signal, contract, ct);
            var normalized = Normalize(raw,
                fallbackRationale: $"{signal.StrategyName}: {signal.Underlying} {signal.Direction} (RVOL {signal.Rvol:0.0}x)");
            _logger.LogInformation(
                "[Workflow:AIScoring] Source=Strategy({Strategy}) Symbol={Symbol} Score={Score}/10 UsedFallback={Fallback}",
                signal.StrategyName, contract.TradingSymbol, normalized.ConfidenceScore, normalized.UsedFallback);
            return normalized;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[Workflow:AIScoring] Strategy AI scoring failed for {Symbol}; using safe fallback", signal.Underlying);
            return new AiEnrichmentResult(
                true,
                Math.Clamp((int)Math.Round(5m + (signal.Rvol >= 1.5m ? 1m : 0m), MidpointRounding.AwayFromZero), 1, 10),
                [$"{signal.StrategyName}: {signal.Underlying} {signal.Direction}", signal.OiCatalystReason],
                UsedFallback: true,
                FallbackReason: ex.Message);
        }
    }

    public async Task<AiEnrichmentResult> ScoreScannerSignalAsync(
        string scannerId,
        ScannerCandidateResult candidate,
        SelectedContract contract,
        CancellationToken ct = default)
    {
        try
        {
            var raw = await _aiAgent.EnrichScannerCandidateAsync(scannerId, candidate, contract, ct);
            var normalized = Normalize(raw,
                fallbackRationale: $"Scanner: {scannerId} — {candidate.Explanation}");
            _logger.LogInformation(
                "[Workflow:AIScoring] Source=Scanner({Scanner}) Symbol={Symbol} Score={Score}/10 UsedFallback={Fallback}",
                scannerId, candidate.Symbol, normalized.ConfidenceScore, normalized.UsedFallback);
            return normalized;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "[Workflow:AIScoring] Scanner AI scoring failed for {Scanner}/{Symbol}; using safe fallback", scannerId, candidate.Symbol);
            var fallbackScore = ScannerSignalExecutor.ComputeConfidenceScore(
                candidate,
                candidate.ReferencePrice ?? contract.Ltp,
                candidate.StopLoss ?? contract.Ltp * (1m - contract.HardSlPct),
                candidate.Target1 ?? contract.Ltp * (1m + contract.HardSlPct * contract.TargetOneRrRatio));
            return new AiEnrichmentResult(
                true,
                fallbackScore,
                [$"Scanner: {scannerId}", candidate.Explanation],
                UsedFallback: true,
                FallbackReason: ex.Message);
        }
    }

    private static AiEnrichmentResult Normalize(AiEnrichmentResult result, string fallbackRationale)
    {
        var score = Math.Clamp(result.ConfidenceScore, 1, 10);
        var rationale = result.SummaryRationale
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Select(r => r.Trim())
            .Take(4)
            .ToList();
        if (rationale.Count == 0)
        {
            rationale.Add(fallbackRationale);
        }
        return result with { ConfidenceScore = score, SummaryRationale = rationale };
    }
}
