using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NSubstitute;
using StackExchange.Redis;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Host.Services;
using TradingAgent.Infrastructure.Persistence;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class DependencyHealthServiceTests
{
    [Fact]
    public void ComputeOverallStatus_ReturnsExpectedRollup()
    {
        var allHealthy = new Dictionary<string, DependencyCheckResult>
        {
            ["postgres"] = new(DependencyHealthService.Healthy, true, 5, "ok"),
            ["redis"] = new(DependencyHealthService.Healthy, true, 2, "ok"),
            ["telegram"] = new(DependencyHealthService.Skipped, false, null, "not configured")
        };
        Assert.Equal(DependencyHealthService.Healthy, DependencyHealthService.ComputeOverallStatus(allHealthy));

        var externalDegraded = new Dictionary<string, DependencyCheckResult>(allHealthy)
        {
            ["dhanMarketFeed"] = new(DependencyHealthService.Degraded, false, null, "disconnected")
        };
        Assert.Equal(DependencyHealthService.Degraded, DependencyHealthService.ComputeOverallStatus(externalDegraded));

        var criticalDown = new Dictionary<string, DependencyCheckResult>(externalDegraded)
        {
            ["redis"] = new(DependencyHealthService.Unhealthy, true, 3000, "timeout")
        };
        Assert.Equal(DependencyHealthService.Unhealthy, DependencyHealthService.ComputeOverallStatus(criticalDown));
    }

    [Fact]
    public async Task CheckAllAsync_MarksUnconfiguredExternalsSkipped_AndReportsCriticalUnhealthyWhenRedisDown()
    {
        var dbFactory = Substitute.For<IDbContextFactory<TradingDbContext>>();
        dbFactory.CreateDbContextAsync(Arg.Any<CancellationToken>())
            .Returns<Task<TradingDbContext>>(_ => throw new InvalidOperationException("DB offline"));

        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.IsConnected.Returns(false);

        var dhanRest = Substitute.For<IDhanRestClient>();
        var scrip = Substitute.For<IDhanScripMasterService>();
        var feedStatus = Substitute.For<IMarketFeedStatus>();
        var tgHealth = Substitute.For<ITelegramHealthCheck>();
        tgHealth.CheckHealthAsync(Arg.Any<CancellationToken>())
            .Returns((false, true, "TELEGRAM_BOT_TOKEN not configured"));

        var svc = new DependencyHealthService(
            dbFactory,
            redis,
            dhanRest,
            scrip,
            feedStatus,
            tgHealth,
            Options.Create(new DhanOptions()),
            Options.Create(new AiOptions { Enabled = true, ApiKey = "" }),
            Options.Create(new TradingOptions()),
            SystemClock.Instance);

        var report = await svc.CheckAllAsync(bypassCache: true);

        Assert.Equal(DependencyHealthService.Unhealthy, report.Status);
        Assert.Equal(DependencyHealthService.Unhealthy, report.Dependencies["postgres"].Status);
        Assert.Equal(DependencyHealthService.Unhealthy, report.Dependencies["redis"].Status);
        Assert.Equal(DependencyHealthService.Skipped, report.Dependencies["dhanRest"].Status);
        Assert.Equal(DependencyHealthService.Skipped, report.Dependencies["dhanMarketFeed"].Status);
        Assert.Equal(DependencyHealthService.Skipped, report.Dependencies["dhanOrderFeed"].Status);
        Assert.Equal(DependencyHealthService.Skipped, report.Dependencies["dhanScripMaster"].Status);
        Assert.Equal(DependencyHealthService.Skipped, report.Dependencies["telegram"].Status);
        Assert.Equal(DependencyHealthService.Skipped, report.Dependencies["ai"].Status);
    }

    [Fact]
    public async Task CheckAllAsync_ReportsDhanDisconnectReason_AndCachesExternalProbes()
    {
        var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(now);

        var dbFactory = Substitute.For<IDbContextFactory<TradingDbContext>>();
        dbFactory.CreateDbContextAsync(Arg.Any<CancellationToken>())
            .Returns<Task<TradingDbContext>>(_ => throw new InvalidOperationException("DB offline"));

        var redisDb = Substitute.For<IDatabase>();
        redisDb.PingAsync(Arg.Any<CommandFlags>()).Returns(TimeSpan.FromMilliseconds(2));
        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.IsConnected.Returns(true);
        redis.GetDatabase(Arg.Any<int>(), Arg.Any<object>()).Returns(redisDb);

        var dhanRest = Substitute.For<IDhanRestClient>();
        dhanRest.CheckProfileHealthAsync(Arg.Any<CancellationToken>()).Returns(true);

        var scrip = Substitute.For<IDhanScripMasterService>();
        scrip.AllInstruments.Returns(new List<ScripInstrument>
        {
            new("35001", "NSE", "D", "FUTIDX", "NIFTY", "NIFTY-Dec-FUT", "NIFTY", new DateOnly(2026, 12, 31), null, null, 65, 0.05m)
        });
        scrip.LastSyncedAtUtc.Returns(now);

        var feedStatus = Substitute.For<IMarketFeedStatus>();
        feedStatus.IsMarketFeedConnected.Returns(false);
        feedStatus.IsOrderFeedConnected.Returns(true);
        feedStatus.LastMarketDisconnectCode.Returns((short)807);

        var tgHealth = Substitute.For<ITelegramHealthCheck>();
        tgHealth.CheckHealthAsync(Arg.Any<CancellationToken>())
            .Returns((true, true, "Connected as @test_bot"));

        var svc = new DependencyHealthService(
            dbFactory,
            redis,
            dhanRest,
            scrip,
            feedStatus,
            tgHealth,
            Options.Create(new DhanOptions { ClientId = "123", AccessToken = "tok" }),
            Options.Create(new AiOptions { Enabled = true, ApiKey = "k", Provider = "OpenAI", ModelId = "gpt-4o-mini" }),
            Options.Create(new TradingOptions()),
            clock);

        var first = await svc.CheckAllAsync(bypassCache: false);
        var second = await svc.CheckAllAsync(bypassCache: false);

        Assert.Equal(DependencyHealthService.Healthy, first.Dependencies["redis"].Status);
        Assert.Equal(DependencyHealthService.Healthy, first.Dependencies["dhanRest"].Status);
        Assert.Equal(DependencyHealthService.Degraded, first.Dependencies["dhanMarketFeed"].Status);
        Assert.Contains("807", first.Dependencies["dhanMarketFeed"].Detail);
        Assert.Contains("expired", first.Dependencies["dhanMarketFeed"].Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(DependencyHealthService.Healthy, first.Dependencies["dhanOrderFeed"].Status);
        Assert.Equal(DependencyHealthService.Healthy, first.Dependencies["dhanScripMaster"].Status);
        Assert.Equal(DependencyHealthService.Healthy, first.Dependencies["telegram"].Status);
        Assert.Equal(DependencyHealthService.Healthy, first.Dependencies["ai"].Status);

        // Cached for 30s so repeated health checks don't burn DhanHQ / Telegram API rate limits.
        await dhanRest.Received(1).CheckProfileHealthAsync(Arg.Any<CancellationToken>());
        await tgHealth.Received(1).CheckHealthAsync(Arg.Any<CancellationToken>());

        // bypassCache=true forces a fresh external check.
        _ = await svc.CheckAllAsync(bypassCache: true);
        await dhanRest.Received(2).CheckProfileHealthAsync(Arg.Any<CancellationToken>());
        await tgHealth.Received(2).CheckHealthAsync(Arg.Any<CancellationToken>());
        Assert.Equal(first.Dependencies["dhanRest"].Status, second.Dependencies["dhanRest"].Status);
    }

    [Fact]
    public async Task CheckAllAsync_TreatsPlaceholderAiKeyAsSkipped()
    {
        var dbFactory = Substitute.For<IDbContextFactory<TradingDbContext>>();
        dbFactory.CreateDbContextAsync(Arg.Any<CancellationToken>())
            .Returns<Task<TradingDbContext>>(_ => throw new InvalidOperationException("DB offline"));

        var redis = Substitute.For<IConnectionMultiplexer>();
        redis.IsConnected.Returns(false);

        var tgHealth = Substitute.For<ITelegramHealthCheck>();
        tgHealth.CheckHealthAsync(Arg.Any<CancellationToken>())
            .Returns((false, true, "not configured"));

        var svc = new DependencyHealthService(
            dbFactory,
            redis,
            Substitute.For<IDhanRestClient>(),
            Substitute.For<IDhanScripMasterService>(),
            Substitute.For<IMarketFeedStatus>(),
            tgHealth,
            Options.Create(new DhanOptions()),
            Options.Create(new AiOptions { Enabled = true, ApiKey = "your_llm_key", Provider = "OpenAI", ModelId = "gpt-4o-mini" }),
            Options.Create(new TradingOptions()),
            SystemClock.Instance);

        var report = await svc.CheckAllAsync(bypassCache: true);

        Assert.Equal(DependencyHealthService.Skipped, report.Dependencies["ai"].Status);
        Assert.Contains("deterministic fallback", report.Dependencies["ai"].Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FormatTelegramReport_IncludesStartupTitleLatencyAndCommands()
    {
        var report = new HealthReport(
            DependencyHealthService.Degraded,
            new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc),
            "PAPER",
            new Dictionary<string, DependencyCheckResult>
            {
                ["postgres"] = new(DependencyHealthService.Healthy, true, 4, "Connected (SELECT 1 OK)"),
                ["dhanMarketFeed"] = new(DependencyHealthService.Degraded, false, null, "Disconnected (code=807: Access token expired)"),
                ["ai"] = new(DependencyHealthService.Skipped, false, null, "API key not configured")
            });

        var startupText = DependencyHealthService.FormatTelegramReport(report, isStartup: true);
        Assert.Contains("AgentMark Started", startupText);
        Assert.Contains("DEGRADED", startupText);
        Assert.Contains("Mode: PAPER", startupText);
        Assert.Contains("IST", startupText);
        Assert.Contains("postgres (4 ms)", startupText);
        Assert.Contains("807", startupText);
        Assert.Contains("/health", startupText);
        Assert.Contains("/status", startupText);
        Assert.Contains("/kill", startupText);

        var onDemandText = DependencyHealthService.FormatTelegramReport(report, isStartup: false);
        Assert.Contains("System Health — DEGRADED", onDemandText);
    }
}
