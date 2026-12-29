using Microsoft.Extensions.Options;
using Skender.Stock.Indicators;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Scanners;

public sealed record BacktestTradeDetail(
    int TradeNumber,
    string Direction,
    string EntryDate,
    string ExitDate,
    decimal EntryPrice,
    decimal StopLoss,
    decimal TargetPrice,
    decimal ExitPrice,
    int Quantity,
    decimal GrossPnlInr,
    decimal CostInr,
    decimal NetPnlInr,
    decimal RMultiple,
    string ExitReason);

public sealed record BacktestEquityPoint(
    string Date,
    decimal TradeNetPnlInr,
    decimal CumulativeNetPnlInr,
    decimal DrawdownInr);

public sealed record BacktestEngineResult(
    BacktestRunSummary Summary,
    string DataSource,
    string Interval,
    int BarsEvaluated,
    IReadOnlyList<BacktestTradeDetail> Trades,
    IReadOnlyList<BacktestEquityPoint> EquityCurve);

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
    /// Backwards-compatible aggregate summary wrapper.
    /// </summary>
    public async Task<(BacktestRunSummary? Summary, string? Error)> RunAsync(
        string scannerId,
        string symbol,
        int lookbackDays = 180,
        CancellationToken ct = default)
    {
        var (res, err) = await RunDetailedAsync(scannerId, symbol, lookbackDays, ct);
        return (res?.Summary, err);
    }

    /// <summary>
    /// No-look-ahead-bias historical backtester supporting VSQUEEZE, NSE_EOD, RECOVERY_52W, and BREAKOUT_MOMENTUM.
    /// Uses real provider candles (DhanHQ 5m/1d or NSE Bhavcopy MCP 1d fallback) and applies configured brokerage/slippage costs.
    /// Never fabricates prices or outcomes.
    /// </summary>
    public async Task<(BacktestEngineResult? Result, string? Error)> RunDetailedAsync(
        string scannerId,
        string symbol,
        int lookbackDays = 180,
        CancellationToken ct = default)
    {
        var strategyKey = scannerId.Trim().ToUpperInvariant();
        var cleanSymbol = symbol.Trim().ToUpperInvariant();
        var isVSqueeze = strategyKey is "VSQUEEZE" or "VSQUEEZEOPTIONSTRATEGY" or "V-SQUEEZE";

        string interval = "1d";
        IReadOnlyList<NormalizedCandle> candles = [];

        if (isVSqueeze)
        {
            // Prefer real 5m intraday candles when available (e.g. DhanHQ live/warm-up feed); otherwise clearly label 1d proxy.
            var intraday = await _data.GetHistoricalCandlesAsync(cleanSymbol, "5m", Math.Clamp(lookbackDays, 5, 30), ct);
            if (intraday.Count >= 35)
            {
                candles = intraday;
                interval = "5m";
            }
        }

        if (candles.Count < 35)
        {
            candles = await _data.GetHistoricalCandlesAsync(cleanSymbol, "1d", Math.Clamp(lookbackDays, 40, 730), ct);
            interval = "1d";
        }

        if (candles.Count < 35)
        {
            return (null, $"Insufficient real historical candles for {cleanSymbol} ({candles.Count} bars; need >=35). Check NSE Bhavcopy MCP connectivity or DhanHQ credentials.");
        }

        var ordered = candles.OrderBy(c => c.StartTimeUtc).ToList();
        var dataSource = ordered.Select(c => c.Provider).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "Unknown";

        var quotes = ordered.Select(c => new Quote
        {
            Date = c.StartTimeUtc.UtcDateTime,
            Open = c.Open,
            High = c.High,
            Low = c.Low,
            Close = c.Close,
            Volume = c.Volume
        }).ToList();

        // Precompute full indicator arrays causally (each index i only depends on [0..i]).
        var bbList = quotes.GetBollingerBands(20, 2.0).ToList();
        var kcList = quotes.GetKeltner(20, 1.5, 10).ToList();
        var ema20List = quotes.GetEma(20).ToList();
        var atr5List = quotes.GetAtr(5).ToList();

        var trades = new List<BacktestTradeDetail>();
        var equityCurve = new List<BacktestEquityPoint>();
        decimal peakEquity = 0m, equity = 0m, maxDd = 0m;
        var costPerTrade = _risk.BacktestCostPerLotRoundTripInr;
        var maxRiskBudget = Math.Max(1m, _risk.EffectiveMaxLossPerTradeInr);
        var maxHoldBars = interval == "5m" ? 12 : 5;
        var dateFormat = interval == "5m" ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd";

        // Walk strictly forward — decision at bar i uses ONLY bars [0..i].
        for (var i = 26; i < ordered.Count - 2; i++)
        {
            string? direction = null;
            decimal? customSl = null;
            decimal? customTarget = null;

            if (isVSqueeze)
            {
                var signal = EvaluateVSqueezeAtBar(ordered, bbList, kcList, ema20List, atr5List, i);
                if (signal is not null)
                {
                    direction = signal.Value.Direction;
                    customSl = signal.Value.StopLoss;
                    customTarget = signal.Value.Target;
                }
            }
            else
            {
                var window = ordered.Take(i + 1).ToList();
                var tech = SharedTechnicalAnalytics.Compute(window);
                var matched = strategyKey switch
                {
                    "RECOVERY_52W" => tech.Week52Low.HasValue
                                      && tech.LastClose <= tech.Week52Low.Value * 1.15m
                                      && (tech.Rsi14 ?? 50m) >= 40m
                                      && ordered[i].Close > ordered[i - 1].Close,
                    "BREAKOUT_MOMENTUM" => tech.BullishBreakout
                                           && (tech.Rvol >= 1.5m || ordered[i].Volume == 0),
                    _ => tech.Sma20.HasValue
                         && tech.LastClose > tech.Sma20.Value
                         && (tech.Rvol >= 1.2m || ordered[i].Volume == 0)
                         && (tech.Rsi14 ?? 55m) >= 50m
                         && (tech.Rsi14 ?? 55m) <= 78m
                };

                if (matched)
                {
                    direction = "LONG";
                }
            }

            if (direction is null) continue;

            // Enter at next bar's open (zero look-ahead bias).
            var entryBar = ordered[i + 1];
            var entry = entryBar.Open;
            if (entry <= 0m) continue;

            var isLong = direction == "LONG";
            var atrFallback = atr5List[i].Atr.HasValue && atr5List[i].Atr!.Value > 0
                ? (decimal)atr5List[i].Atr!.Value
                : entry * 0.015m;
            var riskUnit = customSl.HasValue
                ? Math.Max(entry * 0.004m, Math.Abs(entry - customSl.Value))
                : Math.Max(entry * 0.005m, 1.5m * atrFallback);

            var sl = Math.Round(isLong ? entry - riskUnit : entry + riskUnit, 2);
            var t1 = customTarget.HasValue
                ? Math.Round(customTarget.Value, 2)
                : Math.Round(isLong ? entry + (riskUnit * 2.0m) : entry - (riskUnit * 2.0m), 2);
            var qty = Math.Max(1, (int)Math.Floor(maxRiskBudget / Math.Max(0.5m, riskUnit)));

            var exitIdx = Math.Min(ordered.Count - 1, i + maxHoldBars);
            var exit = ordered[exitIdx].Close;
            var exitReason = "TIME_STOP";

            for (var j = i + 1; j <= exitIdx; j++)
            {
                var bar = ordered[j];
                if (isLong)
                {
                    if (bar.Low <= sl) { exit = sl; exitReason = "STOP_LOSS"; exitIdx = j; break; }
                    if (bar.High >= t1) { exit = t1; exitReason = "TARGET"; exitIdx = j; break; }
                }
                else
                {
                    if (bar.High >= sl) { exit = sl; exitReason = "STOP_LOSS"; exitIdx = j; break; }
                    if (bar.Low <= t1) { exit = t1; exitReason = "TARGET"; exitIdx = j; break; }
                }
            }

            var grossPnl = Math.Round((isLong ? exit - entry : entry - exit) * qty, 2);
            var netPnl = Math.Round(grossPnl - costPerTrade, 2);
            var rMult = riskUnit * qty > 0m ? Math.Round(netPnl / (riskUnit * qty), 2) : 0m;

            equity += netPnl;
            if (equity > peakEquity) peakEquity = equity;
            var dd = Math.Round(peakEquity - equity, 2);
            if (dd > maxDd) maxDd = dd;

            var entryDate = entryBar.StartTimeUtc.ToOffset(TimeSpan.FromMinutes(330)).ToString(dateFormat);
            var exitDate = ordered[exitIdx].StartTimeUtc.ToOffset(TimeSpan.FromMinutes(330)).ToString(dateFormat);

            trades.Add(new BacktestTradeDetail(
                trades.Count + 1, direction, entryDate, exitDate,
                Math.Round(entry, 2), sl, t1, Math.Round(exit, 2),
                qty, grossPnl, costPerTrade, netPnl, rMult, exitReason));

            equityCurve.Add(new BacktestEquityPoint(exitDate, netPnl, Math.Round(equity, 2), dd));

            // Cooldown past exit bar to prevent overlapping duplicate trades.
            i = Math.Max(i, exitIdx);
        }

        var wins = trades.Where(t => t.NetPnlInr > 0m).ToList();
        var losses = trades.Where(t => t.NetPnlInr <= 0m).ToList();
        var grossProfit = wins.Sum(t => t.NetPnlInr);
        var grossLoss = Math.Abs(losses.Sum(t => t.NetPnlInr));
        var totalNet = Math.Round(trades.Sum(t => t.NetPnlInr), 2);
        var winRate = trades.Count > 0 ? Math.Round(wins.Count * 100m / trades.Count, 1) : 0m;
        var pf = grossLoss > 0m ? Math.Round(grossProfit / grossLoss, 2) : (grossProfit > 0m ? 99m : 0m);
        var expectancy = trades.Count > 0 ? Math.Round(totalNet / trades.Count, 2) : 0m;
        var ror = trades.Count > 0 ? Math.Round(totalNet / maxRiskBudget * 100m, 1) : 0m;
        var fpr = trades.Count > 0 ? Math.Round(losses.Count * 100m / trades.Count, 1) : 0m;

        var assumptions = isVSqueeze
            ? (interval == "5m"
                ? $"Source={dataSource} (5m real intraday). TTM Squeeze(20,2/1.5) + EMA20 + close quality, next-bar open entry, structural SL, 2R target, max {maxHoldBars}-bar hold. Zero look-ahead bias."
                : $"Source={dataSource} (1d Bhavcopy/daily TTM Squeeze proxy — 5m intraday unavailable). No OI gate applied on daily bars. Next-bar open entry, structural SL, 2R target, max {maxHoldBars}-day hold. Zero look-ahead bias.")
            : $"Source={dataSource} ({interval}). Strategy={strategyKey}, next-bar open entry, 1.5x ATR SL, 2.0R target, max {maxHoldBars}-bar hold. Zero look-ahead bias. Unadjusted Bhavcopy prices when NSE MCP used.";

        var summary = new BacktestRunSummary(
            Guid.NewGuid(),
            strategyKey,
            cleanSymbol,
            "2.0.0",
            DateOnly.FromDateTime(ordered[0].StartTimeUtc.UtcDateTime),
            DateOnly.FromDateTime(ordered[^1].StartTimeUtc.UtcDateTime),
            trades.Count,
            wins.Count,
            losses.Count,
            winRate,
            pf,
            expectancy,
            Math.Round(maxDd, 2),
            totalNet,
            ror,
            fpr,
            costPerTrade,
            assumptions,
            new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero));

        try { await _repo.SaveBacktestRunAsync(summary, ct); } catch { /* non-fatal if DB offline */ }

        return (new BacktestEngineResult(summary, dataSource, interval, ordered.Count, trades, equityCurve), null);
    }

    private static (string Direction, decimal StopLoss, decimal Target)? EvaluateVSqueezeAtBar(
        IReadOnlyList<NormalizedCandle> ordered,
        IReadOnlyList<BollingerBandsResult> bbList,
        IReadOnlyList<KeltnerResult> kcList,
        IReadOnlyList<EmaResult> ema20List,
        IReadOnlyList<AtrResult> atr5List,
        int idx)
    {
        var bar = ordered[idx];
        var range = bar.High - bar.Low;
        if (range <= 0m) return null;

        // Detect >= 2 consecutive squeeze bars inside last 6 bars (adapted cleanly for both 5m & daily index bars).
        var start = Math.Max(0, idx - 6);
        int run = 0, maxRun = 0;
        decimal sqHigh = decimal.MinValue, sqLow = decimal.MaxValue;
        for (var k = start; k < idx; k++)
        {
            var bb = bbList[k];
            var kc = kcList[k];
            if (bb.UpperBand is null || bb.LowerBand is null || kc.UpperBand is null || kc.LowerBand is null)
            {
                run = 0;
                continue;
            }

            if (bb.UpperBand.Value < kc.UpperBand.Value && bb.LowerBand.Value > kc.LowerBand.Value)
            {
                run++;
                if (run > maxRun) maxRun = run;
                if (ordered[k].High > sqHigh) sqHigh = ordered[k].High;
                if (ordered[k].Low < sqLow) sqLow = ordered[k].Low;
            }
            else
            {
                run = 0;
            }
        }

        if (maxRun < 2 || sqHigh == decimal.MinValue || sqLow == decimal.MaxValue) return null;

        var ema20Val = ema20List[idx].Ema;
        if (!ema20Val.HasValue) return null;
        var ema20 = (decimal)ema20Val.Value;

        // Volume check only when upstream series actually carries volume (indices on Bhavcopy may omit volume).
        var priorVols = ordered.Skip(Math.Max(0, idx - 20)).Take(20).Select(c => (decimal)c.Volume).ToList();
        var avgVol = priorVols.Count > 0 ? priorVols.Average() : 0m;
        if (avgVol > 0m && bar.Volume > 0 && bar.Volume / avgVol < 1.3m) return null;

        var closeRatio = (bar.Close - bar.Low) / range;
        var atr5 = atr5List[idx].Atr.HasValue ? (decimal)atr5List[idx].Atr!.Value : bar.Close * 0.012m;

        if (bar.Close > ema20 && bar.Close > sqHigh && closeRatio >= 0.65m)
        {
            var sl = Math.Min(bar.Low, bar.Close - atr5 * 1.2m);
            var risk = Math.Max(bar.Close * 0.004m, bar.Close - sl);
            return ("LONG", sl, bar.Close + risk * 2.0m);
        }

        if (bar.Close < ema20 && bar.Close < sqLow && closeRatio <= 0.35m)
        {
            var sl = Math.Max(bar.High, bar.Close + atr5 * 1.2m);
            var risk = Math.Max(bar.Close * 0.004m, sl - bar.Close);
            return ("SHORT", sl, bar.Close - risk * 2.0m);
        }

        return null;
    }
}
