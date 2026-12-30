using System.Collections.Concurrent;
using TradingAgent.Analytics;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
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
    private readonly ConcurrentDictionary<string, (DateTimeOffset ExpiresUtc, UnderlyingScoreBreakdown Score)> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _concurrency = new(6, 6);

    public UnderlyingScoringService(IScannerDataAccessor data, IClock clock)
    {
        _data = data;
        _clock = clock;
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
            IReadOnlyList<NewsIntelligenceItem> news = [];

            try { candles = await _data.GetHistoricalCandlesAsync(norm, "1d", 90, ct); } catch { }
            try { fundamentals = await _data.GetFundamentalsAsync(norm, ct); } catch { }
            try { news = await _data.GetRecentNewsAsync(40, ct); } catch { }

            var tech = candles.Count > 0 ? SharedTechnicalAnalytics.Compute(candles) : null;
            var breakdown = UnderlyingScoreCalculator.Compute(norm, fundamentals, tech, news, nowUtc);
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
