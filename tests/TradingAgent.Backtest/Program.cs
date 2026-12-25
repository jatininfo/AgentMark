using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TradingAgent.DhanClient;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.MarketData;
using TradingAgent.Strategies;

namespace TradingAgent.Backtest;

public sealed record BacktestTrade(
    DateTime EntryUtc,
    DateTime ExitUtc,
    TradeDirection Direction,
    decimal EntryFutures,
    decimal ExitFutures,
    decimal EntryOption,
    decimal ExitOption,
    int Lots,
    int LotSize,
    decimal GrossPnlInr,
    decimal TransactionCostInr,
    decimal NetPnlInr,
    ExitReason ExitReason);

public sealed record BacktestReport(
    int TotalTrades,
    int Wins,
    int Losses,
    int TimeStopExits,
    decimal WinRatePct,
    decimal ProfitFactor,
    decimal TimeStopRatioPct,
    decimal GrossPnlInr,
    decimal TotalCostsInr,
    decimal NetPnlInr,
    bool PassesProfitFactor,
    bool PassesWinRate,
    bool PassesTimeStopRatio)
{
    public bool PassesAllBenchmarks => PassesProfitFactor && PassesWinRate && PassesTimeStopRatio;
}

public sealed class BacktestEngine
{
    private readonly StrategyOptions _strategyOpt;
    private readonly RiskOptions _riskOpt;
    private readonly int _lotSize;

    public BacktestEngine(StrategyOptions strategyOpt, RiskOptions riskOpt, int lotSize = 65)
    {
        _strategyOpt = strategyOpt;
        _riskOpt = riskOpt;
        _lotSize = lotSize;
    }

