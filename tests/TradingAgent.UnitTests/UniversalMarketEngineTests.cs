using Microsoft.Extensions.Options;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
using TradingAgent.Intelligence;
using TradingAgent.MarketData.Universal;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class UniversalMarketEngineTests
{
    [Fact]
    public void CentralRiskEngine_RejectsTwoLotsAndAllowsOneLotWhenWithinUnifiedCap()
    {
        var opts = Options.Create(new RiskOptions
        {
            CapitalInr = 20_000m,
            MaximumTotalLossPerTradeInr = 1_500m,
            PreferredOptionStopPoints = 20m,
            MinimumRewardRisk = 2.0m,
            BacktestCostPerLotRoundTripInr = 100m,
            MaxSlippagePct = 0.0m,
            IncludeChargesInRisk = true,
            IncludeSlippageInRisk = false
        });
        var engine = new CentralRiskEngine(opts);

        // Spec §15 illustration: 20 * 65 * 1 = 1300 gross + 100 charges = 1400 <= 1500
        var oneLot = engine.EvaluateOptionTrade(120m, 20m, 160m, 65, 1, true, true, true);
        Assert.Equal("CONFIRMED_TRADE_CANDIDATE", oneLot.Decision);
        Assert.Equal(1_400m, oneLot.TotalRiskInr);

        // 2 lots: 20 * 65 * 2 = 2600 + 200 = 2800 > 1500 -> NO_TRADE
        var twoLots = engine.EvaluateOptionTrade(120m, 20m, 160m, 65, 2, true, true, true);
        Assert.Equal("NO_TRADE", twoLots.Decision);
        Assert.NotEmpty(twoLots.RejectionReasons);

        // Stale/missing mandatory data -> NO_TRADE even with 1 lot
        var stale = engine.EvaluateOptionTrade(120m, 20m, 160m, 65, 1, false, true, true);
        Assert.Equal("NO_TRADE", stale.Decision);
    }

    [Fact]
    public void DataQualityService_BlocksStaleAndInvalidCandles()
    {
        var svc = new DataQualityService(Options.Create(new UniversalEngineOptions { MaxQuoteAgeSeconds = 60 }));
        var now = new DateTimeOffset(2026, 12, 29, 5, 0, 0, TimeSpan.Zero);

        var staleQuote = new NormalizedQuote("1", "INFY", "NSE", 1500, 1490, 1510, 1485, 1495, 1000, null, null, null, null, null,
            now.AddMinutes(-5), now, "DhanHQ", DataQualityStatus.Valid);
        Assert.Equal(DataQualityStatus.Stale, svc.EvaluateQuoteFreshness(staleQuote, now));

        var badCandles = new List<NormalizedCandle>
        {
            new("1", "INFY", "5m", now, now.AddMinutes(5), 100, 90, 110, 95, -10, "DhanHQ", DataQualityStatus.Valid)
        };
        var issues = svc.ValidateCandles(badCandles, "intraday");
        Assert.Contains(issues, i => i.Status == DataQualityStatus.Invalid);
        Assert.False(svc.IsTradeEligible(issues, allowPartial: true));
    }

    [Fact]
    public void NseTradingCalendar_RecognizesWeekendsAndHolidays()
    {
        var cal = new NseTradingCalendar(SystemClock.Instance);
        Assert.False(cal.IsTradingDay(new DateOnly(2026, 12, 25))); // Christmas
        Assert.False(cal.IsTradingDay(new DateOnly(2026, 12, 26))); // Saturday
        Assert.True(cal.IsTradingDay(new DateOnly(2026, 12, 28)));  // Monday
    }

    [Fact]
    public void NewsClassifier_TagsGeographyCategorySectorsAndSentiment()
    {
        var item = NewsClassifier.Classify(
            "RBI signals strong growth and potential rate cut supporting NIFTY BANK rally",
            "RBI Official",
            "https://www.rbi.org.in/example",
            "Inflation cools while domestic credit stays resilient.",
            DateTimeOffset.UtcNow,
            98m,
            NewsVerificationStatus.Fact,
            DateTimeOffset.UtcNow);

        Assert.Equal("India", item.Geography);
        Assert.Equal("Monetary Policy", item.Category);
        Assert.Contains("NIFTY BANK", item.AffectedSectors);
        Assert.True(item.SentimentScore > 60m);
        Assert.Equal(24, item.ContentHash.Length);
    }

    [Fact]
    public void RecoveryScoring_MarksMissingFundamentalsAsProvisionalWithoutFakePoints()
    {
        var tech = new TechnicalIndicatorSummary(
            105, 100, 98, 120, 102, 100, 52, 1.2m, 0.8m, 3, 22, 110, 95, 1.9m, 0.8m, 95, 108, 140, 95, 4, true, false, false, false);
        var (score, missing, _, provisional) = DerivativesAndBreadthAnalytics.Score52WeekRecovery(null, tech, null, null);

        Assert.True(provisional);
        Assert.Equal(0m, score.FundamentalScore);
        Assert.Contains("fundamentals (entire snapshot missing)", missing);
        Assert.True(score.DataCoveragePct < 50m);
    }

    [Fact]
    public void VolumeProfileAndSmc_ComputesPocAndFindsBullishFvg()
    {
        var start = new DateTimeOffset(2026, 12, 28, 3, 45, 0, TimeSpan.Zero);
        var candles = new List<NormalizedCandle>();
        decimal px = 24000m;
        for (var i = 0; i < 20; i++)
        {
            var jump = i == 10 ? 80m : 10m;
            candles.Add(new NormalizedCandle("13", "NIFTY", "5m", start.AddMinutes(i * 5), start.AddMinutes((i + 1) * 5),
                px, px + jump, px - 5, px + jump - 2, 1000 + i * 100, "DhanHQ", DataQualityStatus.Valid));
            px += jump;
        }

        var vp = VolumeProfileAndSmcAnalytics.ComputeVolumeProfile(candles, 12);
        Assert.True(vp.PointOfControl > 0);
        Assert.True(vp.ValueAreaHigh >= vp.ValueAreaLow);
        Assert.True(vp.IsOhlcvApproximation);

        var smc = VolumeProfileAndSmcAnalytics.DetectSmcStructures(candles, "5m");
        Assert.Contains(smc, s => s.ConceptType == "FVG" && s.Direction == "BULLISH");
    }
}
