using System.Text.Json;
using TradingAgent.Analytics;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Scanners;

internal static class ScannerHelpers
{
    public static ScannerRunRecord BuildRun(
        ScannerDefinitionInfo def,
        ScannerContext ctx,
        ScannerRunStatus status,
        DateTimeOffset completedAt,
        int rejected,
        IReadOnlyList<DataQualityIssue> issues,
        IReadOnlyList<ScannerCandidateResult> candidates,
        object? summary = null) =>
        new(
            ctx.RunId, def.ScannerId, def.DisplayName, ctx.SessionDateIst,
            def.RuleVersion, ctx.ConfigurationVersion, status,
            candidates.Count, rejected, ctx.RequestedAtUtc, completedAt,
            ctx.TriggerSource, ctx.TraceId, issues, candidates,
            summary is null ? null : JsonSerializer.Serialize(summary));

    public static decimal ComputeAvgSentiment(IReadOnlyList<NewsIntelligenceItem> news, string? symbol = null)
    {
        var relevant = symbol is null
            ? news
            : news.Where(n => n.AffectedEntities.Contains(symbol, StringComparer.OrdinalIgnoreCase)).ToList();
        if (relevant.Count == 0) return 50m;
        return Math.Round(relevant.Average(n => n.SentimentScore), 1);
    }
}

public sealed class EodScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "NSE_EOD", "NSE EOD Scanner", "Core Market",
        "Analyzes completed NSE session daily OHLCV, breadth, sectors, and news to build next-session watchlists.",
        "1.0.0", true, "Daily 16:00 IST (post-close)", ["DailyOHLCV", "IndexData", "News", "InstrumentMaster"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IDataQualityService _quality;
    private readonly ICentralRiskEngine _risk;
    private readonly IClock _clock;

    public EodScanner(IScannerDataAccessor data, IDataQualityService quality, ICentralRiskEngine risk, IClock clock)
    {
        _data = data; _quality = quality; _risk = risk; _clock = clock;
    }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var issues = new List<DataQualityIssue>();
        var candidates = new List<ScannerCandidateResult>();
        var rejected = 0;

        var news = await _data.GetRecentNewsAsync(30, ct);
        var quotes = await _data.GetEquityQuotesAsync(ct);
        if (news.Count == 0)
            issues.Add(new DataQualityIssue("news", DataQualityStatus.Missing, "No recent news items stored yet."));
        if (quotes.Count == 0)
            issues.Add(new DataQualityIssue("dailyOhlcv", DataQualityStatus.Missing, "No live/EOD quotes available from configured market data provider."));

        var techList = new List<TechnicalIndicatorSummary>();
        foreach (var symbol in _data.EquityUniverse)
        {
            var candles = await _data.GetHistoricalCandlesAsync(symbol, "1d", 260, ct);
            if (candles.Count < 20)
            {
                rejected++;
                continue;
            }

            var tech = SharedTechnicalAnalytics.Compute(candles);
            techList.Add(tech);
            var bull = tech.Sma20.HasValue && tech.LastClose > tech.Sma20.Value && (tech.Rsi14 ?? 50) >= 52;
            var bear = tech.Sma20.HasValue && tech.LastClose < tech.Sma20.Value && (tech.Rsi14 ?? 50) <= 48;
            if (!bull && !bear) { rejected++; continue; }

            var atr = tech.Atr14 ?? tech.LastClose * 0.015m;
            var entry = tech.LastClose;
            var sl = bull ? Math.Round(entry - 1.5m * atr, 2) : Math.Round(entry + 1.5m * atr, 2);
            var t1 = bull ? Math.Round(entry + 3m * atr, 2) : Math.Round(entry - 3m * atr, 2);
            var risk = _risk.EvaluateEquityTrade(entry, sl, t1, mandatoryDataValid: true);
            var sent = ScannerHelpers.ComputeAvgSentiment(news, symbol);
            var techScore = Math.Clamp((bull ? 62m : 58m) + (tech.Rvol >= 1.5m ? 14m : 0m) + (tech.IsHigherHighHigherLow ? 10m : 0m), 0m, 100m);
            var combined = Math.Round(techScore * 0.75m + sent * 0.25m, 1);

            candidates.Add(new ScannerCandidateResult(
                Guid.NewGuid(), symbol, symbol, bull ? "LONG" : "SHORT",
                entry, Math.Round(entry * 0.995m, 2), Math.Round(entry * 1.005m, 2), sl, t1, null, risk.RewardRiskRatio,
                new SetupScore(techScore, 0, sent, tech.Rvol * 20, 70, combined, 100, 0, news.Count > 0 ? 85 : 65, combined,
                    $"EOD {(bull ? "bullish" : "bearish")} setup above/below 20 DMA (RSI {tech.Rsi14:0.0}, RVOL {tech.Rvol:0.00}x)."),
                risk, CandidateLifecycleStage.Watch, risk.Decision,
                $"Next-session {(bull ? "LONG" : "SHORT")} candidate from completed EOD session. Requires live confirmation.",
                [$"Close ₹{entry:0.00}", $"SMA20 ₹{tech.Sma20:0.00}", $"RSI14 {tech.Rsi14:0.0}", $"RVOL {tech.Rvol:0.00}x"],
                news.Count == 0 ? ["news"] : [],
                [$"Daily close {(bull ? "below" : "above")} ₹{sl:0.00}"],
                candles[^1].Provider, DataQualityStatus.Valid, candles[^1].EndTimeUtc));
        }

        if (quotes.Count > 0)
        {
            var breadth = DerivativesAndBreadthAnalytics.ComputeBreadth(ctx.SessionDateIst, "ConfiguredEquityUniverse", quotes, techList, quotes[0].Provider, now);
            await _data.SaveBreadthAsync(breadth, ct);
        }

        var status = candidates.Count == 0 && issues.Any(i => i.Status == DataQualityStatus.Missing)
            ? ScannerRunStatus.Partial
            : issues.Count > 0 ? ScannerRunStatus.Partial : ScannerRunStatus.Completed;

        return ScannerHelpers.BuildRun(Definition, ctx, status, new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero), rejected, issues,
            candidates.OrderByDescending(c => c.Score.CombinedScore).ToList());
    }
}

