using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Agent;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Universal;
using TradingAgent.Execution;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class ConfidenceScoreTests
{
    [Fact]
    public void ScannerSignalExecutor_ComputeConfidenceScore_DifferentiatesStrongAndWeakSetups()
    {
        var now = DateTimeOffset.UtcNow;
        var strongScore = new SetupScore(82m, 0m, 65m, 85m, 90m, 80m, 100m, 0m, 95m, 78m, "Strong");
        var strong = new ScannerCandidateResult(
            Guid.NewGuid(), "1333", "RELIANCE", "LONG",
            1500m, 1495m, 1505m, 1480m, 1545m, 1580m, 2.25m,
            strongScore, null, default, "CONFIRMED_TRADE_CANDIDATE",
            "Strong breakout", [], [], [], "DhanHQ", DataQualityStatus.Valid, now);

        var weakScore = new SetupScore(50m, 0m, 45m, 25m, 35m, 48m, 100m, 20m, 55m, 48m, "Weak");
        var weak = new ScannerCandidateResult(
            Guid.NewGuid(), "9999", "ABC", "LONG",
            100m, 99m, 101m, 98m, 102m, 104m, 1.0m,
            weakScore, null, default, "CONFIRMED_TRADE_CANDIDATE",
            "Weak", [], [], [], "DhanHQ", DataQualityStatus.Provisional, now);

        var high = ScannerSignalExecutor.ComputeConfidenceScore(strong, 1500m, 1480m, 1545m);
        var low = ScannerSignalExecutor.ComputeConfidenceScore(weak, 100m, 98m, 102m);

        Assert.InRange(high, 8, 10);
        Assert.InRange(low, 1, 5);
        Assert.True(high > low);
    }

    [Fact]
    public void SemanticKernelEnrichmentAgent_ComputeDeterministicScore_ReflectsSetupQuality()
    {
        var now = new DateTime(2026, 12, 30, 5, 0, 0, DateTimeKind.Utc);
        var strongSignal = new SignalEvent(
            Guid.NewGuid(), "V_SQUEEZE", "NIFTY", "13", TradeDirection.LongCE,
            24000m, 23940m, 23950m, 23960m, 23970m, 23980m,
            8, 0.85m, 2.3m, 40m, 13.5m, -0.05m, "Bullish OI", now);

        var strongContract = new SelectedContract(
            "1", "NIFTYCE", "NIFTY", new DateOnly(2026, 12, 31), 1, 24000m,
            TradeDirection.LongCE, false, default(StrikeRegime),
            120m, 0.50m, 0.01m, -5m, 8m, 14m, 100000, 0.008m, 75, 1m, 1, 30, 0.10m, 0.25m, 2.2m, "ATM");

        var weakSignal = strongSignal with { Rvol = 1.0m, SqueezeBarsCount = 1, IndiaVix = 20m, Vix5DaySlope = 0.20m };
        var weakContract = strongContract with { Delta = 0.20m, BidAskSpreadPct = 0.05m, TargetOneRrRatio = 1.2m };

        var high = SemanticKernelEnrichmentAgent.ComputeDeterministicScore(strongSignal, strongContract);
        var low = SemanticKernelEnrichmentAgent.ComputeDeterministicScore(weakSignal, weakContract);

        Assert.InRange(high, 8, 10);
        Assert.InRange(low, 1, 5);
        Assert.True(high > low);
    }

    [Fact]
    public async Task SignalScoringWorkflow_NormalizesScoresAndHandlesAgentFailuresForStrategyAndScanner()
    {
        var now = new DateTime(2026, 12, 30, 5, 0, 0, DateTimeKind.Utc);
        var signal = new SignalEvent(
            Guid.NewGuid(), "V_SQUEEZE", "NIFTY", "13", TradeDirection.LongCE,
            24000m, 23940m, 23950m, 23960m, 23970m, 23980m,
            6, 0.80m, 1.9m, 40m, 14m, 0m, "OI supportive", now);
        var contract = new SelectedContract(
            "1", "NIFTYCE", "NIFTY", new DateOnly(2026, 12, 31), 1, 24000m,
            TradeDirection.LongCE, false, default(StrikeRegime),
            120m, 0.50m, 0.01m, -5m, 8m, 14m, 100000, 0.01m, 75, 1m, 1, 30, 0.10m, 0.25m, 2.0m, "ATM");

        var candidate = new ScannerCandidateResult(
            Guid.NewGuid(), "1333", "RELIANCE", "LONG",
            1500m, 1495m, 1505m, 1480m, 1545m, 1580m, 2.25m,
            new SetupScore(82m, 0m, 65m, 85m, 90m, 80m, 100m, 0m, 95m, 78m, "Strong"),
            null, default, "CONFIRMED_TRADE_CANDIDATE", "Breakout", [], [], [], "DhanHQ", DataQualityStatus.Valid, DateTimeOffset.UtcNow);

        var ai = Substitute.For<IAiEnrichmentAgent>();
        ai.EnrichAsync(signal, contract, Arg.Any<CancellationToken>())
            .Returns(new AiEnrichmentResult(true, 99, ["Strong momentum"], false));
        ai.EnrichScannerCandidateAsync("BREAKOUT", candidate, contract, Arg.Any<CancellationToken>())
            .Returns<AiEnrichmentResult>(_ => throw new InvalidOperationException("LLM unavailable"));

        var workflow = new SignalScoringWorkflow(ai, NullLogger<SignalScoringWorkflow>.Instance);

        var stratResult = await workflow.ScoreStrategySignalAsync(signal, contract);
        Assert.Equal(10, stratResult.ConfidenceScore);
        Assert.Single(stratResult.SummaryRationale);

        var scanResult = await workflow.ScoreScannerSignalAsync("BREAKOUT", candidate, contract);
        Assert.InRange(scanResult.ConfidenceScore, 8, 10);
        Assert.True(scanResult.UsedFallback);
        Assert.NotEmpty(scanResult.SummaryRationale);
    }

    [Fact]
    public async Task SemanticKernelEnrichmentAgent_EnrichScannerCandidateAsync_DisabledAiUsesDeterministicScore()
    {
        var agent = new SemanticKernelEnrichmentAgent(
            Options.Create(new AiOptions { Enabled = false }),
            Substitute.For<IPortfolioContextProvider>(),
            Substitute.For<IMarketContextProvider>(),
            Substitute.For<INewsContextProvider>(),
            NullLogger<SemanticKernelEnrichmentAgent>.Instance);

        var candidate = new ScannerCandidateResult(
            Guid.NewGuid(), "1333", "RELIANCE", "LONG",
            1500m, 1495m, 1505m, 1480m, 1545m, 1580m, 2.25m,
            new SetupScore(85m, 0m, 70m, 85m, 90m, 82m, 100m, 0m, 95m, 82m, "Strong"),
            null, default, "CONFIRMED_TRADE_CANDIDATE", "Strong breakout", [], [], [], "DhanHQ", DataQualityStatus.Valid, DateTimeOffset.UtcNow);
        var contract = new SelectedContract(
            "1333", "RELIANCE", "RELIANCE", new DateOnly(2026, 12, 30), 1, 1500m,
            TradeDirection.LongCE, false, default(StrikeRegime),
            1500m, 1m, 0m, 0m, 0m, 0m, 0, 0m, 1, 1m, 1, 60, 0.02m, 0.02m, 2.25m, "Scanner BREAKOUT");

        var result = await agent.EnrichScannerCandidateAsync("BREAKOUT", candidate, contract);
        Assert.True(result.UsedFallback);
        Assert.InRange(result.ConfidenceScore, 8, 10);
        Assert.NotEmpty(result.SummaryRationale);
    }
}