    public BacktestReport Run(
        IReadOnlyList<Candle> futuresCandles5m,
        IReadOnlyList<Candle> callOptionCandles5m,
        IReadOnlyList<Candle> putOptionCandles5m,
        decimal assumedVix = 14.0m,
        decimal assumedVix5dSlope = 0.5m)
    {
        var ceMap = callOptionCandles5m.ToDictionary(c => c.OpenTimeUtc);
        var peMap = putOptionCandles5m.ToDictionary(c => c.OpenTimeUtc);

        var vix = new StaticVixProvider(assumedVix, assumedVix5dSlope);
        var oiStore = new AlwaysCatalystOiStore();
        var strategy = new VSqueezeOptionStrategy(
            Options.Create(_strategyOpt),
            vix,
            oiStore,
            NullLogger<VSqueezeOptionStrategy>.Instance);

        var ordered = futuresCandles5m.OrderBy(c => c.OpenTimeUtc).ToList();
        var history = new List<Candle>(ordered.Count);
        var trades = new List<BacktestTrade>();

        DateOnly? currentDay = null;
        decimal cumPv = 0m;
        long cumVol = 0L;

        int i = 0;
        while (i < ordered.Count)
        {
            var bar = ordered[i];
            var barDay = IstTime.TodayIst(bar.OpenTimeUtc);
            if (currentDay != barDay)
            {
                currentDay = barDay;
                cumPv = 0m;
                cumVol = 0L;
            }

            if (bar.Volume > 0)
            {
                cumPv += ((bar.High + bar.Low + bar.Close) / 3m) * bar.Volume;
                cumVol += bar.Volume;
            }
            var vwap = cumVol > 0 ? cumPv / cumVol : bar.Close;
            history.Add(bar);

            var signal = strategy.EvaluateCandleClose(bar, history, vwap);
            if (signal is not null)
            {
                var optMap = signal.Direction == TradeDirection.LongCE ? ceMap : peMap;
                if (optMap.TryGetValue(bar.OpenTimeUtc, out var entryOpt) && entryOpt.Close > 0m)
                {
                    var isVixDecay = assumedVix5dSlope < 0m;
                    var hardSlPct = isVixDecay ? 0.15m : (signal.Rvol >= 2.2m ? 0.18m : 0.16m);
                    var timeStopMins = isVixDecay ? 15 : 20;
                    var timeStopReq = isVixDecay ? 0.07m : (signal.Rvol >= 2.2m ? 0.10m : 0.08m);
                    var rr = isVixDecay ? 1.25m : 1.50m;

                    var entryPrice = entryOpt.Close;
                    var hardSlPrice = entryPrice * (1m - hardSlPct);
                    var target1Price = entryPrice * (1m + hardSlPct * rr);
                    var riskBudget = _riskOpt.CapitalInr * _riskOpt.MaxRiskPerTradePct;
                    var lots = Math.Max(1, (int)Math.Floor(riskBudget / (entryPrice * hardSlPct * _lotSize)));

                    var exitBarIdx = i;
                    var exitOptPrice = entryPrice;
                    var exitReason = ExitReason.EndOfDaySquareOff;
                    var t1Hit = false;
                    var totalQty = lots * _lotSize;
                    var halfQty = lots > 1 ? (lots / 2) * _lotSize : totalQty;
                    var remQty = totalQty;
                    var realizedGross = 0m;

                    for (var j = i + 1; j < ordered.Count; j++)
                    {
                        var fBar = ordered[j];
                        if (IstTime.TodayIst(fBar.OpenTimeUtc) != barDay) break;
                        exitBarIdx = j;

                        if (!optMap.TryGetValue(fBar.OpenTimeUtc, out var oBar)) continue;
                        exitOptPrice = oBar.Close;

                        if (IstTime.TimeOfDayIst(fBar.OpenTimeUtc.AddMinutes(5)) >= new TimeOnly(15, 15))
                        {
                            exitReason = ExitReason.EndOfDaySquareOff;
                            break;
                        }

                        // Dual SL: Hard premium SL
                        if (oBar.Low <= (t1Hit ? entryPrice : hardSlPrice))
                        {
                            exitOptPrice = t1Hit ? entryPrice : hardSlPrice;
                            exitReason = t1Hit ? ExitReason.BreakevenStop : ExitReason.HardPremiumStopLoss;
                            break;
                        }

                        // Dual SL: Structural Futures SL
                        var structHit = signal.Direction == TradeDirection.LongCE
                            ? fBar.Close < signal.StructuralSlFutures
                            : fBar.Close > signal.StructuralSlFutures;
                        if (structHit)
                        {
                            exitReason = ExitReason.StructuralStopLoss;
                            break;
                        }

                        // Target 1 scaling
                        if (!t1Hit && oBar.High >= target1Price)
                        {
                            t1Hit = true;
                            realizedGross += (target1Price - entryPrice) * halfQty;
                            remQty -= halfQty;
                            if (remQty == 0)
                            {
                                exitOptPrice = target1Price;
                                exitReason = ExitReason.TargetOnePartial;
                                break;
                            }
                        }

                        // Adaptive Time Stop
                        if (!t1Hit && (fBar.OpenTimeUtc - bar.OpenTimeUtc).TotalMinutes >= timeStopMins)
                        {
                            var retPct = (oBar.Close - entryPrice) / entryPrice;
                            if (retPct < timeStopReq)
                            {
                                exitReason = ExitReason.AdaptiveTimeStop;
                                break;
                            }
                        }

                        // Runner 9 EMA trail
                        if (t1Hit)
                        {
                            var slice = ordered.GetRange(0, j + 1);
                            var ema9 = IndicatorCalculator.ComputeEma9(slice);
                            var emaHit = signal.Direction == TradeDirection.LongCE ? fBar.Close < ema9 : fBar.Close > ema9;
                            if (emaHit)
                            {
                                exitReason = ExitReason.RunnerEmaTrail;
                                break;
                            }
                        }
                    }

                    realizedGross += (exitOptPrice - entryPrice) * remQty;
                    var cost = _riskOpt.BacktestCostPerLotRoundTripInr * lots;
                    var net = realizedGross - cost;

                    trades.Add(new BacktestTrade(
                        bar.OpenTimeUtc,
                        ordered[exitBarIdx].OpenTimeUtc,
                        signal.Direction,
                        bar.Close,
                        ordered[exitBarIdx].Close,
                        entryPrice,
                        exitOptPrice,
                        lots,
                        _lotSize,
                        Math.Round(realizedGross, 2),
                        Math.Round(cost, 2),
                        Math.Round(net, 2),
                        exitReason));

                    i = exitBarIdx;
                }
            }
            i++;
        }

        var wins = trades.Count(t => t.NetPnlInr > 0m);
        var losses = trades.Count(t => t.NetPnlInr <= 0m);
        var timeStops = trades.Count(t => t.ExitReason == ExitReason.AdaptiveTimeStop);
        var grossWins = trades.Where(t => t.NetPnlInr > 0m).Sum(t => t.NetPnlInr);
        var grossLosses = Math.Abs(trades.Where(t => t.NetPnlInr < 0m).Sum(t => t.NetPnlInr));

        var pf = grossLosses > 0m ? Math.Round(grossWins / grossLosses, 2) : (grossWins > 0m ? 99.99m : 0m);
        var winRate = trades.Count > 0 ? Math.Round(wins * 100m / trades.Count, 2) : 0m;
        var tsRatio = trades.Count > 0 ? Math.Round(timeStops * 100m / trades.Count, 2) : 0m;

        return new BacktestReport(
            trades.Count,
            wins,
            losses,
            timeStops,
            winRate,
            pf,
            tsRatio,
            Math.Round(trades.Sum(t => t.GrossPnlInr), 2),
            Math.Round(trades.Sum(t => t.TransactionCostInr), 2),
            Math.Round(trades.Sum(t => t.NetPnlInr), 2),
            pf > 1.6m,
            winRate >= 52m,
            tsRatio < 40m);
    }