public sealed class PreMarketScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "PRE_MARKET", "Pre-Market Bias Scanner", "Core Market",
        "Evaluates global cues, FX/crude macro, overnight RBI/SEBI/news events, and VIX regime before 09:15 IST.",
        "1.0.0", true, "Daily 08:45 IST (pre-open)", ["MacroSnapshot", "News", "FiiDii", "IndiaVix"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    public PreMarketScanner(IScannerDataAccessor data, IClock clock) { _data = data; _clock = clock; }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var issues = new List<DataQualityIssue>();
        var macro = await _data.GetLatestMacroAsync(ct);
        var news = await _data.GetRecentNewsAsync(25, ct);
        var fii = await _data.GetLatestFiiDiiAsync(ct);
        var (vix, slope, regime) = _data.GetVixState();

        if (macro is null) issues.Add(new DataQualityIssue("macroSnapshot", DataQualityStatus.Missing, "Global macro/FX data unavailable."));
        else if (macro.Quality == DataQualityStatus.Partial) issues.Add(new DataQualityIssue("macroSnapshot", DataQualityStatus.Partial, "Some global macro series require FRED/vendor API keys.", macro.CapturedAtUtc, macro.Provider));
        if (fii is null) issues.Add(new DataQualityIssue("fiiDii", DataQualityStatus.Missing, "FII/DII provider not configured."));
        if (news.Count == 0) issues.Add(new DataQualityIssue("news", DataQualityStatus.Missing, "No overnight news items ingested yet."));

        var avgSent = ScannerHelpers.ComputeAvgSentiment(news);
        var highImpactEvents = news.Count(n => n.Severity >= NewsSeverity.High);
        var bias = avgSent >= 58 ? "BULLISH" : avgSent <= 42 ? "BEARISH" : highImpactEvents >= 3 ? "UNCERTAIN" : "NEUTRAL";

        var candidate = new ScannerCandidateResult(
            Guid.NewGuid(), _data.PrimaryUnderlying, _data.PrimaryUnderlying, bias,
            null, null, null, null, null, null, null,
            new SetupScore(50, 0, avgSent, 0, 100, avgSent, 100, macro is null ? 15 : 0, macro is null ? 45 : 70, avgSent,
                $"Pre-market opening bias: {bias}. VIX {vix:0.00} ({regime}, 5D slope {slope:+0.00;-0.00;0.00})."),
            null, CandidateLifecycleStage.Discovery, "WATCH",
            $"Opening bias derived from {news.Count} news events, macro feed ({macro?.Provider ?? "missing"}), and VIX regime. Requires open confirmation.",
            [
                $"India VIX: {vix:0.00} ({regime})",
                $"Overnight News Sentiment: {avgSent:0.0}/100 ({highImpactEvents} high-severity)",
                macro?.UsdInr is not null ? $"USD/INR: {macro.UsdInr:0.0000} ({macro.Provider})" : "USD/INR: Missing"
            ],
            issues.Select(i => i.Dataset).ToList(),
            ["Opening bias invalidated if first 15m candle rejects direction."],
            macro?.Provider ?? "Internal/RSS", issues.Count > 0 ? DataQualityStatus.Partial : DataQualityStatus.Valid, now);

        return ScannerHelpers.BuildRun(Definition, ctx, issues.Count > 0 ? ScannerRunStatus.Partial : ScannerRunStatus.Completed,
            now, 0, issues, [candidate], new { bias, vix, slope, regime, highImpactEvents, avgSent });
    }
}

