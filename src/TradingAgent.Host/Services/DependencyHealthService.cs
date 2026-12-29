using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using TradingAgent.DhanClient;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Infrastructure.Persistence;

namespace TradingAgent.Host.Services;

public sealed record DependencyCheckResult(
    string Status,
    bool Critical,
    long? LatencyMs,
    string Detail);

public sealed record HealthReport(
    string Status,
    DateTime Utc,
    string ExecutionMode,
    IReadOnlyDictionary<string, DependencyCheckResult> Dependencies);

public interface IDependencyHealthService
{
    Task<HealthReport> CheckReadinessAsync(CancellationToken ct = default);
    Task<HealthReport> CheckAllAsync(bool bypassCache = false, CancellationToken ct = default);
}

public sealed class DependencyHealthService : IDependencyHealthService
{
    public const string Healthy = "healthy";
    public const string Degraded = "degraded";
    public const string Unhealthy = "unhealthy";
    public const string Skipped = "skipped";

    private static readonly TimeSpan PerCheckTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ExternalCacheTtl = TimeSpan.FromSeconds(30);

    private readonly IDbContextFactory<TradingDbContext> _dbFactory;
    private readonly IConnectionMultiplexer _redis;
    private readonly IDhanRestClient _dhanRest;
    private readonly IDhanScripMasterService _scripMaster;
    private readonly IMarketFeedStatus _feedStatus;
    private readonly ITelegramHealthCheck _telegramHealth;
    private readonly TradingAgent.Domain.Universal.INseMcpClient? _nseMcp;
    private readonly DhanOptions _dhanOptions;
    private readonly AiOptions _aiOptions;
    private readonly TradingOptions _tradingOptions;
    private readonly IClock _clock;

    private readonly object _cacheLock = new();
    private (DateTime ExpiresAtUtc, DependencyCheckResult Result)? _cachedDhanRest;
    private (DateTime ExpiresAtUtc, DependencyCheckResult Result)? _cachedTelegram;
    private (DateTime ExpiresAtUtc, DependencyCheckResult Result)? _cachedNseMcp;

    public DependencyHealthService(
        IDbContextFactory<TradingDbContext> dbFactory,
        IConnectionMultiplexer redis,
        IDhanRestClient dhanRest,
        IDhanScripMasterService scripMaster,
        IMarketFeedStatus feedStatus,
        ITelegramHealthCheck telegramHealth,
        IOptions<DhanOptions> dhanOptions,
        IOptions<AiOptions> aiOptions,
        IOptions<TradingOptions> tradingOptions,
        IClock clock,
        TradingAgent.Domain.Universal.INseMcpClient? nseMcp = null)
    {
        _dbFactory = dbFactory;
        _redis = redis;
        _dhanRest = dhanRest;
        _scripMaster = scripMaster;
        _feedStatus = feedStatus;
        _telegramHealth = telegramHealth;
        _dhanOptions = dhanOptions.Value;
        _aiOptions = aiOptions.Value;
        _tradingOptions = tradingOptions.Value;
        _clock = clock;
        _nseMcp = nseMcp;
    }

    public async Task<HealthReport> CheckReadinessAsync(CancellationToken ct = default)
    {
        var pgTask = CheckPostgresAsync(ct);
        var redisTask = CheckRedisAsync(ct);
        await Task.WhenAll(pgTask, redisTask);

        var deps = new Dictionary<string, DependencyCheckResult>(StringComparer.Ordinal)
        {
            ["postgres"] = await pgTask,
            ["redis"] = await redisTask
        };

        return new HealthReport(
            ComputeOverallStatus(deps),
            _clock.UtcNow,
            _tradingOptions.ExecutionMode.ToString().ToUpperInvariant(),
            deps);
    }

