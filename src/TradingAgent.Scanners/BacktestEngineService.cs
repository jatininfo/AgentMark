using Microsoft.Extensions.Options;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Scanners;

public sealed class BacktestEngineService
{
    private readonly IScannerDataAccessor _data;
    private readonly IUniversalRepository _repo;
    private readonly RiskOptions _risk;
    private readonly IClock _clock;

    public BacktestEngineService(IScannerDataAccessor data, IUniversalRepository repo, IOptions<RiskOptions> risk, IClock clock)
    {
        _data = data; _repo = repo; _risk = risk.Value; _clock = clock;
    }

    /// <summary>
    /// No-look-ahead-bias historical backtester for scanner rules using real provider candles.
    /// Applies configured brokerage/slippage costs honestly; never fabricates data.
    /// </summary>
    public async Task<(BacktestRunSummary? Summary, string? Error)> RunAsync(
        string scannerId,
        string symbol,
        int lookbackDays = 180,
        CancellationToken ct = default)
    {
        var candles = await _data.GetHistoricalCandlesAsync(symbol, "1d", Math.Clamp(lookbackDays, 40, 730), ct);
        if (candles.Count < 35)
        {
            return (null, $"Insufficient real historical candles for {symbol} ({candles.Count} bars; need >=35). Configure DhanHQ credentials and try again.");
        }

        var ordered = candles.OrderBy(c => c.StartTimeUtc).ToList();
        var trades = new List<decimal>();
        decimal peakEquity = 0m, equity = 0m, maxDd = 0m;
        var costPerTrade = _risk.BacktestCostPerLotRoundTripInr;

        // Walk strictly forward — decision at bar i uses ONLY bars [0..i]
        for (var i = 25; i < ordered.Count - 5; i++)
        {
            var window = ordered.Take(i + 1).ToList();
            var tech = SharedTechnicalAnalytics.Compute(window);
            var bull = scannerId.Equals("RECOVERY_52W", StringComparison.OrdinalIgnoreCase)
                ? tech.Week52Low.HasValue && tech.LastClose <= tech.Week52Low.Value * 1.15m && (tech.Rsi14 ?? 50) >= 40
                : tech.Sma20.HasValue && tech.LastClose > tech.Sma20.Value && tech.Rvol >= 1.2m;

            if (!bull) continue;

            // Enter at next bar's open (zero look-ahead) and hold up to 5 sessions with SL/T1 check
            var entryBar = ordered[i + 1];
            var entry = entryBar.Open;
            var atr = tech.Atr14 ?? entry * 0.015m;
            var sl = entry - 1.5m * atr;
            var t1 = entry + 3.0m * atr;
            var qty = Math.Max(1, (int)Math.Floor(_risk.EffectiveMaxLossPerTradeInr / Math.Max(0.5m, entry - sl)));
            var exit = ordered[Math.Min(ordered.Count - 1, i + 5)].Close;

            for (var j = i + 1; j <= Math.Min(ordered.Count - 1, i + 5); j++)
            {
                if (ordered[j].Low <= sl) { exit = sl; break; }
                if (ordered[j].High >= t1) { exit = t1; break; }
            }

            var netPnl = Math.Round((exit - entry) * qty - costPerTrade, 2);
            trades.Add(netPnl);
            equity += netPnl;
            if (equity > peakEquity) peakEquity = equity;
            var dd = peakEquity - equity;
            if (dd > maxDd) maxDd = dd;
            i += 4; // cooldown
        }

        var wins = trades.Where(t => t > 0).ToList();
        var losses = trades.Where(t => t <= 0).ToList();
        var grossProfit = wins.Sum();
        var grossLoss = Math.Abs(losses.Sum());
        var totalNet = Math.Round(trades.Sum(), 2);
        var winRate = trades.Count > 0 ? Math.Round(wins.Count * 100m / trades.Count, 1) : 0m;
        var pf = grossLoss > 0 ? Math.Round(grossProfit / grossLoss, 2) : (grossProfit > 0 ? 99m : 0m);
        var expectancy = trades.Count > 0 ? Math.Round(totalNet / trades.Count, 2) : 0m;
        var maxLossBudget = Math.Max(1m, _risk.EffectiveMaxLossPerTradeInr);
        var ror = trades.Count > 0 ? Math.Round(totalNet / maxLossBudget * 100m, 1) : 0m;
        var fpr = trades.Count > 0 ? Math.Round(losses.Count * 100m / trades.Count, 1) : 0m;

        var summary = new BacktestRunSummary(
            Guid.NewGuid(), scannerId.ToUpperInvariant(), symbol.ToUpperInvariant(), "1.0.0",
            DateOnly.FromDateTime(ordered[0].StartTimeUtc.UtcDateTime),
            DateOnly.FromDateTime(ordered[^1].StartTimeUtc.UtcDateTime),
            trades.Count, wins.Count, losses.Count, winRate, pf, expectancy,
            Math.Round(maxDd, 2), totalNet, ror, fpr, costPerTrade,
            "Next-bar open entry, 1.5x ATR SL, 3.0x ATR T1, max 5-session hold, zero look-ahead bias.",
            new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero));

        try { await _repo.SaveBacktestRunAsync(summary, ct); } catch { /* non-fatal if DB offline */ }
        return (summary, null);
    }
}