public sealed class LiveIntradayScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "LIVE_INTRADAY", "Live Intraday Scanner", "Core Market",
        "Monitors live quotes, 5m candles, VWAP, opening range, and volume expansion; strictly blocks stale data.",
        "1.0.0", true, "Every 2 min (market hours)", ["LiveQuotes", "IntradayCandles5m", "VWAP"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IDataQualityService _quality;
    private readonly ICentralRiskEngine _risk;
    private readonly IClock _clock;

    public LiveIntradayScanner(IScannerDataAccessor data, IDataQualityService quality, ICentralRiskEngine risk, IClock clock)
    {
        _data = data; _quality = quality; _risk = risk; _clock = clock;
    }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var issues = new List<DataQualityIssue>();
        var candidates = new List<ScannerCandidateResult>();
        var rejected = 0;

        var candles = await _data.GetHistoricalCandlesAsync(_data.PrimaryUnderlying, "5m", 3, ct);
        issues.AddRange(_quality.ValidateCandles(candles, "intraday5mCandles"));

        if (candles.Count >= 20)
        {
            var fresh = _quality.EvaluateTimestampFreshness(candles[^1].EndTimeUtc, now, 300);
            var tech = SharedTechnicalAnalytics.Compute(candles);
            var vp = VolumeProfileAndSmcAnalytics.ComputeVolumeProfile(candles);
            var aboveVwap = tech.LastClose > vp.SessionVwap;
            var bull = aboveVwap && tech.IsHigherHighHigherLow && tech.Rvol >= 1.2m;
            var bear = !aboveVwap && tech.IsLowerHighLowerLow && tech.Rvol >= 1.2m;
            var atr = tech.Atr14 ?? tech.LastClose * 0.002m;
            var sl = bull ? tech.LastClose - atr * 1.5m : tech.LastClose + atr * 1.5m;
            var t1 = bull ? tech.LastClose + atr * 3m : tech.LastClose - atr * 3m;
            var validData = fresh == DataQualityStatus.Valid;
            if (!validData)
                issues.Add(new DataQualityIssue("intraday5mCandles", fresh, $"Latest candle age exceeds freshness limit ({candles[^1].EndTimeUtc:O})."));

            if (bull || bear)
            {
                var risk = _risk.EvaluateEquityTrade(tech.LastClose, sl, t1, validData);
                candidates.Add(new ScannerCandidateResult(
                    Guid.NewGuid(), _data.PrimaryUnderlying, _data.PrimaryUnderlying, bull ? "LONG" : "SHORT",
                    tech.LastClose, tech.LastClose, tech.LastClose, Math.Round(sl, 2), Math.Round(t1, 2), null, risk.RewardRiskRatio,
                    new SetupScore(bull || bear ? 72 : 40, 0, 50, Math.Min(100, tech.Rvol * 35), 90, 72, 100, validData ? 0 : 25, validData ? 100 : 60, validData ? 72 : 47,
                        validData ? "Confirmed live intraday structure vs VWAP." : "Blocked: stale candle data."),
                    risk, validData ? CandidateLifecycleStage.Breakout : CandidateLifecycleStage.Watch,
                    validData ? risk.Decision : "NO_TRADE",
                    validData ? $"{(bull ? "Bullish" : "Bearish")} structure vs VWAP ₹{vp.SessionVwap:0.00} with RVOL {tech.Rvol:0.00}x." : "NO_TRADE — candle data is stale.",
                    [$"Price ₹{tech.LastClose:0.00} vs VWAP ₹{vp.SessionVwap:0.00}", $"RVOL {tech.Rvol:0.00}x", $"POC ₹{vp.PointOfControl:0.00}"],
                    validData ? [] : ["freshIntradayCandle"],
                    [$"Price crosses VWAP ₹{vp.SessionVwap:0.00}"],
                    candles[^1].Provider, fresh, candles[^1].EndTimeUtc));
            }
            else rejected++;
        }

        return ScannerHelpers.BuildRun(Definition, ctx,
            issues.Any(i => i.Status is DataQualityStatus.Missing or DataQualityStatus.Stale) ? ScannerRunStatus.Partial : ScannerRunStatus.Completed,
            now, rejected, issues, candidates);
    }
}

