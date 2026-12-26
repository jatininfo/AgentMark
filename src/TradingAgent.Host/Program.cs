using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Polly;
using Serilog;
using Serilog.Formatting.Compact;
using StackExchange.Redis;
using Telegram.Bot.Types;
using TradingAgent.Agent;
using TradingAgent.DhanClient;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Execution;
using TradingAgent.Host.Services;
using TradingAgent.Host.Workers;
using TradingAgent.Infrastructure.BackgroundJobs;
using TradingAgent.Infrastructure.Persistence;
using TradingAgent.Infrastructure.Redis;
using TradingAgent.Infrastructure.Telegram;
using TradingAgent.MarketData;
using TradingAgent.Strategies;

var builder = WebApplication.CreateBuilder(args);

// Serilog structured JSON logging.
builder.Host.UseSerilog((ctx, cfg) =>
{
    cfg.ReadFrom.Configuration(ctx.Configuration)
       .Enrich.FromLogContext()
       .WriteTo.Console(new RenderedCompactJsonFormatter());
});

// In Development (VS / Rider / VS Code F5), automatically load repo-root .env without overriding explicit env vars
// and without letting Docker-only hostnames (postgres/redis) override appsettings.Development.json.
if (builder.Environment.IsDevelopment())
{
    var loadedEnv = DotEnvLoader.LoadFromRepositoryRoot(builder.Environment.ContentRootPath, skipDockerOnlyHosts: true);
    if (loadedEnv is not null)
    {
        Console.WriteLine($"[Dev] Loaded .env from {loadedEnv} (explicit env vars take precedence).");
    }
}

// Strongly-typed configuration bound from appsettings.json & environment variables.
ApplyEnvOverrides(builder.Configuration);
builder.Services.Configure<TradingOptions>(builder.Configuration.GetSection(TradingOptions.SectionName));
builder.Services.Configure<DhanOptions>(builder.Configuration.GetSection(DhanOptions.SectionName));
builder.Services.Configure<RiskOptions>(builder.Configuration.GetSection(RiskOptions.SectionName));
builder.Services.Configure<StrategyOptions>(builder.Configuration.GetSection(StrategyOptions.SectionName));
builder.Services.Configure<TelegramOptions>(builder.Configuration.GetSection(TelegramOptions.SectionName));
builder.Services.Configure<AiOptions>(builder.Configuration.GetSection(AiOptions.SectionName));
builder.Services.Configure<InfrastructureOptions>(builder.Configuration.GetSection(InfrastructureOptions.SectionName));

// OpenTelemetry tracing.
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("DhanTradingAgent"))
    .WithTracing(t => t
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddOtlpExporter());

// Core clock & state.
builder.Services.AddSingleton<IClock>(SystemClock.Instance);

// PostgreSQL EF Core DbContextFactory.
var pgConn = builder.Configuration.GetSection(InfrastructureOptions.SectionName).Get<InfrastructureOptions>()?.PostgresConnectionString
             ?? "Host=localhost;Database=trading_agent;Username=trader;Password=trader";
builder.Services.AddDbContextFactory<TradingDbContext>(opt => opt.UseNpgsql(pgConn));
builder.Services.AddSingleton<ITradeProposalRepository, PostgresTradeProposalRepository>();
builder.Services.AddSingleton<IOrderAuditRepository, PostgresOrderAuditRepository>();
builder.Services.AddSingleton<IStrategySignalLogRepository, PostgresStrategySignalLogRepository>();
builder.Services.AddSingleton<IPositionRepository, PostgresPositionRepository>();

// Redis cache & distributed locks.
var redisConn = builder.Configuration.GetSection(InfrastructureOptions.SectionName).Get<InfrastructureOptions>()?.RedisConnectionString
                ?? "localhost:6379";
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
{
    var options = ConfigurationOptions.Parse(redisConn);
    options.AbortOnConnectFail = false;
    return ConnectionMultiplexer.Connect(options);
});
builder.Services.AddSingleton<IRedisStateService, RedisStateService>();

