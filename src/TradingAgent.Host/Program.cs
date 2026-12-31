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
using TradingAgent.Analytics;
using TradingAgent.DhanClient;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
using TradingAgent.Execution;
using TradingAgent.Host.Endpoints;
using TradingAgent.Host.Hubs;
using TradingAgent.Host.Services;
using TradingAgent.Host.Workers;
using TradingAgent.Infrastructure.BackgroundJobs;
using TradingAgent.Infrastructure;
using TradingAgent.Infrastructure.Persistence;
using TradingAgent.Infrastructure.Redis;
using TradingAgent.Infrastructure.Telegram;
using TradingAgent.Intelligence;
using TradingAgent.MarketData;
using TradingAgent.MarketData.Universal;
using TradingAgent.Scanners;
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
builder.Services.Configure<DashboardOptions>(builder.Configuration.GetSection(DashboardOptions.SectionName));

var dashboardOrigins = builder.Configuration.GetSection(DashboardOptions.SectionName).Get<DashboardOptions>()?.AllowedCorsOrigins
                       ?? ["http://localhost:5173", "http://127.0.0.1:5173", "http://localhost:3000", "http://127.0.0.1:3000"];
builder.Services.AddCors(opt =>
{
    opt.AddPolicy("DashboardCors", policy =>
    {
        policy.WithOrigins(dashboardOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// OpenTelemetry tracing.
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("DhanTradingAgent"))
    .WithTracing(t =>
    {
        t.AddAspNetCoreInstrumentation()
         .AddHttpClientInstrumentation();

        if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT")))
        {
            t.AddOtlpExporter();
        }
    });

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
builder.Services.AddSingleton<IPortfolioService, PortfolioService>();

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

builder.Services.AddHttpClient("DhanScripMasterClient", client =>
{
    client.Timeout = TimeSpan.FromSeconds(60);
});
builder.Services.AddSingleton<IDhanScripMasterService>(sp =>
{
    var factory = sp.GetRequiredService<IHttpClientFactory>();
    return new DhanScripMasterService(
        factory.CreateClient("DhanScripMasterClient"),
        sp.GetRequiredService<IOptions<DhanOptions>>(),
        sp.GetRequiredService<IClock>(),
        sp.GetRequiredService<ILogger<DhanScripMasterService>>());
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

// Plug-and-play Strategies (strictly isolated from AI, Telegram, and Broker HTTP clients).
Func<IServiceProvider, Func<string, string>> buildUnderlyingResolver = sp =>
{
    var scripMaster = sp.GetRequiredService<IDhanScripMasterService>();
    var tradingOpt = sp.GetRequiredService<IOptions<TradingOptions>>().Value;
    return secId => scripMaster.GetBySecurityId(secId)?.UnderlyingSymbol ?? tradingOpt.PrimaryUnderlying;
};

builder.Services.AddSingleton<IStrategy>(sp => new VSqueezeOptionStrategy(
    sp.GetRequiredService<IOptions<StrategyOptions>>(),
    sp.GetRequiredService<IVixProvider>(),
    sp.GetRequiredService<IOptionChainSnapshotStore>(),
    sp.GetRequiredService<ILogger<VSqueezeOptionStrategy>>(),
    buildUnderlyingResolver(sp)));

builder.Services.AddSingleton<IStrategy>(sp => new VwapMomentumStrategy(
    sp.GetRequiredService<IOptions<StrategyOptions>>(),
    sp.GetRequiredService<IVixProvider>(),
    sp.GetRequiredService<ILogger<VwapMomentumStrategy>>(),
    buildUnderlyingResolver(sp)));

builder.Services.AddSingleton<IStrategy>(sp => new OpeningRangeBreakoutStrategy(
    sp.GetRequiredService<IOptions<StrategyOptions>>(),
    sp.GetRequiredService<IVixProvider>(),
    sp.GetRequiredService<ILogger<OpeningRangeBreakoutStrategy>>(),
    buildUnderlyingResolver(sp)));

builder.Services.AddSingleton<IStrategyRegistry>(sp =>
{
    var mux = sp.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>();
    const string key = "agentmark:strategy_toggles";
    return new StrategyRegistry(
        sp.GetServices<IStrategy>(),
        sp.GetRequiredService<ILogger<StrategyRegistry>>(),
        async _ => (string?)await mux.GetDatabase().StringGetAsync(key),
        async (json, _) => await mux.GetDatabase().StringSetAsync(key, json));
});

// Execution & Risk (runtime-switchable Paper vs. Live routing — Paper NEVER dispatches broker orders).
builder.Services.AddSingleton<IExecutionSettingsService>(sp =>
{
    var mux = sp.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>();
    const string key = "agentmark:execution_settings";
    return new ExecutionSettingsService(
        sp.GetRequiredService<IOptions<TradingOptions>>(),
        sp.GetRequiredService<IClock>(),
        sp.GetRequiredService<ILogger<ExecutionSettingsService>>(),
        async _ => (string?)await mux.GetDatabase().StringGetAsync(key),
        async (json, _) => await mux.GetDatabase().StringSetAsync(key, json));
});
builder.Services.AddSingleton<IRuntimeConfigService>(sp =>
{
    var mux = sp.GetRequiredService<StackExchange.Redis.IConnectionMultiplexer>();
    const string cfgKey = "agentmark:runtime_config";
    return new RuntimeConfigService(
        sp.GetRequiredService<IOptions<TradingOptions>>(),
        sp.GetRequiredService<IOptions<RiskOptions>>(),
        sp.GetRequiredService<IOptions<StrategyOptions>>(),
        sp.GetRequiredService<IOptions<DhanOptions>>(),
        sp.GetRequiredService<IOptions<TelegramOptions>>(),
        sp.GetRequiredService<IOptions<AiOptions>>(),
        sp.GetRequiredService<IOptions<DashboardOptions>>(),
        sp.GetRequiredService<IOptions<NseMcpOptions>>(),
        sp.GetRequiredService<IOptions<UniversalEngineOptions>>(),
        sp.GetRequiredService<IOptions<InfrastructureOptions>>(),
        sp.GetRequiredService<IExecutionSettingsService>(),
        sp.GetRequiredService<IClock>(),
        sp.GetRequiredService<ILogger<RuntimeConfigService>>(),
        async _ => (string?)await mux.GetDatabase().StringGetAsync(cfgKey),
        async (json, _) => await mux.GetDatabase().StringSetAsync(cfgKey, json));
});
builder.Services.AddSingleton<PositionSizingService>();
builder.Services.AddSingleton<IDynamicStrikeSelector, DynamicStrikeSelector>();
builder.Services.AddSingleton<PaperExecutionAdapter>();
builder.Services.AddSingleton<DhanLiveExecutionAdapter>();
builder.Services.AddSingleton<IExecutionAdapter, DynamicExecutionAdapter>();
builder.Services.AddSingleton<IPositionMonitor, AdaptivePositionMonitor>();
builder.Services.AddSingleton<IPreTradeRiskGate, PreTradeRiskGate>();
builder.Services.AddSingleton<IAiPerformanceFeedbackService, AiPerformanceFeedbackService>();
builder.Services.AddSingleton<IAiGateEvaluator, AiGateEvaluator>();
builder.Services.AddSingleton<IProposalOrchestrator, ProposalOrchestrator>();
builder.Services.AddSingleton<IScannerSignalExecutor, ScannerSignalExecutor>();
builder.Services.AddSingleton<IKillSwitchService, KillSwitchService>();

// AI Agent (Microsoft Semantic Kernel).
builder.Services.AddSingleton<IPortfolioContextProvider, PortfolioContextProvider>();
builder.Services.AddSingleton<IMarketContextProvider, MarketContextProvider>();
builder.Services.AddSingleton<INewsContextProvider, NullNewsContextProvider>();
builder.Services.AddSingleton<IAiEnrichmentAgent, SemanticKernelEnrichmentAgent>();
builder.Services.AddSingleton<ISignalScoringWorkflow, SignalScoringWorkflow>();

// Telegram HITL & background sweeper.
builder.Services.AddSingleton<TelegramHitlService>();
builder.Services.AddSingleton<ITelegramHitlService>(sp => sp.GetRequiredService<TelegramHitlService>());
builder.Services.AddSingleton<ITelegramHealthCheck>(sp => sp.GetRequiredService<TelegramHitlService>());
builder.Services.AddSingleton<ITelegramBotMessenger>(sp => sp.GetRequiredService<TelegramHitlService>());
builder.Services.AddSingleton<TelegramUpdateHandler>();
builder.Services.AddHostedService<ProposalExpirySweeper>();
builder.Services.AddHostedService<TelegramPollingWorker>();

// Host health & orchestration workers.
builder.Services.AddSingleton<DependencyHealthService>();
builder.Services.AddSingleton<IDependencyHealthService>(sp => sp.GetRequiredService<DependencyHealthService>());
builder.Services.AddSingleton<MarketScheduleWorker>();
builder.Services.AddSingleton<IMarketSyncTrigger>(sp => sp.GetRequiredService<MarketScheduleWorker>());
builder.Services.AddHostedService<StrategyExecutionWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<MarketScheduleWorker>());
builder.Services.AddHostedService<StartupNotificationWorker>();

// Universal Market Intelligence Engine (additive modular monolith extension)
builder.Services.Configure<UniversalEngineOptions>(builder.Configuration.GetSection(UniversalEngineOptions.SectionName));
builder.Services.Configure<NseMcpOptions>(builder.Configuration.GetSection(NseMcpOptions.SectionName));
builder.Services.AddSignalR();
builder.Services.AddSingleton<IMarketRealtimePublisher, SignalRRealtimePublisher>();
builder.Services.AddSingleton<ITradingCalendar, NseTradingCalendar>();
builder.Services.AddSingleton<IDataQualityService, DataQualityService>();
builder.Services.AddSingleton<ICentralRiskEngine, CentralRiskEngine>();
builder.Services.AddSingleton<IUniversalRepository, PostgresUniversalRepository>();

builder.Services.AddHttpClient("UmeRssClient", c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient("UmeNewsApiClient", c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient("UmeMacroClient", c => c.Timeout = TimeSpan.FromSeconds(15));
builder.Services.AddHttpClient("NseMcpClient", c =>
{
    c.Timeout = TimeSpan.FromSeconds(30);
    c.DefaultRequestHeaders.UserAgent.ParseAdd("AgentMark/1.0 (+NSE-MCP-Client)");
});
builder.Services.AddSingleton<INseMcpClient>(sp => new NseMcpClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("NseMcpClient"),
    sp.GetRequiredService<IOptions<NseMcpOptions>>(),
    sp.GetRequiredService<IClock>(),
    sp.GetRequiredService<ILogger<NseMcpClient>>()));

builder.Services.AddSingleton<RssNewsProvider>(sp => new RssNewsProvider(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("UmeRssClient"),
    sp.GetRequiredService<IOptions<UniversalEngineOptions>>(),
    sp.GetRequiredService<IClock>(),
    sp.GetRequiredService<ILogger<RssNewsProvider>>()));
builder.Services.AddSingleton<LicensedNewsApiProvider>(sp => new LicensedNewsApiProvider(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("UmeNewsApiClient"),
    sp.GetRequiredService<IOptions<UniversalEngineOptions>>(),
    sp.GetRequiredService<IClock>(),
    sp.GetRequiredService<ILogger<LicensedNewsApiProvider>>()));
builder.Services.AddSingleton<INewsProvider>(sp => sp.GetRequiredService<RssNewsProvider>());
builder.Services.AddSingleton<INewsProvider>(sp => sp.GetRequiredService<LicensedNewsApiProvider>());

builder.Services.AddSingleton<IMacroDataProvider>(sp => new AutomatedMacroProvider(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("UmeMacroClient"),
    sp.GetRequiredService<IOptions<UniversalEngineOptions>>(),
    sp.GetRequiredService<IClock>(),
    sp.GetRequiredService<ILogger<AutomatedMacroProvider>>()));
builder.Services.AddSingleton<PublicYahooFinanceClient>(sp => new PublicYahooFinanceClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("UmeMacroClient"),
    sp.GetRequiredService<IClock>(),
    sp.GetRequiredService<ILogger<PublicYahooFinanceClient>>()));
builder.Services.AddSingleton<PublicSentimentClient>(sp => new PublicSentimentClient(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("UmeRssClient"),
    sp.GetRequiredService<IClock>(),
    sp.GetRequiredService<ILogger<PublicSentimentClient>>()));
builder.Services.AddSingleton<IFundamentalsProvider>(sp => new PublicFundamentalsProvider(
    sp.GetRequiredService<IHttpClientFactory>().CreateClient("UmeMacroClient"),
    sp.GetRequiredService<PublicYahooFinanceClient>(),
    sp.GetRequiredService<IClock>(),
    sp.GetRequiredService<ILogger<PublicFundamentalsProvider>>()));
builder.Services.AddSingleton<IFiiDiiProvider, UnconfiguredFiiDiiProvider>();

builder.Services.AddSingleton<ProviderRegistry>(sp =>
{
    var dhan = sp.GetRequiredService<IOptions<DhanOptions>>().Value;
    var ume = sp.GetRequiredService<IOptions<UniversalEngineOptions>>().Value;
    var nseOpt = sp.GetRequiredService<IOptions<NseMcpOptions>>().Value;
    var nseMcp = sp.GetRequiredService<INseMcpClient>();
    var dhanRest = sp.GetRequiredService<IDhanRestClient>();
    var reg = new ProviderRegistry(sp.GetRequiredService<IClock>());
    reg.Register("DHAN_HQ", "DhanHQ v2 API", "MarketData", 1, true,
        ["LiveQuotes", "IntradayCandles", "DailyCandles", "OptionChain", "IndiaVix", "InstrumentMaster"],
        dhan.DataRateLimitPerSecond, "env:DHAN_CLIENT_ID / DHAN_ACCESS_TOKEN",
        !string.IsNullOrWhiteSpace(dhan.ClientId) && !string.IsNullOrWhiteSpace(dhan.AccessToken),
        async ct => { var ok = await dhanRest.CheckProfileHealthAsync(ct); return (ok, ok ? "GET /v2/profile OK" : "DhanHQ profile health failed"); });
    reg.Register("NSE_MCP_BHAVCOPY", "NSE Official Bhavcopy MCP", "MarketData", 2, false,
        ["BhavcopyEOD", "DailyCandles", "MarketBreadth", "MarketMood", "52WeekHighLow", "CorporateActions", "IndexSnapshot"],
        2, "public:mcp.nseindia.in/bhavcopy/cm/mcp",
        nseOpt.Enabled,
        async ct => { var r = await nseMcp.CheckHealthAsync(ct); return (r.Bhavcopy.Healthy, r.Bhavcopy.Healthy ? $"{r.Bhavcopy.ToolCount} tools ready" : (r.Bhavcopy.Error ?? "Unavailable")); });
    reg.Register("NSE_MCP_LIVE", "NSE Official CM Live MCP", "MarketData", 3, false,
        ["DelayedQuotes", "LiveIndices", "TopMovers"],
        2, "public:mcp.nseindia.in/cmmkt/mcp",
        nseOpt.Enabled,
        async ct => { var r = await nseMcp.CheckHealthAsync(ct); return (r.MarketLive.Healthy, r.MarketLive.Healthy ? $"{r.MarketLive.ToolCount} tools ready" : (r.MarketLive.Error ?? "Unavailable")); });
    reg.Register("PUBLIC_YAHOO_FINANCE", "Yahoo Finance Public Chart & 52W", "MarketData", 4, false,
        ["DailyCandles", "Commodities", "Indices", "52WeekHighLow"],
        2, "public:query1.finance.yahoo.com", true);
    reg.Register("PUBLIC_SCREENER_IN", "Screener.in Public Fundamentals", "Fundamentals", 1, true,
        ["PeRatio", "PbRatio", "Roe", "Roce", "MarketCap", "52WeekHighLow"],
        1, "public:screener.in", true);
    reg.Register("OFFICIAL_RSS", "Official Public RSS (RBI / SEBI)", "News", 1, true,
        ["NewsHeadlines", "RegulatoryReleases", "MacroEvents"], 1, "public:rss-feeds", ume.RssFeeds.Length > 0);
    reg.Register("PUBLIC_GOOGLE_NEWS_RSS", "Google News RSS (Per-Symbol)", "News", 2, false,
        ["SymbolNews", "SentimentScoring"], 1, "public:news.google.com/rss", true);
    reg.Register("PUBLIC_GDELT", "GDELT Project Global Tone", "News", 3, false,
        ["NewsToneChart"], 1, "public:api.gdeltproject.org", true);
    reg.Register("NEWS_API", "Licensed News API", "News", 4, false,
        ["GlobalNews", "GeopoliticalEvents"], 1, "env:NEWS_API_KEY", !string.IsNullOrWhiteSpace(ume.NewsApiKey));
    reg.Register("AUTO_MACRO", "ECB Official FX + FRED Macro", "Macro", 1, true,
        ["UsdInr", "BrentCrude", "WtiCrude", "Us10YearYield"], 1, "public:ecb + env:FRED_API_KEY",
        ume.EnableEcbFxFeed || !string.IsNullOrWhiteSpace(ume.FredApiKey));
    reg.Register("FII_DII_API", "FII / DII Flows Provider", "Flows", 1, true,
        ["FiiNetFlows", "DiiNetFlows"], 1, "env:FII_DII_API_KEY", false);
    return reg;
});
builder.Services.AddSingleton<IProviderRegistry>(sp => sp.GetRequiredService<ProviderRegistry>());

builder.Services.AddSingleton<IScannerDataAccessor, DhanScannerDataAccessor>();
builder.Services.AddSingleton<IScanner, EodScanner>();
builder.Services.AddSingleton<IScanner, PreMarketScanner>();
builder.Services.AddSingleton<IScanner, LiveIntradayScanner>();
builder.Services.AddSingleton<IScanner, NiftyOptionsScanner>();
builder.Services.AddSingleton<IScanner, Recovery52WeekScanner>();
builder.Services.AddSingleton<IScanner, BreakoutMomentumScanner>();
builder.Services.AddSingleton<IScanner, DerivativesOiScanner>();
builder.Services.AddSingleton<IScanner, SmcScanner>();
builder.Services.AddSingleton<IScanner, VwapVolumeProfileScanner>();
builder.Services.AddSingleton<IScanner, BreadthSectorScanner>();
builder.Services.AddSingleton<IScanner, NewsIntelligenceScanner>();
builder.Services.AddSingleton<IScanner, PerformanceTrackerScanner>();
builder.Services.AddSingleton<IScannerOrchestrator, ScannerOrchestrator>();
builder.Services.AddSingleton<IUnderlyingScoringService, UnderlyingScoringService>();
builder.Services.AddSingleton<BacktestEngineService>();
builder.Services.AddHostedService<UniversalEngineSchedulerWorker>();

var app = builder.Build();

app.UseCors("DashboardCors");

app.UseExceptionHandler(errApp =>
{
    errApp.Run(async context =>
    {
        var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
        var ex = feature?.Error;
        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("GlobalExceptionHandler");
        if (ex is not null)
        {
            logger.LogError(ex, "Unhandled exception on {Method} {Path}", context.Request.Method, context.Request.Path);
        }

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            error = ex?.Message ?? "An unexpected server error occurred.",
            detail = ex?.InnerException?.Message ?? ex?.GetType().Name,
            exceptionType = ex?.GetType().Name ?? "Exception",
            path = context.Request.Path.Value,
            generatedAtUtc = DateTime.UtcNow
        });
    });
});

// Wire live tick listeners (Redis LTP cache + AdaptivePositionMonitor + throttled MarketMap SignalR push).
var pipeline = app.Services.GetRequiredService<MarketDataPipeline>();
var redisState = app.Services.GetRequiredService<IRedisStateService>();
var positionMonitor = app.Services.GetRequiredService<IPositionMonitor>();
var realtimePub = app.Services.GetService<IMarketRealtimePublisher>();
var lastQuotePushMs = new System.Collections.Concurrent.ConcurrentDictionary<string, long>(StringComparer.Ordinal);
pipeline.RegisterTickListener(async (tick, ct) =>
{
    await redisState.SetLtpAsync(tick.SecurityId, tick.Ltp, ct);
    await positionMonitor.OnOptionTickAsync(tick, ct);
    if (realtimePub is not null && tick.Ltp > 0m)
    {
        var nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var prevMs = lastQuotePushMs.GetOrAdd(tick.SecurityId, 0L);
        if (nowMs - prevMs >= 250 && lastQuotePushMs.TryUpdate(tick.SecurityId, nowMs, prevMs))
        {
            _ = realtimePub.PublishAsync("MarketMap", "QuoteUpdated", new
            {
                securityId = tick.SecurityId,
                ltp = tick.Ltp,
                utc = tick.LastTradedTimeUtc
            }, CancellationToken.None);
        }
    }
});

// Ensure PostgreSQL schema exists when AutoMigrateDatabase is enabled (idempotent for existing volumes).
var infraOpt = app.Services.GetRequiredService<IOptions<InfrastructureOptions>>().Value;
if (infraOpt.AutoMigrateDatabase)
{
    var dbFactory = app.Services.GetRequiredService<IDbContextFactory<TradingDbContext>>();
    try
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "PostgreSQL EnsureCreated skipped/failed at startup");
    }

    try
    {
        await PortfolioSchemaBootstrapper.EnsureSchemaAsync(dbFactory);
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "PostgreSQL PortfolioSchemaBootstrapper skipped/failed at startup");
    }

    try
    {
        await UniversalSchemaBootstrapper.EnsureTablesCreatedAsync(dbFactory);
    }
    catch (Exception ex)
    {
        app.Logger.LogWarning(ex, "PostgreSQL UniversalSchemaBootstrapper skipped/failed at startup");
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

    decimal unrealizedPnl = 0m;
    foreach (var pos in monitor.OpenPositions)
    {
        var ltp = await redis.GetLtpAsync(pos.OptionSecurityId, ct);
        if (ltp.HasValue)
        {
            unrealizedPnl += (ltp.Value - pos.EntryPrice) * pos.RemainingQuantity;
        }
    }

    var snapshot = new SystemStatusSnapshot(
        tradingOpt.Value.ExecutionMode,
        halted,
        haltReason,
        feedStatus.IsMarketFeedConnected,
        feedStatus.IsOrderFeedConnected,
        monitor.OpenPositions.Count,
        pnl,
        unrealizedPnl,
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
}).AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: true));