public sealed class NiftyOptionsScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "NIFTY_OPTIONS", "NIFTY Options Buying Scanner", "Derivatives",
        "Evaluates CE/PE buying eligibility using live option chain, OI, IV, Greeks, freshness gating, and CentralRiskEngine.",
        "1.0.0", true, "Every 2 min (market hours)", ["OptionChain", "InstrumentMaster", "IndiaVix"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IDataQualityService _quality;
    private readonly ICentralRiskEngine _risk;
    private readonly IClock _clock;

    public NiftyOptionsScanner(IScannerDataAccessor data, IDataQualityService quality, ICentralRiskEngine risk, IClock clock)
    {
        _data = data; _quality = quality; _risk = risk; _clock = clock;
    }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var issues = new List<DataQualityIssue>();
        var candidates = new List<ScannerCandidateResult>();
        var chain = await _data.GetLatestOptionChainAsync(_data.PrimaryUnderlying, ct);

        if (chain is null)
        {
            issues.Add(new DataQualityIssue("optionChain", DataQualityStatus.Missing, "Option chain snapshot missing — NO_TRADE enforced."));
            return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Partial, now, 0, issues, []);
        }

        var freshness = _quality.EvaluateTimestampFreshness(new DateTimeOffset(chain.CapturedAtUtc, TimeSpan.Zero), now, 300);
        if (freshness != DataQualityStatus.Valid)
            issues.Add(new DataQualityIssue("optionChain", freshness, "Option-chain data exceeds freshness threshold — NO_TRADE enforced.", new DateTimeOffset(chain.CapturedAtUtc, TimeSpan.Zero), "DhanHQ"));

        var atm = chain.GetAtmStrike();
        var lotSize = _data.GetCurrentLotSize(_data.PrimaryUnderlying);
        var (vix, _, regime) = _data.GetVixState();
        var validData = freshness == DataQualityStatus.Valid;

        foreach (var optType in new[] { OptionType.Call, OptionType.Put })
        {
            var s = chain.FindStrike(atm, optType);
            if (s is null) continue;
            var spreadOk = s.BidAskSpreadPct <= 0.01m && s.OpenInterest >= 50_000;
            var risk = _risk.EvaluateOptionTrade(s.LastPrice, null, null, lotSize, 1, validData, true, spreadOk);

            candidates.Add(new ScannerCandidateResult(
                Guid.NewGuid(), s.SecurityId, $"{chain.Underlying} {atm:0} {(optType == OptionType.Call ? "CE" : "PE")}",
                optType == OptionType.Call ? "LONG_CE" : "LONG_PE",
                s.LastPrice, s.LastPrice, s.LastPrice, Math.Max(0.5m, s.LastPrice - risk.StopPoints),
                s.LastPrice + risk.StopPoints * 2m, null, risk.RewardRiskRatio,
                new SetupScore(65, 0, 50, s.OpenInterest >= 50_000 ? 80 : 30, spreadOk ? 85 : 30,
                    validData && risk.Decision == "CONFIRMED_TRADE_CANDIDATE" ? 75 : 40, 100,
                    validData ? 0 : 25, validData ? 100 : 60, validData && spreadOk ? 72 : 42,
                    $"ATM {(optType == OptionType.Call ? "CE" : "PE")} | Lot={lotSize} (Instrument Master) | Decision={risk.Decision}"),
                risk, CandidateLifecycleStage.Watch, risk.Decision,
                risk.RejectionReasons.Count > 0 ? string.Join(" ", risk.RejectionReasons) : "Passed freshness, liquidity, and CentralRiskEngine limits (recommendations only).",
                [
                    $"OI: {s.OpenInterest:N0}", $"IV: {s.ImpliedVolatility:0.1}%",
                    $"Spread: {s.BidAskSpreadPct * 100:0.2}%", $"VIX: {vix:0.00} ({regime})",
                    $"Total Risk (1L={lotSize}): ₹{risk.TotalRiskInr:N0} / Max ₹{risk.MaxAllowedLossInr:N0}"
                ],
                validData ? [] : ["freshOptionChain"],
                [$"Premium hits ₹{Math.Max(0.5m, s.LastPrice - risk.StopPoints):0.00} or option chain goes stale"],
                "DhanHQ", freshness, new DateTimeOffset(chain.CapturedAtUtc, TimeSpan.Zero)));
        }

        return ScannerHelpers.BuildRun(Definition, ctx, validData ? ScannerRunStatus.Completed : ScannerRunStatus.Partial,
            now, 0, issues, candidates);
    }
}