// DhanHQ HTTP clients: resilient read client (retries allowed) vs non-retrying order client (NEVER retry POST /v2/orders).
builder.Services.AddSingleton<DhanRateLimiters>();
builder.Services.AddHttpClient("DhanReadClient", (sp, client) =>
{
    var opt = sp.GetRequiredService<IOptions<DhanOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Max(5, opt.HttpTimeoutSeconds));
}).AddStandardResilienceHandler(options =>
{
    options.Retry.MaxRetryAttempts = 3;
    options.Retry.BackoffType = DelayBackoffType.Exponential;
    options.Retry.Delay = TimeSpan.FromMilliseconds(300);
});

builder.Services.AddHttpClient("DhanOrderClient", (sp, client) =>
{
    var opt = sp.GetRequiredService<IOptions<DhanOptions>>().Value;
    client.Timeout = TimeSpan.FromSeconds(Math.Max(5, opt.HttpTimeoutSeconds));
});

builder.Services.AddHttpClient<IDhanScripMasterService, DhanScripMasterService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
});

builder.Services.AddSingleton<IDhanRestClient>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    return new DhanRestClient(
        factory.CreateClient("DhanReadClient"),
        factory.CreateClient("DhanOrderClient"),
        sp.GetRequiredService<DhanRateLimiters>(),
        sp.GetRequiredService<IOptions<DhanOptions>>(),
        sp.GetRequiredService<IClock>(),
        sp.GetRequiredService<ILogger<DhanRestClient>>());
});

// MarketData pipeline.
builder.Services.AddSingleton<CandleAggregator>();
builder.Services.AddSingleton<MarketDataPipeline>();
builder.Services.AddSingleton<ITickPublisher>(sp => sp.GetRequiredService<MarketDataPipeline>());
builder.Services.AddSingleton<ICandleFeed>(sp => sp.GetRequiredService<MarketDataPipeline>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<MarketDataPipeline>());
builder.Services.AddSingleton<IOptionChainSnapshotStore, OptionChainSnapshotStore>();
builder.Services.AddSingleton<IVixProvider, DhanVixProvider>();

// WebSocket workers.
builder.Services.AddSingleton<DhanMarketFeedWorker>();
builder.Services.AddSingleton<IMarketFeedSubscriptionManager>(sp => sp.GetRequiredService<DhanMarketFeedWorker>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<DhanMarketFeedWorker>());
builder.Services.AddSingleton<DhanOrderUpdateWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<DhanOrderUpdateWorker>());
builder.Services.AddSingleton<IMarketFeedStatus, MarketFeedStatusAdapter>();

// Strategy (strictly isolated from AI, Telegram, and Broker HTTP clients).
builder.Services.AddSingleton<IStrategy>(sp =>
{
    var scripMaster = sp.GetRequiredService<IDhanScripMasterService>();
    var tradingOpt = sp.GetRequiredService<IOptions<TradingOptions>>().Value;
    return new VSqueezeOptionStrategy(
        sp.GetRequiredService<IOptions<StrategyOptions>>(),
        sp.GetRequiredService<IVixProvider>(),
        sp.GetRequiredService<IOptionChainSnapshotStore>(),
        sp.GetRequiredService<ILogger<VSqueezeOptionStrategy>>(),
        secId => scripMaster.GetBySecurityId(secId)?.UnderlyingSymbol ?? tradingOpt.PrimaryUnderlying);
});

// Execution & Risk.
builder.Services.AddSingleton<PositionSizingService>();
builder.Services.AddSingleton<IDynamicStrikeSelector, DynamicStrikeSelector>();
builder.Services.AddSingleton<PaperExecutionAdapter>();
builder.Services.AddSingleton<DhanLiveExecutionAdapter>();
builder.Services.AddSingleton<IExecutionAdapter>(sp =>
{
    var mode = sp.GetRequiredService<IOptions<TradingOptions>>().Value.ExecutionMode;
    return mode == ExecutionMode.Live
        ? sp.GetRequiredService<DhanLiveExecutionAdapter>()
        : sp.GetRequiredService<PaperExecutionAdapter>();
});
builder.Services.AddSingleton<IPositionMonitor, AdaptivePositionMonitor>();
builder.Services.AddSingleton<IPreTradeRiskGate, PreTradeRiskGate>();
builder.Services.AddSingleton<IProposalOrchestrator, ProposalOrchestrator>();
builder.Services.AddSingleton<IKillSwitchService, KillSwitchService>();

