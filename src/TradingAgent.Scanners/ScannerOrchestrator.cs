using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Scanners;

public sealed class ScannerOrchestrator : IScannerOrchestrator
{
    private readonly Dictionary<string, IScanner> _scanners;
    private readonly ConcurrentDictionary<string, bool> _enabledOverrides = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, CancellationTokenSource> _activeRuns = new();
    private readonly ConcurrentDictionary<string, byte> _runningScannerIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string Signature, DateTimeOffset SentAtUtc)> _lastTelegramAlerts = new(StringComparer.OrdinalIgnoreCase);
    private readonly IUniversalRepository _repo;
    private readonly ITradingCalendar _calendar;
    private readonly IMarketRealtimePublisher _publisher;
    private readonly IClock _clock;
    private readonly ILogger<ScannerOrchestrator> _logger;
    private readonly ITelegramHitlService? _telegram;
    private readonly IStrategySignalLogRepository? _signalLogRepo;
    private readonly IScannerSignalExecutor? _signalExecutor;
    private readonly IExecutionSettingsService? _executionSettings;
    private readonly UniversalEngineOptions _engineOptions;
    private readonly TradingOptions _tradingOptions;
    private readonly ConcurrentDictionary<string, (DateTimeOffset LoggedAtUtc, string Signature)> _loggedSignalDedupe = new(StringComparer.OrdinalIgnoreCase);

    public ScannerOrchestrator(
        IEnumerable<IScanner> scanners,
        IUniversalRepository repo,
        ITradingCalendar calendar,
        IMarketRealtimePublisher publisher,
        IClock clock,
        ILogger<ScannerOrchestrator> logger,
        ITelegramHitlService? telegram = null,
        IOptions<UniversalEngineOptions>? engineOptions = null,
        IOptions<TradingOptions>? tradingOptions = null,
        IStrategySignalLogRepository? signalLogRepo = null,
        IScannerSignalExecutor? signalExecutor = null,
        IExecutionSettingsService? executionSettings = null)
    {
        _scanners = scanners.ToDictionary(s => s.Definition.ScannerId, StringComparer.OrdinalIgnoreCase);
        _repo = repo;
        _calendar = calendar;
        _publisher = publisher;
        _clock = clock;
        _logger = logger;
        _telegram = telegram;
        _signalLogRepo = signalLogRepo;
        _signalExecutor = signalExecutor;
        _executionSettings = executionSettings;
        _engineOptions = engineOptions?.Value ?? new UniversalEngineOptions();
        _tradingOptions = tradingOptions?.Value ?? new TradingOptions();
    }

    public IReadOnlyList<ScannerDefinitionInfo> GetScanners() =>
        _scanners.Values
            .Select(s =>
            {
                var def = s.Definition;
                return _enabledOverrides.TryGetValue(def.ScannerId, out var enabled) ? def with { Enabled = enabled } : def;
            })
            .OrderBy(d => d.Category)
            .ThenBy(d => d.DisplayName)
            .ToList();

    public ScannerDefinitionInfo? GetScanner(string scannerId) =>
        GetScanners().FirstOrDefault(s => s.ScannerId.Equals(scannerId, StringComparison.OrdinalIgnoreCase));

    public void UpdateScannerEnabled(string scannerId, bool enabled)
    {
        if (_scanners.ContainsKey(scannerId))
        {
            _enabledOverrides[scannerId] = enabled;
        }
    }

    public IReadOnlyList<Guid> GetActiveRunIds() => _activeRuns.Keys.ToList();

    public bool CancelRun(Guid runId)
    {
        if (_activeRuns.TryGetValue(runId, out var cts))
        {
            cts.Cancel();
            return true;
        }
        return false;
    }

    public async Task<ScannerRunRecord> RunScannerAsync(
        string scannerId,
        string triggerSource = "manual",
        DateOnly? sessionDateIst = null,
        CancellationToken ct = default)
    {
        if (!_scanners.TryGetValue(scannerId, out var scanner))
        {
            throw new KeyNotFoundException($"Scanner '{scannerId}' not found.");
        }

        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        var session = sessionDateIst ?? _calendar.GetLatestCompletedSession(now);
        var runId = Guid.NewGuid();
        var traceId = Activity.Current?.Id ?? runId.ToString("N")[..16];

        // Prevent overlapping duplicate runs of the same scanner
        if (!_runningScannerIds.TryAdd(scannerId, 0))
        {
            return new ScannerRunRecord(
                runId, scanner.Definition.ScannerId, scanner.Definition.DisplayName, session,
                scanner.Definition.RuleVersion, "v1", ScannerRunStatus.Cancelled,
                0, 0, now, now, triggerSource, traceId,
                [new DataQualityIssue("orchestrator", DataQualityStatus.Partial, $"Skipped: {scannerId} already has an active run.")],
                []);
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _activeRuns[runId] = linkedCts;

        try
        {
            await _publisher.PublishAsync("LiveScanner", "ScannerStarted", new
            {
                runId, scannerId = scanner.Definition.ScannerId, sessionDateIst = session.ToString("yyyy-MM-dd"),
                triggerSource, startedAtUtc = now
            }, linkedCts.Token);

            // Enforce calendar for EOD/Live scheduled triggers while still allowing manual inspection runs
            if (triggerSource == "scheduled" && scannerId.Equals("LIVE_INTRADAY", StringComparison.OrdinalIgnoreCase) && !_calendar.IsMarketOpen(now))
            {
                var skipped = new ScannerRunRecord(
                    runId, scanner.Definition.ScannerId, scanner.Definition.DisplayName,
                    IstTime.TodayIst(now.UtcDateTime), scanner.Definition.RuleVersion, "v1",
                    ScannerRunStatus.SkippedNoSession, 0, 0, now, new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero),
                    triggerSource, traceId,
                    [new DataQualityIssue("tradingCalendar", DataQualityStatus.Valid, "Market closed per NSE trading calendar.")],
                    []);
                await SafeSaveRunAsync(skipped, CancellationToken.None);
                return skipped;
            }

            var context = new ScannerContext(runId, scanner.Definition.ScannerId, session, "v1", now, triggerSource, traceId);
            var record = await scanner.ExecuteAsync(context, linkedCts.Token);
            await SafeSaveRunAsync(record, CancellationToken.None);

            await _publisher.PublishAsync("LiveScanner", "ScannerCompleted", new
            {
                runId = record.RunId,
                scannerId = record.ScannerId,
                status = record.Status.ToString(),
                candidatesFound = record.CandidatesFound,
                candidatesRejected = record.CandidatesRejected,
                completedAtUtc = record.CompletedAtUtc
            }, CancellationToken.None);

            await NotifyTelegramIfSignalsAsync(record, CancellationToken.None);

            if (_signalExecutor is not null && record.CandidatesFound > 0)
            {
                try
                {
                    await _signalExecutor.ExecuteConfirmedCandidatesAsync(record, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Scanner auto-execution failed for {ScannerId}", record.ScannerId);
                }
            }

            return record;
        }
        catch (OperationCanceledException)
        {
            var cancelled = new ScannerRunRecord(
                runId, scanner.Definition.ScannerId, scanner.Definition.DisplayName, session,
                scanner.Definition.RuleVersion, "v1", ScannerRunStatus.Cancelled,
                0, 0, now, new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero), triggerSource, traceId,
                [new DataQualityIssue("execution", DataQualityStatus.Partial, "Run was cancelled.")], []);
            await SafeSaveRunAsync(cancelled, CancellationToken.None);
            return cancelled;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Scanner {ScannerId} run {RunId} failed", scannerId, runId);
            var failed = new ScannerRunRecord(
                runId, scanner.Definition.ScannerId, scanner.Definition.DisplayName, session,
                scanner.Definition.RuleVersion, "v1", ScannerRunStatus.Failed,
                0, 0, now, new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero), triggerSource, traceId,
                [new DataQualityIssue("execution", DataQualityStatus.Invalid, ex.Message)], []);
            await SafeSaveRunAsync(failed, CancellationToken.None);
            return failed;
        }
        finally
        {
            _activeRuns.TryRemove(runId, out _);
            _runningScannerIds.TryRemove(scannerId, out _);
        }
    }

    private async Task NotifyTelegramIfSignalsAsync(ScannerRunRecord record, CancellationToken ct)
    {
        if (_telegram is null || !_engineOptions.NotifyTelegramOnScannerSignals || record.CandidatesFound <= 0)
        {
            return;
        }

        // Deduplicate identical scheduled alerts within cooldown window (manual runs always send).
        var signature = string.Join(",", record.Candidates.Take(5).Select(c => $"{c.Symbol}:{c.Direction}:{c.TradeDecision}"));
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        if (record.TriggerSource.Equals("scheduled", StringComparison.OrdinalIgnoreCase)
            && _lastTelegramAlerts.TryGetValue(record.ScannerId, out var prev)
            && prev.Signature == signature
            && (now - prev.SentAtUtc).TotalSeconds < Math.Max(30, _engineOptions.ScannerTelegramCooldownSeconds))
        {
            return;
        }

        _lastTelegramAlerts[record.ScannerId] = (signature, now);

        var ist = IstTime.ToIst(record.CompletedAtUtc.UtcDateTime);
        var sb = new StringBuilder();
        sb.AppendLine($"🔎 SCANNER SIGNAL — {record.DisplayName}");
        sb.AppendLine($"Mode: {_tradingOptions.ExecutionMode} (recs only) | Status: {record.Status} | {ist:MM-dd HH:mm:ss} IST");
        sb.AppendLine($"Found: {record.CandidatesFound} | Rejected: {record.CandidatesRejected}");
        sb.AppendLine();

        foreach (var c in record.Candidates.Take(5))
        {
            var px = c.ReferencePrice.HasValue ? $" @ ₹{c.ReferencePrice.Value:0.00}" : string.Empty;
            var targets = c.StopLoss.HasValue && c.Target1.HasValue
                ? $" | SL ₹{c.StopLoss.Value:0.00} / T1 ₹{c.Target1.Value:0.00}"
                : string.Empty;
            sb.AppendLine($"• {c.Symbol} ({c.Direction}){px}{targets}");
            sb.AppendLine($"  Score: {c.Score.CombinedScore:0.0} (cov {c.Score.DataCoveragePct:0}%) | {c.TradeDecision} | {c.Quality}");
        }

        if (record.Candidates.Count > 5)
        {
            sb.AppendLine($"…and {record.Candidates.Count - 5} more in the Web Dashboard → Scanners.");
        }

        try
        {
            await _telegram.SendAlertAsync(sb.ToString(), ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed sending Telegram notification for scanner {ScannerId}", record.ScannerId);
        }
    }

    private async Task SafeSaveRunAsync(ScannerRunRecord record, CancellationToken ct)
    {
        try
        {
            await _repo.SaveScannerRunAsync(record, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not persist scanner run {RunId} (DB may be unavailable)", record.RunId);
        }

        if (_signalLogRepo is null || record.Candidates.Count == 0) return;

        var mode = (_executionSettings?.Current.ExecutionMode ?? _tradingOptions.ExecutionMode).ToString().ToUpperInvariant();
        var nowOffset = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        foreach (var c in record.Candidates)
        {
            try
            {
                var dir = c.Direction.Contains("SHORT", StringComparison.OrdinalIgnoreCase)
                          || c.Direction.Contains("BEAR", StringComparison.OrdinalIgnoreCase)
                          || c.Direction.Contains("PE", StringComparison.OrdinalIgnoreCase)
                    ? Domain.Enums.TradeDirection.ShortPE
                    : Domain.Enums.TradeDirection.LongCE;

                var dedupeKey = $"{record.ScannerId}:{c.Symbol}:{dir}";
                var sig = $"{c.TradeDecision}:{c.ReferencePrice}:{c.StopLoss}:{c.Target1}:{c.DataTimestampUtc:O}";
                if (_loggedSignalDedupe.TryGetValue(dedupeKey, out var prev)
                    && prev.Signature == sig
                    && (nowOffset - prev.LoggedAtUtc).TotalMinutes < 15)
                {
                    continue;
                }
                _loggedSignalDedupe[dedupeKey] = (nowOffset, sig);

                var passed = c.TradeDecision.Equals("CONFIRMED_TRADE_CANDIDATE", StringComparison.OrdinalIgnoreCase);
                var execPx = c.ReferencePrice ?? 0m;
                var slPx = c.StopLoss ?? 0m;
                var tgtPx = c.Target1 ?? 0m;
                var riskUnit = execPx > 0m && slPx > 0m ? Math.Abs(execPx - slPx) : 0m;
                var rr = riskUnit > 0m && tgtPx > 0m ? Math.Round(Math.Abs(tgtPx - execPx) / riskUnit, 2) : 0m;
                await _signalLogRepo.AddAsync(new Domain.Models.StrategySignalLogRecord(
                    Guid.NewGuid(),
                    c.CandidateId,
                    record.ScannerId,
                    c.Symbol,
                    dir,
                    execPx,
                    c.Score.VolumeScore,
                    0m,
                    0m,
                    passed,
                    $"{c.TradeDecision} | Score={c.Score.CombinedScore:0.0} (cov {c.Score.DataCoveragePct:0}%) | {c.Explanation}",
                    c.DataTimestampUtc.UtcDateTime,
                    "SCANNER",
                    mode,
                    ExecutePrice: execPx,
                    StopLossPrice: slPx,
                    TargetPrice: tgtPx,
                    RiskRewardRatio: rr), ct);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Could not persist scanner signal log for {ScannerId}/{Symbol}", record.ScannerId, c.Symbol);
            }
        }
    }
}