    private sealed class StaticVixProvider(decimal vix, decimal slope) : IVixProvider
    {
        public decimal CurrentVix { get; } = vix;
        public decimal Vix5DaySlope { get; } = slope;
        public string RegimeLabel => Vix5DaySlope < 0m ? "VIX_DECAY" : "VIX_NORMAL";
        public Task RefreshAsync(CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class AlwaysCatalystOiStore : IOptionChainSnapshotStore
    {
        public void RecordSnapshot(OptionChainSnapshot snapshot) { }
        public OptionChainSnapshot? GetLatest(string underlying) => null;
        public OiChangeEvaluation EvaluateOiUnwinding(string underlying, decimal futuresPrice, TradeDirection direction, int lookbackMinutes, decimal dominanceRatio) =>
            new(true, -50000, 120000, -5.0m, 10.0m, "Historical OI replay proxy");
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var config = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .Build();

        var days = 30;
        var isDemo = args.Contains("--demo", StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < args.Length - 1; i++)
        {
            if (args[i].Equals("--days", StringComparison.OrdinalIgnoreCase) && int.TryParse(args[i + 1], out var d))
            {
                days = Math.Clamp(d, 5, 90);
            }
        }

        var dhanClientId = config["DHAN_CLIENT_ID"] ?? string.Empty;
        var dhanToken = config["DHAN_ACCESS_TOKEN"] ?? string.Empty;
        var futSecId = config["BACKTEST_FUTURES_SECURITY_ID"] ?? string.Empty;

        var stratOpt = new StrategyOptions();
        var riskOpt = new RiskOptions();
        var engine = new BacktestEngine(stratOpt, riskOpt, lotSize: 65);

        BacktestReport report;
        if (isDemo || string.IsNullOrWhiteSpace(dhanToken) || string.IsNullOrWhiteSpace(futSecId))
        {
            Console.WriteLine("Running TradingAgent.Backtest in --demo mode (synthetic 30-day NIFTY 5m squeeze/breakout replay).");
            Console.WriteLine("Set DHAN_CLIENT_ID, DHAN_ACCESS_TOKEN, and BACKTEST_FUTURES_SECURITY_ID to fetch live DhanHQ historical data.");
            var (fut, ce, pe) = GenerateSyntheticDataset(days);
            report = engine.Run(fut, ce, pe);
        }
        else
        {
            Console.WriteLine($"Fetching {days} days of 5m NIFTY Futures + Rolling Option history from DhanHQ v2...");
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            using var limiters = new DhanRateLimiters(Options.Create(new DhanOptions { ClientId = dhanClientId, AccessToken = dhanToken }));
            var rest = new DhanRestClient(http, http, limiters, Options.Create(new DhanOptions { ClientId = dhanClientId, AccessToken = dhanToken }), SystemClock.Instance, NullLogger<DhanRestClient>.Instance);

            var toUtc = DateTime.UtcNow;
            var fromUtc = toUtc.AddDays(-days);
            var fromDate = IstTime.TodayIst(fromUtc);
            var toDate = IstTime.TodayIst(toUtc);

            var futCandles = await rest.GetIntradayHistoricalAsync(futSecId, "NSE_FNO", "FUTIDX", 5, fromUtc, toUtc);
            var ceCandles = await rest.GetRollingOptionHistoricalAsync("13", "NSE_FNO", "OPTIDX", 5, "WEEK", 1, "ATM", OptionType.Call, fromDate, toDate);
            var peCandles = await rest.GetRollingOptionHistoricalAsync("13", "NSE_FNO", "OPTIDX", 5, "WEEK", 1, "ATM", OptionType.Put, fromDate, toDate);

            report = engine.Run(futCandles, ceCandles, peCandles);
        }

        Console.WriteLine();
        Console.WriteLine("=== BACKTEST REPORT (V-Squeeze + VWAP + RVOL) ===");
        Console.WriteLine($"Total Trades         : {report.TotalTrades} (Wins: {report.Wins}, Losses: {report.Losses})");
        Console.WriteLine($"Win Rate             : {report.WinRatePct:0.00}%   [Target >= 52%]  {(report.PassesWinRate ? "PASS" : "FAIL")}");
        Console.WriteLine($"Profit Factor        : {report.ProfitFactor:0.00}    [Target > 1.60]  {(report.PassesProfitFactor ? "PASS" : "FAIL")}");
        Console.WriteLine($"Time-Stop Exit Ratio : {report.TimeStopRatioPct:0.00}%   [Target < 40%]   {(report.PassesTimeStopRatio ? "PASS" : "FAIL")}");
        Console.WriteLine($"Gross P&L            : INR {report.GrossPnlInr:N2}");
        Console.WriteLine($"Transaction Costs    : INR {report.TotalCostsInr:N2} (min INR 100/lot RT)");
        Console.WriteLine($"Net P&L              : INR {report.NetPnlInr:N2}");
        Console.WriteLine($"Go-Live Readiness    : {(report.PassesAllBenchmarks ? "PASS (Proceed to 10-day PAPER run)" : "REVIEW REQUIRED")}");

        return 0;
    }

    private static (List<Candle> Fut, List<Candle> Ce, List<Candle> Pe) GenerateSyntheticDataset(int days)
    {
        var rng = new Random(42);
        var fut = new List<Candle>();
        var ce = new List<Candle>();
        var pe = new List<Candle>();

        var startDate = new DateOnly(2026, 11, 2);
        var spot = 25000m;
        var cePrem = 160m;
        var pePrem = 160m;

        for (var d = 0; d < days; d++)
        {
            var date = startDate.AddDays(d);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;

            // Reset rolling ATM option premium at session open for realistic % return modeling.
            cePrem = 160m;
            pePrem = 160m;

            for (var barIdx = 0; barIdx < 75; barIdx++) // 09:15 to 15:30 IST in 5m bars
            {
                var ist = date.ToDateTime(new TimeOnly(9, 15)).AddMinutes(barIdx * 5);
                var utc = IstTime.ToUtc(ist);

                // Inject low-volatility coil followed by breakout at bar 12 (~10:15 IST).
                decimal delta;
                long vol;
                if (barIdx is >= 6 and <= 11)
                {
                    delta = (decimal)(rng.NextDouble() * 4 - 2);
                    vol = 8000;
                }
                else if (barIdx == 12)
                {
                    delta = 65m;
                    vol = 42000;
                }
                else if (barIdx is >= 13 and <= 18)
                {
                    delta = 22m + (decimal)(rng.NextDouble() * 8 - 2);
                    vol = 18000;
                }
                else
                {
                    delta = (decimal)(rng.NextDouble() * 14 - 7);
                    vol = 12000;
                }

                var open = spot;
                var close = spot + delta;
                var high = Math.Max(open, close) + 4m;
                var low = Math.Min(open, close) - 3m;
                spot = close;

                fut.Add(new Candle("NIFTY_FUT", CandleTimeframe.FiveMinutes, open, high, low, close, vol, utc, true));

                var ceOpen = cePrem;
                var ceClose = Math.Max(10m, cePrem + delta * 0.55m);
                var peOpen = pePrem;
                var peClose = Math.Max(10m, pePrem - delta * 0.50m);
                cePrem = ceClose;
                pePrem = peClose;

                ce.Add(new Candle("NIFTY_CE", CandleTimeframe.FiveMinutes, ceOpen, Math.Max(ceOpen, ceClose) + 4m, Math.Min(ceOpen, ceClose) - 2m, ceClose, vol / 2, utc, true));
                pe.Add(new Candle("NIFTY_PE", CandleTimeframe.FiveMinutes, peOpen, Math.Max(peOpen, peClose) + 4m, Math.Min(peOpen, peClose) - 2m, peClose, vol / 2, utc, true));
            }
        }

        return (fut, ce, pe);
    }
}