// AI Agent (Microsoft Semantic Kernel).
builder.Services.AddSingleton<IPortfolioContextProvider, PortfolioContextProvider>();
builder.Services.AddSingleton<IMarketContextProvider, MarketContextProvider>();
builder.Services.AddSingleton<INewsContextProvider, NullNewsContextProvider>();
builder.Services.AddSingleton<IAiEnrichmentAgent, SemanticKernelEnrichmentAgent>();

// Telegram HITL & background sweeper.
builder.Services.AddSingleton<TelegramHitlService>();
builder.Services.AddSingleton<ITelegramHitlService>(sp => sp.GetRequiredService<TelegramHitlService>());
builder.Services.AddSingleton<ITelegramHealthCheck>(sp => sp.GetRequiredService<TelegramHitlService>());
builder.Services.AddHostedService<ProposalExpirySweeper>();

// Host health & orchestration workers.
builder.Services.AddSingleton<DependencyHealthService>();
builder.Services.AddHostedService<StrategyExecutionWorker>();
builder.Services.AddHostedService<MarketScheduleWorker>();
builder.Services.AddHostedService<StartupNotificationWorker>();

var app = builder.Build();

// Wire live tick listeners (Redis LTP cache + AdaptivePositionMonitor).
var pipeline = app.Services.GetRequiredService<MarketDataPipeline>();
var redisState = app.Services.GetRequiredService<IRedisStateService>();
var positionMonitor = app.Services.GetRequiredService<IPositionMonitor>();
pipeline.RegisterTickListener(async (tick, ct) =>
{
    await redisState.SetLtpAsync(tick.SecurityId, tick.Ltp, ct);
    await positionMonitor.OnOptionTickAsync(tick, ct);
});

// Ensure PostgreSQL schema exists when AutoMigrateDatabase is enabled.
var infraOpt = app.Services.GetRequiredService<IOptions<InfrastructureOptions>>().Value;
if (infraOpt.AutoMigrateDatabase)
{
    try
    {
        var dbFactory = app.Services.GetRequiredService<IDbContextFactory<TradingDbContext>>();
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "PostgreSQL EnsureCreated skipped/failed at startup");
    }
}

app.MapGet("/health", async (DependencyHealthService healthService, bool? refresh, CancellationToken ct) =>
{
    var report = await healthService.CheckAllAsync(bypassCache: refresh == true, ct);
    var statusCode = report.Status == DependencyHealthService.Unhealthy
        ? StatusCodes.Status503ServiceUnavailable
        : StatusCodes.Status200OK;
    return Results.Json(report, statusCode: statusCode);
});

app.MapGet("/health/live", (IClock clock) =>
    Results.Ok(new { status = DependencyHealthService.Healthy, utc = clock.UtcNow }));

app.MapGet("/health/ready", async (DependencyHealthService healthService, CancellationToken ct) =>
{
    var report = await healthService.CheckReadinessAsync(ct);
    var statusCode = report.Status == DependencyHealthService.Unhealthy
        ? StatusCodes.Status503ServiceUnavailable
        : StatusCodes.Status200OK;
    return Results.Json(report, statusCode: statusCode);
});

