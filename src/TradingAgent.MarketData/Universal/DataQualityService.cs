using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Universal;

namespace TradingAgent.MarketData.Universal;

public sealed class DataQualityService : IDataQualityService
{
    private readonly UniversalEngineOptions _options;

    public DataQualityService(IOptions<UniversalEngineOptions> options)
    {
        _options = options.Value;
    }

    public DataQualityStatus EvaluateQuoteFreshness(NormalizedQuote? quote, DateTimeOffset nowUtc, int? maxAgeSeconds = null)
    {
        if (quote is null) return DataQualityStatus.Missing;
        if (quote.LastTradedPrice <= 0m) return DataQualityStatus.Invalid;
        if (quote.Quality is DataQualityStatus.Invalid or DataQualityStatus.Missing) return quote.Quality;

        var maxAge = maxAgeSeconds ?? _options.MaxQuoteAgeSeconds;
        var age = (nowUtc - quote.ExchangeTimestampUtc).TotalSeconds;
        if (age < -120) return DataQualityStatus.Invalid; // implausible future timestamp
        if (age > maxAge) return DataQualityStatus.Stale;
        return DataQualityStatus.Valid;
    }

    public DataQualityStatus EvaluateTimestampFreshness(DateTimeOffset? timestampUtc, DateTimeOffset nowUtc, int maxAgeSeconds)
    {
        if (!timestampUtc.HasValue) return DataQualityStatus.Missing;
        var age = (nowUtc - timestampUtc.Value).TotalSeconds;
        if (age < -120) return DataQualityStatus.Invalid;
        return age > maxAgeSeconds ? DataQualityStatus.Stale : DataQualityStatus.Valid;
    }

    public IReadOnlyList<DataQualityIssue> ValidateCandles(IReadOnlyList<NormalizedCandle> candles, string datasetName)
    {
        var issues = new List<DataQualityIssue>();
        if (candles.Count == 0)
        {
            issues.Add(new DataQualityIssue(datasetName, DataQualityStatus.Missing, "No candles available from configured providers."));
            return issues;
        }

        var invalidOhlc = 0;
        var negativeVol = 0;
        var duplicates = 0;
        var seen = new HashSet<DateTimeOffset>();

        foreach (var c in candles)
        {
            if (c.High < c.Low || c.Open <= 0m || c.Close <= 0m || c.High < Math.Max(c.Open, c.Close) || c.Low > Math.Min(c.Open, c.Close))
                invalidOhlc++;
            if (c.Volume < 0)
                negativeVol++;
            if (!seen.Add(c.StartTimeUtc))
                duplicates++;
        }

        if (invalidOhlc > 0)
            issues.Add(new DataQualityIssue(datasetName, DataQualityStatus.Invalid, $"{invalidOhlc} candle(s) failed OHLC sanity checks.", candles[^1].EndTimeUtc, candles[^1].Provider));
        if (negativeVol > 0)
            issues.Add(new DataQualityIssue(datasetName, DataQualityStatus.Invalid, $"{negativeVol} candle(s) contain negative volume.", candles[^1].EndTimeUtc, candles[^1].Provider));
        if (duplicates > 0)
            issues.Add(new DataQualityIssue(datasetName, DataQualityStatus.Partial, $"{duplicates} duplicate candle timestamp(s) detected.", candles[^1].EndTimeUtc, candles[^1].Provider));

        return issues;
    }

    public bool IsTradeEligible(IReadOnlyList<DataQualityIssue> issues, bool allowPartial)
    {
        foreach (var issue in issues)
        {
            if (issue.Status is DataQualityStatus.Invalid or DataQualityStatus.Missing or DataQualityStatus.Stale or DataQualityStatus.Conflicted)
                return false;
            if (!allowPartial && issue.Status is DataQualityStatus.Partial or DataQualityStatus.Provisional)
                return false;
        }

        return true;
    }
}
