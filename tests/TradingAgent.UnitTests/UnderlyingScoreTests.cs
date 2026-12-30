using TradingAgent.Analytics;
using TradingAgent.Domain.Universal;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class UnderlyingScoreTests
{
    [Fact]
    public void NormalizeUnderlyingSymbol_ExtractsBaseUnderlyingFromDerivatives()
    {
        Assert.Equal("NIFTY", UnderlyingScoreCalculator.NormalizeUnderlyingSymbol("NIFTY26DEC24000CE"));
        Assert.Equal("BANKNIFTY", UnderlyingScoreCalculator.NormalizeUnderlyingSymbol("BANKNIFTY26JANFUT"));
        Assert.Equal("RELIANCE", UnderlyingScoreCalculator.NormalizeUnderlyingSymbol("RELIANCE-EQ"));
        Assert.Equal("NIFTY", UnderlyingScoreCalculator.NormalizeUnderlyingSymbol("NIFTY 50"));
    }

    [Fact]
    public void Compute_CalculatesFundamentalTechnicalAndSentimentalScores()
    {
        var now = DateTimeOffset.UtcNow;
        var fund = new FundamentalSnapshot(
            "RELIANCE",
            DebtToEquity: 0.35m,
            InterestCoverage: 8m,
            OperatingCashFlowCr: 15000m,
            FreeCashFlowCr: 8000m,
            RocePct: 20m,
            RoePct: 21m,
            RevenueGrowthPct: 16m,
            ProfitGrowthPct: 18m,
            OperatingMarginPct: 19m,
            PeRatio: 22m,
            PbRatio: 2.5m,
            MarketCapCr: 1900000m,
            Week52High: 1600m,
            Week52Low: 1200m,
            Provider: "Test",
            Quality: DataQualityStatus.Valid,
            AsOfUtc: now);

        var tech = new TechnicalIndicatorSummary(
            LastClose: 1520m,
            Sma20: 1480m,
            Sma50: 1440m,
            Sma200: 1380m,
            Ema9: 1510m,
            Ema21: 1485m,
            Rsi14: 61m,
            Macd: 12m,
            MacdSignal: 8m,
            Atr14: 24m,
            Adx14: 28m,
            BbUpper: 1550m,
            BbLower: 1430m,
            Rvol: 1.7m,
            ClosingRangePosition: 0.8m,
            Support: 1450m,
            Resistance: 1550m,
            Week52High: 1600m,
            Week52Low: 1200m,
            RelativeReturnPct: 3m,
            IsHigherHighHigherLow: true,
            IsLowerHighLowerLow: false,
            BullishBreakout: true,
            BearishBreakdown: false);

        var news = new List<NewsIntelligenceItem>
        {
            new(Guid.NewGuid(), "RELIANCE posts strong quarterly profit", "Test", "https://example.com", null,
                now, now, null, "India", "Earnings", 90m, default, 82m, 10m, default,
                ["RELIANCE"], ["Energy"], [], "Positive", "Summary")
        };

        var result = UnderlyingScoreCalculator.Compute("RELIANCE", fund, tech, news, now);

        Assert.Equal("RELIANCE", result.Symbol);
        Assert.True(result.HasFundamentals);
        Assert.True(result.HasTechnicals);
        Assert.True(result.HasSentiment);
        Assert.InRange(result.FundamentalScore, 80m, 100m);
        Assert.InRange(result.TechnicalScore, 80m, 100m);
        Assert.Equal(82m, result.SentimentalScore);
        Assert.InRange(result.CompositeScore, 80m, 100m);
    }
}
