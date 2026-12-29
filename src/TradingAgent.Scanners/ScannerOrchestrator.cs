using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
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
    private readonly IUniversalRepository _repo;
    private readonly ITradingCalendar _calendar;
    private readonly IMarketRealtimePublisher _publisher;
    private readonly IClock _clock;
    private readonly ILogger<ScannerOrchestrator> _logger;

    public ScannerOrchestrator(
        IEnumerable<IScanner> scanners,
        IUniversalRepository repo,
        ITradingCalendar calendar,
        IMarketRealtimePublisher publisher,
        IClock clock,
        ILogger<ScannerOrchestrator> logger)
    {
        _scanners = scanners.ToDictionary(s => s.Definition.ScannerId, StringComparer.OrdinalIgnoreCase);
        _repo = repo;
        _calendar = calendar;
        _publisher = publisher;
        _clock = clock;
        _logger = logger;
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
    }
}