    public async Task<HealthReport> CheckAllAsync(bool bypassCache = false, CancellationToken ct = default)
    {
        var pgTask = CheckPostgresAsync(ct);
        var redisTask = CheckRedisAsync(ct);
        var dhanRestTask = CheckDhanRestCachedAsync(bypassCache, ct);
        var telegramTask = CheckTelegramCachedAsync(bypassCache, ct);
        var nseMcpTask = CheckNseMcpCachedAsync(bypassCache, ct);

        await Task.WhenAll(pgTask, redisTask, dhanRestTask, telegramTask, nseMcpTask);

        var deps = new Dictionary<string, DependencyCheckResult>(StringComparer.Ordinal)
        {
            ["postgres"] = await pgTask,
            ["redis"] = await redisTask,
            ["dhanRest"] = await dhanRestTask,
            ["dhanMarketFeed"] = CheckDhanMarketFeed(),
            ["dhanOrderFeed"] = CheckDhanOrderFeed(),
            ["dhanScripMaster"] = CheckDhanScripMaster(),
            ["telegram"] = await telegramTask,
            ["ai"] = CheckAiConfig(),
            ["nseMcp"] = await nseMcpTask
        };

        return new HealthReport(
            ComputeOverallStatus(deps),
            _clock.UtcNow,
            _tradingOptions.ExecutionMode.ToString().ToUpperInvariant(),
            deps);
    }

    public static string ComputeOverallStatus(IReadOnlyDictionary<string, DependencyCheckResult> dependencies)
    {
        if (dependencies.Values.Any(d => d.Critical && d.Status == Unhealthy))
        {
            return Unhealthy;
        }

        if (dependencies.Values.Any(d => d.Status is Degraded or Unhealthy))
        {
            return Degraded;
        }

        return Healthy;
    }

    public static string FormatTelegramReport(HealthReport report, bool isStartup = false)
    {
        var overallIcon = report.Status switch
        {
            Healthy => "🟢",
            Degraded => "🟡",
            _ => "🔴"
        };

        var title = isStartup
            ? $"{overallIcon} AgentMark Started — {report.Status.ToUpperInvariant()}"
            : $"{overallIcon} System Health — {report.Status.ToUpperInvariant()}";

        var istNow = IstTime.ToIst(report.Utc);
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(title);
        sb.AppendLine($"Mode: {report.ExecutionMode} | {istNow:yyyy-MM-dd HH:mm:ss} IST");
        sb.AppendLine();
        sb.AppendLine("Dependencies:");

        foreach (var (name, check) in report.Dependencies)
        {
            var icon = check.Status switch
            {
                Healthy => "✅",
                Degraded => "⚠️",
                Unhealthy => "❌",
                _ => "⏭️"
            };
            var latency = check.LatencyMs.HasValue ? $" ({check.LatencyMs.Value} ms)" : string.Empty;
            sb.AppendLine($"{icon} {name}{latency}: {check.Detail}");
        }

        sb.AppendLine();
        sb.Append("Commands: /health | /status | /positions | /funds | /kill | /help");
        return sb.ToString();
    }

    private async Task<DependencyCheckResult> CheckPostgresAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(PerCheckTimeout);