public sealed class Recovery52WeekScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "RECOVERY_52W", "52-Week-Low Recovery Scanner", "Swing & Value",
        "Scores NSE equities within 15% of 52-week lows using the 100-point rubric (Fundamentals 35 + Tech 25 + Sentiment 20 + Volume 10 + Liquidity 10).",
        "1.0.0", true, "Daily 16:15 IST", ["DailyOHLCV", "Fundamentals", "News"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    public Recovery52WeekScanner(IScannerDataAccessor data, IClock clock) { _data = data; _clock = clock; }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var issues = new List<DataQualityIssue>();
        var candidates = new List<ScannerCandidateResult>();
        var news = await _data.GetRecentNewsAsync(40, ct);
        var rejected = 0;

        foreach (var symbol in _data.EquityUniverse)
        {
            var candles = await _data.GetHistoricalCandlesAsync(symbol, "1d", 260, ct);
            if (candles.Count < 40) { rejected++; continue; }
            var tech = SharedTechnicalAnalytics.Compute(candles);
            if (!tech.Week52Low.HasValue || tech.Week52Low <= 0) { rejected++; continue; }

            var distPct = (tech.LastClose - tech.Week52Low.Value) / tech.Week52Low.Value * 100m;
            if (distPct > 15m) { rejected++; continue; }

            var fund = await _data.GetFundamentalsAsync(symbol, ct);
            var sent = news.Count > 0 ? ScannerHelpers.ComputeAvgSentiment(news, symbol) : (decimal?)null;
            var (score, missing, evidence, provisional) = DerivativesAndBreadthAnalytics.Score52WeekRecovery(fund, tech, null, sent);

            var stage = provisional ? CandidateLifecycleStage.Discovery
                : score.CombinedScore >= 75 ? CandidateLifecycleStage.ConfirmedRecovery
                : score.CombinedScore >= 55 ? CandidateLifecycleStage.EarlyRecovery
                : CandidateLifecycleStage.Watch;

            candidates.Add(new ScannerCandidateResult(
                Guid.NewGuid(), symbol, symbol, "LONG",
                tech.LastClose, tech.LastClose, tech.LastClose, tech.Week52Low, tech.Sma50, tech.Week52High, null,
                score, null, stage, provisional ? "WATCH" : "CONFIRMED_TRADE_CANDIDATE",
                score.Explanation,
                [.. evidence, $"Distance from 52W low: +{distPct:0.1}% (₹{tech.Week52Low:0.00})"],
                missing,
                [$"Breaks below 52W low ₹{tech.Week52Low:0.00}"],
                candles[^1].Provider, provisional ? DataQualityStatus.Provisional : DataQualityStatus.Valid, candles[^1].EndTimeUtc));
        }

        if (candidates.Any(c => c.Quality == DataQualityStatus.Provisional))
            issues.Add(new DataQualityIssue("fundamentals", DataQualityStatus.Missing, "Fundamentals provider not configured — candidates flagged Provisional."));

        return ScannerHelpers.BuildRun(Definition, ctx, issues.Count > 0 ? ScannerRunStatus.Partial : ScannerRunStatus.Completed,
            now, rejected, issues, candidates.OrderByDescending(c => c.Score.CombinedScore).ToList());
    }
}

public sealed class BreakoutMomentumScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "BREAKOUT_MOMENTUM", "Breakout & Momentum Scanner", "Swing & Momentum",
        "Detects 20-bar resistance breakouts/breakdowns confirmed by relative volume expansion and trend alignment.",
        "1.0.0", true, "Daily 16:05 IST / manual", ["DailyOHLCV"], true);

    private readonly IScannerDataAccessor _data;
    private readonly ICentralRiskEngine _risk;
    private readonly IClock _clock;
    public BreakoutMomentumScanner(IScannerDataAccessor data, ICentralRiskEngine risk, IClock clock)
    {
        _data = data; _risk = risk; _clock = clock;
    }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var candidates = new List<ScannerCandidateResult>();
        var rejected = 0;

        foreach (var symbol in _data.EquityUniverse)
        {
            var candles = await _data.GetHistoricalCandlesAsync(symbol, "1d", 100, ct);
            if (candles.Count < 25) { rejected++; continue; }
            var tech = SharedTechnicalAnalytics.Compute(candles);
            if ((!tech.BullishBreakout && !tech.BearishBreakdown) || tech.Rvol < 1.3m) { rejected++; continue; }

            var bull = tech.BullishBreakout;
            var atr = tech.Atr14 ?? tech.LastClose * 0.015m;
            var sl = bull ? tech.LastClose - atr * 1.5m : tech.LastClose + atr * 1.5m;
            var t1 = bull ? tech.LastClose + atr * 3m : tech.LastClose - atr * 3m;
            var risk = _risk.EvaluateEquityTrade(tech.LastClose, sl, t1, true);

            candidates.Add(new ScannerCandidateResult(
                Guid.NewGuid(), symbol, symbol, bull ? "LONG" : "SHORT",
                tech.LastClose, tech.LastClose, tech.LastClose, Math.Round(sl, 2), Math.Round(t1, 2), null, risk.RewardRiskRatio,
                new SetupScore(80, 0, 50, Math.Min(100, tech.Rvol * 40), 75, 78, 100, 0, 80, 78,
                    $"Confirmed {(bull ? "breakout" : "breakdown")} with RVOL {tech.Rvol:0.00}x."),
                risk, CandidateLifecycleStage.Breakout, risk.Decision,
                $"Price {(bull ? "broke above" : "broke below")} 20-bar range on {tech.Rvol:0.00}x RVOL.",
                [$"RVOL {tech.Rvol:0.00}x", $"ADX {tech.Adx14:0.0}", $"CRP {tech.ClosingRangePosition:0.00}"],
                [], [$"Re-enters prior range ({(bull ? tech.Resistance : tech.Support):0.00})"],
                candles[^1].Provider, DataQualityStatus.Valid, candles[^1].EndTimeUtc));
        }

        return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Completed, now, rejected, [], candidates);
    }
}