app.MapGet("/status", async (
    IOptions<TradingOptions> tradingOpt,
    IMarketFeedStatus feedStatus,
    IPositionMonitor monitor,
    IRedisStateService redis,
    IVixProvider vix,
    IClock clock,
    CancellationToken ct) =>
{
    var today = IstTime.TodayIst(clock.UtcNow);
    var (halted, haltReason) = await redis.GetSystemHaltedAsync(ct);
    var pnl = await redis.GetDailyPnlAsync(today, ct);
    var losses = await redis.GetConsecutiveLossesAsync(today, ct);

    var snapshot = new SystemStatusSnapshot(
        tradingOpt.Value.ExecutionMode,
        halted,
        haltReason,
        feedStatus.IsMarketFeedConnected,
        feedStatus.IsOrderFeedConnected,
        monitor.OpenPositions.Count,
        pnl,
        0m,
        losses,
        vix.CurrentVix,
        vix.Vix5DaySlope,
        vix.RegimeLabel,
        clock.UtcNow);

    return Results.Ok(snapshot);
});

app.MapPost("/kill", async (IKillSwitchService killSwitch, CancellationToken ct) =>
{
    await killSwitch.ExecuteKillSwitchAsync("Manual HTTP /kill endpoint", ct);
    return Results.Ok(new { halted = true });
});

app.MapPost("/resume", async (IKillSwitchService killSwitch, CancellationToken ct) =>
{
    await killSwitch.ResumeAsync(ct);
    return Results.Ok(new { halted = false });
});

var telegramWebhookPath = app.Services.GetRequiredService<IOptions<TelegramOptions>>().Value.WebhookPath;
app.MapPost(telegramWebhookPath, async (
    HttpRequest httpRequest,
    Update update,
    IOptions<TelegramOptions> tgOpt,
    IProposalOrchestrator orchestrator,
    IKillSwitchService killSwitch,
    TelegramHitlService telegramService,
    DependencyHealthService healthService,
    IMarketFeedStatus feedStatus,
    IPositionMonitor monitor,
    IRedisStateService redis,
    IVixProvider vix,
    IOptions<TradingOptions> tradingOpt,
    IClock clock,
    CancellationToken ct) =>
{
    var secret = tgOpt.Value.SecretToken;
    if (!string.IsNullOrWhiteSpace(secret))
    {
        var provided = httpRequest.Headers["X-Telegram-Bot-Api-Secret-Token"].ToString();
        if (!string.Equals(secret, provided, StringComparison.Ordinal))
        {
            return Results.Unauthorized();
        }
    }

    async Task SendStatusAsync()
    {
        var today = IstTime.TodayIst(clock.UtcNow);
        var (halted, haltReason) = await redis.GetSystemHaltedAsync(ct);
        var pnl = await redis.GetDailyPnlAsync(today, ct);
        var losses = await redis.GetConsecutiveLossesAsync(today, ct);

        await telegramService.SendAlertAsync(
            $"📊 STATUS ({tradingOpt.Value.ExecutionMode})\n" +
            $"Halted: {halted} {(haltReason is null ? "" : $"({haltReason})")}\n" +
            $"Feed: Market={(feedStatus.IsMarketFeedConnected ? "UP" : "DOWN")} | Orders={(feedStatus.IsOrderFeedConnected ? "UP" : "DOWN")}\n" +
            $"Open Positions: {monitor.OpenPositions.Count}\n" +
            $"Daily P&L: ₹{pnl:+0.00;-0.00;0.00} | Consecutive Losses: {losses}\n" +
            $"VIX: {vix.CurrentVix:0.00} (5D: {vix.Vix5DaySlope:+0.00;-0.00;0.00}, {vix.RegimeLabel})",
            ct);
    }

    if (update.CallbackQuery is { } callback)
    {
        if (callback.From.Id != tgOpt.Value.OwnerChatId)
        {
            // Drop unauthorized traffic silently per spec §8.1.
            return Results.Ok();
        }

        if (string.Equals(callback.Data, "HEALTH:REFRESH", StringComparison.OrdinalIgnoreCase))
        {
            var report = await healthService.CheckAllAsync(bypassCache: true, ct);
            var text = DependencyHealthService.FormatTelegramReport(report, isStartup: false);
            if (callback.Message is not null)
            {
                await telegramService.UpdateHealthReportAsync(callback.Message.MessageId, text, ct);
            }
            else
            {
                await telegramService.SendHealthReportAsync(text, ct);
            }
            return Results.Ok();
        }

        if (string.Equals(callback.Data, "SYSTEM:STATUS", StringComparison.OrdinalIgnoreCase))
        {
            await SendStatusAsync();
            return Results.Ok();
        }

        var parsed = TelegramHitlService.ParseCallbackData(callback.Data);
        if (parsed is not null)
        {
            var (action, proposalId) = parsed.Value;
            switch (action)
            {
                case "APPROVE":
                    await orchestrator.HandleUserDecisionAsync(proposalId, approved: true, halfQuantity: false, callback.From.Id, ct);
                    break;
                case "HALF":
                    await orchestrator.HandleUserDecisionAsync(proposalId, approved: true, halfQuantity: true, callback.From.Id, ct);
                    break;
                case "REJECT":
                    await orchestrator.HandleUserDecisionAsync(proposalId, approved: false, halfQuantity: false, callback.From.Id, ct);
                    break;
            }
        }
        return Results.Ok();
    }

    if (update.Message is { Text: not null } msg && msg.Chat.Id == tgOpt.Value.OwnerChatId)
    {
        var cmd = msg.Text.Trim().Split(' ', 2)[0].Split('@', 2)[0].ToLowerInvariant();
        if (cmd == "/kill")
        {
            await killSwitch.ExecuteKillSwitchAsync("Telegram /kill command", ct);
        }
        else if (cmd == "/status")
        {
            await SendStatusAsync();
        }
        else if (cmd == "/health")
        {
            var report = await healthService.CheckAllAsync(bypassCache: true, ct);
            var text = DependencyHealthService.FormatTelegramReport(report, isStartup: false);
            await telegramService.SendHealthReportAsync(text, ct);
        }
    }

    return Results.Ok();
});