app.MapPost("/resume", async (IKillSwitchService killSwitch, CancellationToken ct) =>
{
    await killSwitch.ResumeAsync(ct);
    return Results.Ok(new { halted = false });
}).AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: true));

app.MapDashboardEndpoints();
app.MapUniversalEngineEndpoints();
app.MapNseMcpEndpoints();
app.MapHub<MarketHub>("/hubs/market");

// Restore runtime configuration & execution settings persisted in Redis (if any).
try
{
    await app.Services.GetRequiredService<IRuntimeConfigService>().LoadAsync();
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Skipped loading persisted runtime config from Redis");
}
try
{
    await app.Services.GetRequiredService<IExecutionSettingsService>().LoadAsync();
}
catch (Exception ex)
{
    app.Logger.LogWarning(ex, "Skipped loading persisted execution settings from Redis");
}

var telegramWebhookPath = app.Services.GetRequiredService<IOptions<TelegramOptions>>().Value.WebhookPath;
app.MapPost(telegramWebhookPath, async (
    HttpRequest httpRequest,
    Update update,
    IOptions<TelegramOptions> tgOpt,
    TelegramUpdateHandler handler,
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

    await handler.HandleUpdateAsync(update, ct);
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
        ["PER_TRADE_CAPITAL_PCT"] = "Risk:PerTradeCapitalPct",
        ["MAX_DAILY_DRAWDOWN_PCT"] = "Risk:MaxDailyDrawdownPct",
        ["MAX_SLIPPAGE_PCT"] = "Risk:MaxSlippagePct",
        ["MAX_OPEN_POSITIONS"] = "Risk:MaxOpenPositions",
        ["MAX_TOTAL_LOSS_PER_TRADE_INR"] = "Risk:MaximumTotalLossPerTradeInr",
        ["PREFERRED_OPTION_STOP_POINTS"] = "Risk:PreferredOptionStopPoints",
        ["MINIMUM_REWARD_RISK"] = "Risk:MinimumRewardRisk",
        ["PROPOSAL_TTL_SECONDS"] = "Trading:ProposalTtlSeconds",
        ["DHAN_CLIENT_ID"] = "Dhan:ClientId",
        ["DHAN_ACCESS_TOKEN"] = "Dhan:AccessToken",
        ["TELEGRAM_BOT_TOKEN"] = "Telegram:BotToken",
        ["TELEGRAM_SECRET_TOKEN"] = "Telegram:SecretToken",
        ["TELEGRAM_OWNER_CHAT_ID"] = "Telegram:OwnerChatId",
        ["TELEGRAM_POLLING_MODE"] = "Telegram:PollingMode",
        ["OPENAI_OR_GEMINI_API_KEY"] = "Ai:ApiKey",
        ["AI_PROVIDER"] = "Ai:Provider",
        ["AI_MODEL_ID"] = "Ai:ModelId",
        ["AI_ENDPOINT"] = "Ai:Endpoint",
        ["POSTGRES_CONNECTION_STRING"] = "Infrastructure:PostgresConnectionString",
        ["REDIS_CONNECTION_STRING"] = "Infrastructure:RedisConnectionString",
        ["DASHBOARD_AUTH_TOKEN"] = "Dashboard:AuthToken",
        ["DASHBOARD_REQUIRE_AUTH_FOR_READS"] = "Dashboard:RequireAuthForReads",
        ["DASHBOARD_STREAM_INTERVAL_SECONDS"] = "Dashboard:StreamIntervalSeconds",
        ["NEWS_API_KEY"] = "UniversalEngine:NewsApiKey",
        ["FRED_API_KEY"] = "UniversalEngine:FredApiKey",
        ["ALPHA_VANTAGE_API_KEY"] = "UniversalEngine:AlphaVantageApiKey",
        ["TWELVE_DATA_API_KEY"] = "UniversalEngine:TwelveDataApiKey",
        ["AUTO_EXECUTE_IN_PAPER_MODE"] = "Trading:AutoExecuteInPaperMode",
        ["AUTO_EXECUTE_IN_LIVE_MODE"] = "Trading:AutoExecuteInLiveMode",
        ["AUTO_EXECUTE_SCANNER_SIGNALS"] = "Trading:AutoExecuteScannerSignals",
        ["NOTIFY_TELEGRAM_ON_ALL_SIGNALS"] = "Trading:NotifyTelegramOnAllSignals",
        ["NOTIFY_TELEGRAM_ON_SCANNER_SIGNALS"] = "UniversalEngine:NotifyTelegramOnScannerSignals",
        ["SCANNER_TELEGRAM_COOLDOWN_SECONDS"] = "UniversalEngine:ScannerTelegramCooldownSeconds",
        ["NSE_MCP_ENABLED"] = "NseMcp:Enabled",
        ["NSE_MCP_BHAVCOPY_URL"] = "NseMcp:BhavcopyEndpoint",
        ["NSE_MCP_LIVE_URL"] = "NseMcp:MarketLiveEndpoint",
        ["NSE_MCP_USE_AS_FALLBACK"] = "NseMcp:UseAsFallbackForDhan",
        ["NSE_MCP_TIMEOUT_SECONDS"] = "NseMcp:TimeoutSeconds"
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