public sealed class DerivativesOiScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "OI_SCANNER", "Derivatives OI Scanner", "Derivatives",
        "Classifies strike-wise OI buildup, short covering, long unwinding, PCR, and concentration heuristics.",
        "1.0.0", true, "Every 5 min (market hours)", ["OptionChain", "DerivativesOI"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    public DerivativesOiScanner(IScannerDataAccessor data, IClock clock) { _data = data; _clock = clock; }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var movers = await _data.GetOiMoversAsync(ct);
        var issues = new List<DataQualityIssue>();
        if (movers.Count == 0)
            issues.Add(new DataQualityIssue("derivativesOi", DataQualityStatus.Missing, "No option-chain OI snapshots captured yet."));

        var candidates = movers.Take(20).Select(m => new ScannerCandidateResult(
            Guid.NewGuid(), m.Symbol, m.Symbol, m.Direction,
            m.LastPrice, null, null, null, null, null, null,
            new SetupScore(Math.Clamp(Math.Abs(m.OiChangePct), 0, 100), 0, 50, Math.Clamp(Math.Abs(m.OiChangePct), 0, 100), 80,
                Math.Clamp(50 + Math.Abs(m.OiChangePct) * 0.5m, 0, 100), 100, 0, 100, Math.Clamp(50 + Math.Abs(m.OiChangePct) * 0.5m, 0, 100),
                $"{m.Interpretation} (heuristic — OI includes hedges/spreads)."),
            null, CandidateLifecycleStage.Discovery, "WATCH",
            $"{m.Interpretation}: Price {m.PriceChangePct:+0.00;-0.00;0.00}%, OI {m.OiChangePct:+0.00;-0.00;0.00}%.",
            [$"OI: {m.OpenInterest:N0}", $"OI Chg: {m.OiChange:+#,##0;-#,##0;0}"],
            [], ["OI interpretation flips on next snapshot"],
            m.Provider, DataQualityStatus.Valid, m.CapturedAtUtc)).ToList();

        return ScannerHelpers.BuildRun(Definition, ctx, issues.Count > 0 ? ScannerRunStatus.Partial : ScannerRunStatus.Completed,
            now, 0, issues, candidates);
    }
}

public sealed class SmcScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "SMC_SCANNER", "Smart Money Concepts Scanner", "Advanced Analytics",
        "Parameterized FVG, BOS, Order Block, Liquidity Sweep, EQH/EQL & Premium/Discount model outputs (not objective facts).",
        "1.0.0", true, "Every 5 min / manual", ["IntradayCandles5m"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    public SmcScanner(IScannerDataAccessor data, IClock clock) { _data = data; _clock = clock; }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var candles = await _data.GetHistoricalCandlesAsync(_data.PrimaryUnderlying, "5m", 5, ct);
        if (candles.Count < 15)
        {
            return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Partial, now, 0,
                [new DataQualityIssue("intradayCandles", DataQualityStatus.Missing, "Need >=15 intraday candles for SMC structure detection.")], []);
        }

        var structures = VolumeProfileAndSmcAnalytics.DetectSmcStructures(candles, "5m");
        var candidates = structures.Where(s => s.IsActive).Select(s => new ScannerCandidateResult(
            Guid.NewGuid(), _data.PrimaryUnderlying, _data.PrimaryUnderlying, s.Direction,
            candles[^1].Close, s.PriceLow, s.PriceHigh, s.InvalidationPrice, null, null, null,
            new SetupScore(65, 0, 50, 50, 90, 65, 100, 0, 100, 65,
                $"{s.ConceptType} ({s.Direction}) — configurable model output, not an objective fact."),
            null, CandidateLifecycleStage.Discovery, "WATCH",
            s.DetectionRule,
            [$"Zone: ₹{s.PriceLow:0.00} – ₹{s.PriceHigh:0.00}", $"Status: {s.Status}", $"TF: {s.Timeframe}"],
            [], [$"Invalidated at ₹{s.InvalidationPrice:0.00}"],
            candles[^1].Provider, DataQualityStatus.Valid, s.CandleTimeUtc,
            JsonSerializer.Serialize(s))).ToList();

        return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Completed, now, 0, [], candidates,
            new { totalStructures = structures.Count, activeCount = candidates.Count });
    }
}