        try
        {
            await using var db = await _dbFactory.CreateDbContextAsync(timeoutCts.Token);
            var canConnect = await db.Database.CanConnectAsync(timeoutCts.Token);
            if (!canConnect)
            {
                return new DependencyCheckResult(Unhealthy, true, sw.ElapsedMilliseconds, "PostgreSQL CanConnectAsync returned false");
            }

            await db.Database.ExecuteSqlRawAsync("SELECT 1", timeoutCts.Token);
            return new DependencyCheckResult(Healthy, true, sw.ElapsedMilliseconds, "Connected (SELECT 1 OK)");
        }
        catch (Exception ex)
        {
            return new DependencyCheckResult(Unhealthy, true, sw.ElapsedMilliseconds, Truncate(ex.Message));
        }
    }

    private async Task<DependencyCheckResult> CheckRedisAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(PerCheckTimeout);

        try
        {
            if (!_redis.IsConnected)
            {
                return new DependencyCheckResult(Unhealthy, true, sw.ElapsedMilliseconds, "Redis multiplexer disconnected");
            }

            var latency = await _redis.GetDatabase().PingAsync();
            return new DependencyCheckResult(Healthy, true, (long)Math.Round(latency.TotalMilliseconds), $"PING OK ({latency.TotalMilliseconds:0.0} ms)");
        }
        catch (Exception ex)
        {
            return new DependencyCheckResult(Unhealthy, true, sw.ElapsedMilliseconds, Truncate(ex.Message));
        }
    }

    private async Task<DependencyCheckResult> CheckDhanRestCachedAsync(bool bypassCache, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_dhanOptions.AccessToken) || string.IsNullOrWhiteSpace(_dhanOptions.ClientId))
        {
            return new DependencyCheckResult(Skipped, false, null, "DHAN_CLIENT_ID / DHAN_ACCESS_TOKEN not configured");
        }

        if (!bypassCache)
        {
            lock (_cacheLock)
            {
                if (_cachedDhanRest is { } cached && _clock.UtcNow < cached.ExpiresAtUtc)
                {
                    return cached.Result;
                }
            }
        }

        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(PerCheckTimeout);

        DependencyCheckResult result;
        try
        {
            var ok = await _dhanRest.CheckProfileHealthAsync(timeoutCts.Token);
            result = ok
                ? new DependencyCheckResult(Healthy, false, sw.ElapsedMilliseconds, "GET /v2/profile OK")
                : new DependencyCheckResult(Degraded, false, sw.ElapsedMilliseconds, "GET /v2/profile failed (token expired, invalid, or Data API error — check logs)");
        }
        catch (Exception ex)
        {
            result = new DependencyCheckResult(Degraded, false, sw.ElapsedMilliseconds, Truncate(ex.Message));
        }

        lock (_cacheLock)
        {
            _cachedDhanRest = (_clock.UtcNow.Add(ExternalCacheTtl), result);
        }

        return result;
    }

    private DependencyCheckResult CheckDhanMarketFeed()
    {
        if (string.IsNullOrWhiteSpace(_dhanOptions.AccessToken) || string.IsNullOrWhiteSpace(_dhanOptions.ClientId))
        {
            return new DependencyCheckResult(Skipped, false, null, "Dhan credentials not configured (idle mode)");
        }

        if (_feedStatus.IsMarketFeedConnected)
        {
            var lastTick = _feedStatus.LastMarketTickAtUtc?.ToString("O") ?? "none";
            return new DependencyCheckResult(Healthy, false, null, $"WebSocket connected (lastTickUtc={lastTick})");
        }

        var dc = _feedStatus.LastMarketDisconnectCode;
        var detail = dc.HasValue
            ? $"Disconnected (code={dc.Value}: {DhanMarketFeedWorker.ClassifyDisconnectCode(dc.Value).Reason})"
            : "WebSocket disconnected";
        return new DependencyCheckResult(Degraded, false, null, detail);
    }

    private DependencyCheckResult CheckDhanOrderFeed()
    {
        if (string.IsNullOrWhiteSpace(_dhanOptions.AccessToken) || string.IsNullOrWhiteSpace(_dhanOptions.ClientId))
        {
            return new DependencyCheckResult(Skipped, false, null, "Dhan credentials not configured (idle mode)");
        }

        return _feedStatus.IsOrderFeedConnected
            ? new DependencyCheckResult(Healthy, false, null, "Order update WebSocket connected")
            : new DependencyCheckResult(Degraded, false, null, "Order update WebSocket disconnected");
    }

    private DependencyCheckResult CheckDhanScripMaster()
    {
        if (string.IsNullOrWhiteSpace(_dhanOptions.AccessToken) || string.IsNullOrWhiteSpace(_dhanOptions.ClientId))
        {
            return new DependencyCheckResult(Skipped, false, null, "Dhan credentials not configured");
        }

        var count = _scripMaster.AllInstruments.Count;
        var synced = _scripMaster.LastSyncedAtUtc;
        if (count > 0 && synced.HasValue)
        {
            return new DependencyCheckResult(Healthy, false, null, $"{count} instruments indexed (lastSyncedUtc={synced.Value:O})");
        }

        return new DependencyCheckResult(Degraded, false, null, "Scrip Master not yet synced");
    }

    private async Task<DependencyCheckResult> CheckTelegramCachedAsync(bool bypassCache, CancellationToken ct)
    {
        if (!bypassCache)
        {
            lock (_cacheLock)
            {
                if (_cachedTelegram is { } cached && _clock.UtcNow < cached.ExpiresAtUtc)
                {
                    return cached.Result;
                }
            }
        }

        var sw = Stopwatch.StartNew();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(PerCheckTimeout);

        DependencyCheckResult result;
        try
        {
            var (configured, healthy, detail) = await _telegramHealth.CheckHealthAsync(timeoutCts.Token);
            if (!configured)
            {
                result = new DependencyCheckResult(Skipped, false, null, detail);
            }
            else
            {
                result = healthy
                    ? new DependencyCheckResult(Healthy, false, sw.ElapsedMilliseconds, detail)
                    : new DependencyCheckResult(Degraded, false, sw.ElapsedMilliseconds, Truncate(detail));
            }
        }
        catch (Exception ex)
        {
            result = new DependencyCheckResult(Degraded, false, sw.ElapsedMilliseconds, Truncate(ex.Message));
        }

        lock (_cacheLock)
        {
            _cachedTelegram = (_clock.UtcNow.Add(ExternalCacheTtl), result);
        }

        return result;
    }

    private async Task<DependencyCheckResult> CheckNseMcpCachedAsync(bool bypassCache, CancellationToken ct)
    {
        if (_nseMcp is null || !_nseMcp.IsEnabled)
        {
            return new DependencyCheckResult(Skipped, false, null, "NSE MCP disabled");
        }

        if (!bypassCache)
        {
            lock (_cacheLock)
            {
                if (_cachedNseMcp is { } cached && _clock.UtcNow < cached.ExpiresAtUtc)
                {
                    return cached.Result;
                }
            }
        }

        var sw = Stopwatch.StartNew();
        DependencyCheckResult result;
        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
            var report = await _nseMcp.CheckHealthAsync(timeoutCts.Token);
            sw.Stop();
            var detail = $"bhavcopy={(report.Bhavcopy.Healthy ? $"{report.Bhavcopy.ToolCount} tools" : "down")}, cmmkt={(report.MarketLive.Healthy ? $"{report.MarketLive.ToolCount} tools" : "down")}";
            result = report.Healthy
                ? new DependencyCheckResult(Healthy, false, sw.ElapsedMilliseconds, detail)
                : new DependencyCheckResult(Degraded, false, sw.ElapsedMilliseconds, detail);
        }
        catch (Exception ex)
        {
            sw.Stop();
            result = new DependencyCheckResult(Degraded, false, sw.ElapsedMilliseconds, Truncate(ex.Message));
        }

        lock (_cacheLock)
        {
            _cachedNseMcp = (_clock.UtcNow.Add(ExternalCacheTtl), result);
        }
        return result;
    }

    private DependencyCheckResult CheckAiConfig()
    {
        if (!_aiOptions.Enabled)
        {
            return new DependencyCheckResult(Skipped, false, null, "AI enrichment disabled (deterministic fallback active)");
        }

        if (string.IsNullOrWhiteSpace(_aiOptions.ApiKey) || IsPlaceholderSecret(_aiOptions.ApiKey))
        {
            return new DependencyCheckResult(Skipped, false, null, "OPENAI_OR_GEMINI_API_KEY not configured (deterministic fallback active)");
        }

        return new DependencyCheckResult(Healthy, false, null, $"Configured ({_aiOptions.Provider} / {_aiOptions.ModelId})");
    }

    private static bool IsPlaceholderSecret(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Equals("your_llm_key", StringComparison.OrdinalIgnoreCase)
               || trimmed.Equals("your_api_key", StringComparison.OrdinalIgnoreCase)
               || trimmed.Equals("change_me", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("your_", StringComparison.OrdinalIgnoreCase);
    }

    private static string Truncate(string msg)
    {
        if (string.IsNullOrWhiteSpace(msg)) return "unknown error";
        msg = msg.ReplaceLineEndings(" ").Trim();
        return msg.Length > 240 ? msg[..240] + "..." : msg;
    }
}
