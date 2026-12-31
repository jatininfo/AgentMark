using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Models;
using TradingAgent.Execution;
using TradingAgent.Domain.Interfaces;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class AiGateEvaluatorTests
{
    private static AiPerformanceSnapshot Feedback(decimal calibratedScore, int samples = 25) =>
        new(samples, 60m, 100m, calibratedScore, "calibrated");

    private static AiEnrichmentResult Ai(
        int score = 8,
        bool approved = true,
        bool fallback = false,
        AiAlignment alignment = AiAlignment.Aligned) =>
        new(true, score, ["rationale"], fallback, null, approved, alignment);

    [Fact]
    public void BlockOnReject_BlocksBelowMinimumScore()
    {
        var options = new RiskOptions { AiApprovalMode = AiApprovalMode.BlockOnReject, MinimumAiConfidenceScore = 7 };

        var result = new AiGateEvaluator().Evaluate(Ai(score: 6), Feedback(6m), options);

        Assert.False(result.Allowed);
        Assert.Contains("below", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Advisory_DoesNotBlockRejectedOrLowScoreAi()
    {
        var options = new RiskOptions { AiApprovalMode = AiApprovalMode.Advisory, MinimumAiConfidenceScore = 9 };

        var result = new AiGateEvaluator().Evaluate(Ai(score: 3, approved: false), Feedback(3m), options);

        Assert.True(result.Allowed);
        Assert.Equal(AiApprovalMode.Advisory, result.Mode);
    }

    [Fact]
    public void MandatoryMode_BlocksFallbackWhenConfigured()
    {
        var options = new RiskOptions { AiApprovalMode = AiApprovalMode.RequireApproval, BlockOnAiFallback = true };

        var result = new AiGateEvaluator().Evaluate(Ai(fallback: true), Feedback(9m), options);

        Assert.False(result.Allowed);
        Assert.Contains("fallback", result.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DisagreementGate_BlocksOnlyWhenEnabled()
    {
        var evaluator = new AiGateEvaluator();
        var ai = Ai(alignment: AiAlignment.Disagree);
        var enabled = new RiskOptions { AiApprovalMode = AiApprovalMode.BlockOnReject, EnableAiDisagreementGate = true };
        var disabled = new RiskOptions { AiApprovalMode = AiApprovalMode.BlockOnReject, EnableAiDisagreementGate = false };

        Assert.False(evaluator.Evaluate(ai, Feedback(9m), enabled).Allowed);
        Assert.True(evaluator.Evaluate(ai, Feedback(9m), disabled).Allowed);
    }

    [Fact]
    public void DisabledMode_AllowsSignalRegardlessOfAiResult()
    {
        var options = new RiskOptions { AiApprovalMode = AiApprovalMode.Disabled, MinimumAiConfidenceScore = 10 };

        var result = new AiGateEvaluator().Evaluate(Ai(score: 1, approved: false, fallback: true), Feedback(1m), options);

        Assert.True(result.Allowed);
        Assert.Equal(AiApprovalMode.Disabled, result.Mode);
    }
}