public sealed class VwapVolumeProfileScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "VWAP_PROFILE", "VWAP & Volume Profile Scanner", "Advanced Analytics",
        "Computes Session VWAP, Anchored VWAP, Value Area High/Low, POC, HVN & LVN (explicitly labeled OHLCV approximation).",
        "1.0.0", true, "Every 5 min / manual", ["IntradayCandles5m"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    public VwapVolumeProfileScanner(IScannerDataAccessor data, IClock clock) { _data = data; _clock = clock; }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var candles = await _data.GetHistoricalCandlesAsync(_data.PrimaryUnderlying, "5m", 3, ct);
        if (candles.Count < 10)
        {
            return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Partial, now, 0,
                [new DataQualityIssue("intradayCandles", DataQualityStatus.Missing, "Need >=10 intraday candles for Volume Profile.")], []);
        }

        var vp = VolumeProfileAndSmcAnalytics.ComputeVolumeProfile(candles);
        var lastPx = candles[^1].Close;
        var posLabel = lastPx > vp.ValueAreaHigh ? "ABOVE_VAH" : lastPx < vp.ValueAreaLow ? "BELOW_VAL" : "INSIDE_VA";
        var c = new ScannerCandidateResult(
            Guid.NewGuid(), _data.PrimaryUnderlying, _data.PrimaryUnderlying, posLabel,
            lastPx, vp.ValueAreaLow, vp.ValueAreaHigh, vp.PointOfControl, vp.VwapUpperBand, null, null,
            new SetupScore(70, 0, 50, 75, 90, 70, 100, 0, 90, 70, vp.Disclaimer),
            null, CandidateLifecycleStage.Discovery, "WATCH",
            $"Price ₹{lastPx:0.00} is {posLabel} (POC ₹{vp.PointOfControl:0.00}, VAH ₹{vp.ValueAreaHigh:0.00}, VAL ₹{vp.ValueAreaLow:0.00}).",
            [$"VWAP ₹{vp.SessionVwap:0.00}", $"Anchored VWAP ₹{vp.AnchoredVwap:0.00}", $"±1σ: {vp.VwapLowerBand:0.00}–{vp.VwapUpperBand:0.00}"],
            ["tickLevelOrderFlow"], ["Approximation — true order-flow delta requires tick-level trade data."],
            candles[^1].Provider, DataQualityStatus.Partial, candles[^1].EndTimeUtc,
            JsonSerializer.Serialize(vp));

        return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Completed, now, 0,
            [new DataQualityIssue("orderFlow", DataQualityStatus.Partial, vp.Disclaimer)], [c], vp);
    }
}

public sealed class BreadthSectorScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "BREADTH_SECTOR", "Breadth & Sector Rotation Scanner", "Market Regime",
        "Computes advancers/decliners, A/D ratio, 20/50/200 DMA participation, and 52W highs/lows across the configured universe.",
        "1.0.0", true, "Every 5 min / EOD", ["EquityQuotes", "DailyOHLCV"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    public BreadthSectorScanner(IScannerDataAccessor data, IClock clock) { _data = data; _clock = clock; }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var quotes = await _data.GetEquityQuotesAsync(ct);
        if (quotes.Count == 0)
        {
            return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Partial, now, 0,
                [new DataQualityIssue("equityQuotes", DataQualityStatus.Missing, "No equity quotes returned from configured providers.")], []);
        }

        var techList = new List<TechnicalIndicatorSummary>();
        foreach (var q in quotes)
        {
            var hist = await _data.GetHistoricalCandlesAsync(q.Symbol, "1d", 260, ct);
            if (hist.Count >= 20) techList.Add(SharedTechnicalAnalytics.Compute(hist));
        }

        var breadth = DerivativesAndBreadthAnalytics.ComputeBreadth(ctx.SessionDateIst, "ConfiguredEquityUniverse", quotes, techList, quotes[0].Provider, now);
        await _data.SaveBreadthAsync(breadth, ct);

        var candidate = new ScannerCandidateResult(
            Guid.NewGuid(), "MARKET_BREADTH", "NIFTY_BREADTH", breadth.AdvanceDeclineRatio >= 1 ? "BULLISH" : "BEARISH",
            breadth.AdvanceDeclineRatio, null, null, null, null, null, null,
            new SetupScore(Math.Min(100, breadth.AdvanceDeclineRatio * 40), 0, 50, 70, 90, 65, 100, 0, 100, 65,
                $"A/D {breadth.Advancers}:{breadth.Decliners} (ratio {breadth.AdvanceDeclineRatio:0.00}) across {breadth.TotalEvaluated} equities."),
            null, CandidateLifecycleStage.Discovery, "WATCH",
            $"Universe labeled explicitly: {breadth.Universe} ({breadth.TotalEvaluated} stocks).",
            [$"Adv: {breadth.Advancers} | Dec: {breadth.Decliners} | Unch: {breadth.Unchanged}", $"Above 20/50/200 DMA: {breadth.AboveSma20}/{breadth.AboveSma50}/{breadth.AboveSma200}"],
            [], [], breadth.Provider, breadth.Quality, now, JsonSerializer.Serialize(breadth));

        return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Completed, now, 0, [], [candidate], breadth);
    }
}