app.Run();

static void ApplyEnvOverrides(ConfigurationManager config)
{
    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["EXECUTION_MODE"] = "Trading:ExecutionMode",
        ["CAPITAL_INR"] = "Risk:CapitalInr",
        ["MAX_RISK_PER_TRADE_PCT"] = "Risk:MaxRiskPerTradePct",
        ["MAX_DAILY_DRAWDOWN_PCT"] = "Risk:MaxDailyDrawdownPct",
        ["MAX_SLIPPAGE_PCT"] = "Risk:MaxSlippagePct",
        ["MAX_OPEN_POSITIONS"] = "Risk:MaxOpenPositions",
        ["PROPOSAL_TTL_SECONDS"] = "Trading:ProposalTtlSeconds",
        ["DHAN_CLIENT_ID"] = "Dhan:ClientId",
        ["DHAN_ACCESS_TOKEN"] = "Dhan:AccessToken",
        ["TELEGRAM_BOT_TOKEN"] = "Telegram:BotToken",
        ["TELEGRAM_SECRET_TOKEN"] = "Telegram:SecretToken",
        ["TELEGRAM_OWNER_CHAT_ID"] = "Telegram:OwnerChatId",
        ["OPENAI_OR_GEMINI_API_KEY"] = "Ai:ApiKey",
        ["AI_PROVIDER"] = "Ai:Provider",
        ["AI_MODEL_ID"] = "Ai:ModelId",
        ["AI_ENDPOINT"] = "Ai:Endpoint",
        ["POSTGRES_CONNECTION_STRING"] = "Infrastructure:PostgresConnectionString",
        ["REDIS_CONNECTION_STRING"] = "Infrastructure:RedisConnectionString"
    };

    var overrides = new Dictionary<string, string?>();
    foreach (var (envKey, cfgKey) in map)
    {
        var val = Environment.GetEnvironmentVariable(envKey);
        if (!string.IsNullOrWhiteSpace(val))
        {
            overrides[cfgKey] = val;
        }
    }

    if (overrides.Count > 0)
    {
        config.AddInMemoryCollection(overrides);
    }
}
