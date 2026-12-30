using System.Collections.Concurrent;
using TradingAgent.Analytics;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
using TradingAgent.Intelligence;
using TradingAgent.Scanners;

namespace TradingAgent.Host.Services;

public interface IUnderlyingScoringService
{
    Task<UnderlyingScoreBreakdown> GetScoreAsync(string symbol, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, UnderlyingScoreBreakdown>> GetScoresAsync(IEnumerable<string> symbols, CancellationToken ct = default);
}

public sealed class UnderlyingScoringService : IUnderlyingScoringService
{
    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    private readonly PublicYahooFinanceClient? _yahoo;
    private readonly PublicSentimentClient? _publicSentiment;
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresUtc, UnderlyingScoreBreakdown Score)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _concurrency = new(6, 6);

    public UnderlyingScoringService(
        IScannerDataAccessor data,
        IClock clock,
        PublicYahooFinanceClient? yahoo = null,
        PublicSentimentClient? publicSentiment = null)
    {
        _data = data;
        _clock = clock;
        _yahoo = yahoo;
        _publicSentiment = publicSentiment;
    }

    public async Task<UnderlyingScoreBreakdown> GetScoreAsync(string symbol, CancellationToken ct = default)
    {
        var norm = UnderlyingScoreCalculator.NormalizeUnderlyingSymbol(symbol);
        if (string.IsNullOrWhiteSpace(norm))
        {
            return UnderlyingScoreCalculator.Compute(symbol, null, null, null, new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero));
        }

        var nowUtc = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        if (_cache.TryGetValue(norm, out var cached) && cached.ExpiresUtc > nowUtc)
        {
            return cached.Score;
        }

        await _concurrency.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(norm, out cached) && cached.ExpiresUtc > nowUtc)
            {
                return cached.Score;
            }

            IReadOnlyList<NormalizedCandle> candles = [];
            FundamentalSnapshot? fundamentals = null;
            MacroSnapshot? macro = null;
            IReadOnlyList<NewsIntelligenceItem> news = [];
            decimal? gdeltTone = null;
            decimal? pcr = null;
            decimal? indiaVix = null;
            decimal? fiiNetCr = null;

            try { candles = await _data.GetHistoricalCandlesAsync(norm, "1d", 90, ct); } catch { }
            if (candles.Count == 0 && _yahoo is not null)
            {
                try
                {
                    var chart = await _yahoo.GetDailyChartAsync(norm, ct);
                    candles = chart.Candles;
                }
                catch { }
            }

            try { fundamentals = await _data.GetFundamentalsAsync(norm, ct); } catch { }
            try { macro = await _data.GetLatestMacroAsync(ct); } catch { }
            try { news = await _data.GetRecentNewsAsync(40, ct); } catch { }

            if (_publicSentiment is not null)
            {
                try
                {
                    var (pubNews, tone) = await _publicSentiment.GetSymbolSentimentAsync(norm, ct);
                    if (pubNews.Count > 0)
                    {
                        news = pubNews.Concat(news).ToList();
                    }
                    gdeltTone = tone;
                }
                catch { }
            }

            try
            {
                var chain = await _data.GetLatestOptionChainAsync(norm, ct);
                if (chain is not null && chain.Strikes.Count > 0)
                {
                    var ceOi = chain.Strikes.Where(s => s.OptionType == OptionType.Call).Sum(s => (decimal)s.OpenInterest);
                    var peOi = chain.Strikes.Where(s => s.OptionType == OptionType.Put).Sum(s => (decimal)s.OpenInterest);
                    if (ceOi > 0m) pcr = Math.Round(peOi / ceOi, 2);
                }
            }
            catch { }

            try
            {
                var vixState = _data.GetVixState();
                if (vixState.CurrentVix > 0m) indiaVix = vixState.CurrentVix;
            }
            catch { }

            try
            {
                var fii = await _data.GetLatestFiiDiiAsync(ct);
                if (fii is not null) fiiNetCr = fii.FiiNetCr;
            }
            catch { }

            var tech = candles.Count > 0 ? SharedTechnicalAnalytics.Compute(candles) : null;
            var breakdown = UnderlyingScoreCalculator.Compute(
                norm,
                fundamentals,
                tech,
                news,
                nowUtc,
                macro: macro,
                putCallRatio: pcr,
                indiaVix: indiaVix,
                fiiNetCr: fiiNetCr,
                gdeltToneScore: gdeltTone);

            _cache[norm] = (nowUtc.AddMinutes(3), breakdown);
            return breakdown;
        }
        finally
        {
            _concurrency.Release();
        }
    }

    public async Task<IReadOnlyDictionary<string, UnderlyingScoreBreakdown>> GetScoresAsync(IEnumerable<string> symbols, CancellationToken ct = default)
    {
        var normalized = symbols
            .Select(UnderlyingScoreCalculator.NormalizeUnderlyingSymbol)
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(60)
            .ToArray();

        var results = new ConcurrentDictionary<string, UnderlyingScoreBreakdown>(StringComparer.OrdinalIgnoreCase);
        await Task.WhenAll(normalized.Select(async sym =>
        {
            var score = await GetScoreAsync(sym, ct);
            results[sym] = score;
        }));
        return results;
    }
}