public sealed class NewsIntelligenceScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "NEWS_INTEL", "News & Geopolitical Intelligence", "Intelligence",
        "Surfaces high-severity macro, geopolitical, RBI/SEBI, oil/gas, and sector-impact events with 0-100 sentiment scores.",
        "1.0.0", true, "Every 10 min", ["OfficialRSS", "LicensedNewsAPI"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    public NewsIntelligenceScanner(IScannerDataAccessor data, IClock clock) { _data = data; _clock = clock; }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var news = await _data.GetRecentNewsAsync(40, ct);
        if (news.Count == 0)
        {
            return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Partial, now, 0,
                [new DataQualityIssue("news", DataQualityStatus.Missing, "No news events ingested yet — RSS/News polling runs automatically every 10m.")], []);
        }

        var candidates = news.Take(15).Select(n => new ScannerCandidateResult(
            n.EventId, n.AffectedEntities.FirstOrDefault() ?? "MACRO", n.AffectedEntities.FirstOrDefault() ?? n.Geography,
            n.SentimentScore >= 58 ? "BULLISH" : n.SentimentScore <= 42 ? "BEARISH" : "NEUTRAL",
            null, null, null, null, null, null, null,
            new SetupScore(0, 0, n.SentimentScore, 0, 100, n.SentimentScore, 100, 0, n.CredibilityScore, n.SentimentScore,
                $"{n.Category} | Severity={n.Severity} | Credibility={n.CredibilityScore:0}% | {n.VerificationStatus}"),
            null, CandidateLifecycleStage.Discovery, "WATCH",
            n.Headline,
            [$"Source: {n.Source}", $"Geo: {n.Geography}", $"Sectors: {(n.AffectedSectors.Count > 0 ? string.Join(", ", n.AffectedSectors) : "Broad Market")}"],
            [], [$"Expires {n.ExpiresAtUtc:u}"], n.Source, DataQualityStatus.Valid, n.PublishedAtUtc)).ToList();

        return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Completed, now, 0, [], candidates);
    }
}

public sealed class PerformanceTrackerScanner : IScanner
{
    public ScannerDefinitionInfo Definition { get; } = new(
        "PERFORMANCE", "Watchlist & Scanner Accuracy", "Performance",
        "Evaluates stored watchlist recommendations against latest market prices to compute hit rate and direction-adjusted returns.",
        "1.0.0", true, "Daily 16:30 IST", ["Watchlists", "EquityQuotes"], true);

    private readonly IScannerDataAccessor _data;
    private readonly IClock _clock;
    public PerformanceTrackerScanner(IScannerDataAccessor data, IClock clock) { _data = data; _clock = clock; }

    public async Task<ScannerRunRecord> ExecuteAsync(ScannerContext ctx, CancellationToken ct = default)
    {
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var items = await _data.GetWatchlistItemsAsync(ct);
        if (items.Count == 0)
        {
            return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Completed, now, 0,
                [new DataQualityIssue("watchlists", DataQualityStatus.Missing, "No watchlist items tracked yet.")], []);
        }

        var winners = items.Count(i => (i.ReturnPct ?? 0) > 0);
        var avgRet = Math.Round(items.Average(i => i.ReturnPct ?? 0), 2);
        var summary = new { tracked = items.Count, winners, hitRatePct = Math.Round(winners * 100m / items.Count, 1), avgReturnPct = avgRet };

        var c = new ScannerCandidateResult(
            Guid.NewGuid(), "SCANNER_ACCURACY", "PORTFOLIO", avgRet >= 0 ? "BULLISH" : "BEARISH",
            avgRet, null, null, null, null, null, null,
            new SetupScore(summary.hitRatePct, 0, 50, 0, 100, summary.hitRatePct, 100, 0, 100, summary.hitRatePct,
                $"Tracked {items.Count} watchlist item(s): {summary.hitRatePct}% positive, avg return {avgRet:+0.00;-0.00;0.00}%."),
            null, CandidateLifecycleStage.Discovery, "WATCH",
            "Direction-adjusted return computed across all stored watchlist recommendations.",
            [$"Winners: {winners}/{items.Count}", $"Avg Return: {avgRet:+0.00;-0.00;0.00}%"],
            [], [], "UniversalRepository", DataQualityStatus.Valid, now, JsonSerializer.Serialize(summary));

        return ScannerHelpers.BuildRun(Definition, ctx, ScannerRunStatus.Completed, now, 0, [], [c], summary);
    }
}
