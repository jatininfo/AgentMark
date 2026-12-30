using TradingAgent.Analytics;
using TradingAgent.Domain.Universal;
using TradingAgent.Intelligence;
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
    public void ClassifyAsset_AppliesSpecWeightsForStockOptionAndCommodity()
    {
        var now = DateTimeOffset.UtcNow;
        var macro = new MacroSnapshot(24000m, 0.5m, 0.6m, 0.4m, 0.1m, 0.1m, 84.5m, -0.2m, 74m, 70m, 4.1m, 6.8m, "Test", DataQualityStatus.Valid, now);

        var stock = UnderlyingScoreCalculator.Compute("RELIANCE", null, null, null, now);
        Assert.Equal("SwingStock", stock.AssetClass);
        Assert.Equal("T:35% / F:45% / S:20%", stock.Weights);

        var opt = UnderlyingScoreCalculator.Compute("NIFTY", null, null, null, now, macro: macro, putCallRatio: 1.2m, indiaVix: 12.5m);
        Assert.Equal("IntradayOption", opt.AssetClass);
        Assert.Equal("T:60% / F:10% / S:30%", opt.Weights);
        Assert.True(opt.HasFundamentals);
        Assert.True(opt.HasSentiment);

        var comm = UnderlyingScoreCalculator.Compute("GOLD", null, null, null, now, macro: macro, gdeltToneScore: 68m);
        Assert.Equal("Commodity", comm.AssetClass);
        Assert.Equal("T:40% / F:35% / S:25%", comm.Weights);
        Assert.True(comm.HasFundamentals);
        Assert.Equal(68m, comm.SentimentalScore);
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

    [Fact]
    public void PublicDataParsers_ParseScreenerYahooGoogleNewsAndGdelt()
    {
        var now = DateTimeOffset.UtcNow;

        var screenerHtml = """
            <ul id="top-ratios">
              <li><span class="name">Market Cap</span><span class="nowrap value">₹ <span class="number">19,50,000</span> Cr.</span></li>
              <li><span class="name">Current Price</span><span class="nowrap value">₹ <span class="number">1,500</span></span></li>
              <li><span class="name">High / Low</span><span class="nowrap value">₹ <span class="number">1,600</span> / <span class="number">1,200</span></span></li>
              <li><span class="name">Stock P/E</span><span class="nowrap value"><span class="number">24.5</span></span></li>
              <li><span class="name">Book Value</span><span class="nowrap value">₹ <span class="number">600</span></span></li>
              <li><span class="name">ROCE</span><span class="nowrap value"><span class="number">18.2</span> %</span></li>
              <li><span class="name">ROE</span><span class="nowrap value"><span class="number">16.4</span> %</span></li>
            </ul>
            """;
        var fund = PublicFundamentalsProvider.ParseScreenerHtml("RELIANCE", screenerHtml, now);
        Assert.NotNull(fund);
        Assert.Equal(24.5m, fund!.PeRatio);
        Assert.Equal(18.2m, fund.RocePct);
        Assert.Equal(16.4m, fund.RoePct);
        Assert.Equal(2.5m, fund.PbRatio);

        var yahooJson = """
            {"chart":{"result":[{"meta":{"fiftyTwoWeekHigh":2500.0,"fiftyTwoWeekLow":2100.0},"timestamp":[1735500000],"indicators":{"quote":[{"open":[2400],"high":[2450],"low":[2390],"close":[2440],"volume":[123456]}]}}]}}
            """;
        var (candles, h52, l52) = PublicYahooFinanceClient.ParseChartJson("GOLD", yahooJson);
        Assert.Single(candles);
        Assert.Equal(2440m, candles[0].Close);
        Assert.Equal(2500m, h52);
        Assert.Equal(2100m, l52);

        var rssXml = """
            <rss><channel>
              <item><title>RELIANCE posts record profit surge</title><link>https://example.com/1</link><source>Mint</source></item>
            </channel></rss>
            """;
        var news = PublicSentimentClient.ParseGoogleNewsRss("RELIANCE", rssXml, now);
        Assert.Single(news);
        Assert.Contains("RELIANCE", news[0].AffectedEntities);
        Assert.True(news[0].SentimentScore > 50m);

        var gdeltJson = """{"tonechart":[{"bin":2.0,"count":10},{"bin":4.0,"count":10}]}""";
        var tone = PublicSentimentClient.ParseGdeltToneJson(gdeltJson);
        Assert.Equal(65.0m, tone);
    }
}
