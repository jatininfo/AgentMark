using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Execution;

public sealed class AiGateEvaluator : IAiGateEvaluator
{
    public AiGateDecision Evaluate(AiEnrichmentResult aiResult, AiPerformanceSnapshot feedback, RiskOptions options)
    {
        var rawScore = Math.Clamp(aiResult.ConfidenceScore, 1, 10);
        var minimum = Math.Clamp(options.MinimumAiConfidenceScore, 1, 10);
        var calibrated = Math.Clamp(feedback.CalibratedScore, 1m, 10m);
        var disagreement = aiResult.Alignment == AiAlignment.Disagree;
        var mandatory = options.AiApprovalMode is AiApprovalMode.BlockOnReject or AiApprovalMode.RequireApproval;

        if (options.AiApprovalMode == AiApprovalMode.Disabled)
            return Decision(true, options.AiApprovalMode, rawScore, calibrated, minimum, aiResult, feedback, false, "AI gate disabled.");
        if (mandatory && options.BlockOnAiFallback && aiResult.UsedFallback)
            return Decision(false, options.AiApprovalMode, rawScore, calibrated, minimum, aiResult, feedback, disagreement, "Blocked: AI evaluation used deterministic fallback.");
        if (mandatory && options.EnableAiDisagreementGate && disagreement)
            return Decision(false, options.AiApprovalMode, rawScore, calibrated, minimum, aiResult, feedback, true, "Blocked: AI assessment disagrees with the deterministic signal direction.");
        if (mandatory && calibrated < minimum)
            return Decision(false, options.AiApprovalMode, rawScore, calibrated, minimum, aiResult, feedback, disagreement, $"Blocked: calibrated AI confidence {calibrated:0.##}/10 is below the required {minimum}/10.");
        if (mandatory && !aiResult.ApprovedForExecution)
            return Decision(false, options.AiApprovalMode, rawScore, calibrated, minimum, aiResult, feedback, disagreement, "Blocked: AI did not approve execution.");

        return Decision(true, options.AiApprovalMode, rawScore, calibrated, minimum, aiResult, feedback, disagreement,
            options.AiApprovalMode == AiApprovalMode.Advisory ? "AI gate advisory; deterministic gates remain authoritative." : "AI gate passed.");
    }

    private static AiGateDecision Decision(bool allowed, AiApprovalMode mode, int rawScore, decimal calibrated,
        int minimum, AiEnrichmentResult ai, AiPerformanceSnapshot feedback, bool disagreement, string reason) => new(
        allowed, mode, rawScore, calibrated, minimum, ai.ApprovedForExecution, ai.UsedFallback,
        ai.Alignment, disagreement, feedback.SampleCount, reason);
}
