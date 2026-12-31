using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;

namespace TradingAgent.Host.Services;

public sealed record RuntimeConfigPatch(
    TradingConfigPatch? Trading = null,
    RiskConfigPatch? Risk = null,
    StrategyConfigPatch? Strategy = null,
    DhanConfigPatch? Dhan = null,
    TelegramConfigPatch? Telegram = null,
    AiConfigPatch? Ai = null,
    DashboardConfigPatch? Dashboard = null,
    NseMcpConfigPatch? NseMcp = null,
    UniversalEngineConfigPatch? UniversalEngine = null,
    InfrastructureConfigPatch? Infrastructure = null,
    string? ConfirmLivePhrase = null);

public sealed record TradingConfigPatch(
    string? ExecutionMode = null,
    string? PrimaryUnderlying = null,
    string? PrimarySpotSecurityId = null,
    string? PrimarySpotSegment = null,
    string? IndiaVixSecurityId = null,
    string? BankNiftySecurityId = null,
    int? DefaultNiftyLotSize = null,
    bool? EnableStockBasket = null,
    string[]? StockBasketSymbols = null,
    int? ProposalTtlSeconds = null,
    int? OptionChainPollIntervalSeconds = null,
    string? ScripMasterSyncTimeIst = null,
    string? TokenHealthCheckTimeIst = null,
    string? HardSquareOffTimeIst = null,
    bool? AutoExecuteInPaperMode = null,
    bool? AutoExecuteInLiveMode = null,
    bool? AutoExecuteScannerSignals = null,
    bool? NotifyTelegramOnAllSignals = null);

public sealed record RiskConfigPatch(
    decimal? CapitalInr = null,
    decimal? MaxRiskPerTradePct = null,
    decimal? PerTradeCapitalPct = null,
    decimal? MaxDailyDrawdownPct = null,
    decimal? MaxSlippagePct = null,
    int? MaxConsecutiveLosses = null,
    int? MaxOpenPositions = null,
    int? SymbolCooldownMinutes = null,
    bool? AllowOneLotFloorOverride = null,
    decimal? BacktestCostPerLotRoundTripInr = null,
    decimal? MaximumTotalLossPerTradeInr = null,
    decimal? PreferredOptionStopPoints = null,
    decimal? MinimumRewardRisk = null,
    bool? IncludeChargesInRisk = null,
    bool? IncludeSlippageInRisk = null,
    string? AiApprovalMode = null,
    bool? EnableAiDisagreementGate = null,
    int? MinimumAiConfidenceScore = null,
    bool? BlockOnAiFallback = null,
    bool? AiHistoricalFeedbackEnabled = null,
    int? AiHistoricalFeedbackMinimumSamples = null,
    int? AiHistoricalFeedbackLookbackTrades = null);

public sealed record StrategyConfigPatch(
    string? Name = null,
    string? MorningWindowStartIst = null,
    string? MorningWindowEndIst = null,
    string? AfternoonWindowStartIst = null,
    string? AfternoonWindowEndIst = null,
    int? BollingerPeriod = null,
    double? BollingerStdDev = null,
    int? KeltnerPeriod = null,
    double? KeltnerAtrMultiplier = null,
    int? EmaTrendPeriod = null,
    int? EmaRunnerPeriod = null,
    int? VolumeSmaPeriod = null,
    int? AtrPeriod = null,
    int? MinConsecutiveSqueezeBars = null,
    int? SqueezeLookbackBars = null,
    decimal? LongCandleCloseMinRatio = null,
    decimal? ShortCandleCloseMaxRatio = null,
    decimal? MinRvol = null,
    decimal? ExplosiveRvol = null,
    decimal? OiAdditionDominanceRatio = null,
    int? OiLookbackMinutes = null,
    decimal? LowVixThreshold = null,
    bool? BlockTradesBelowLowVix = null,
    decimal? HighVixThreshold = null,
    decimal? HighVixStopWidenFactor = null,
    long? MinOptionOpenInterest = null,
    decimal? MaxBidAskSpreadPct = null);

public sealed record DhanConfigPatch(
    string? ClientId = null,
    string? AccessToken = null,
    bool? ClearAccessToken = null,
    string? RestBaseUrl = null,
    string? MarketFeedWsUrl = null,
    string? OrderUpdateWsUrl = null,
    string? ScripMasterCsvUrl = null,
    int? OrderRateLimitPerSecond = null,
    int? DataRateLimitPerSecond = null,
    int? OptionChainMinIntervalMs = null,
    int? WsHeartbeatWatchdogSeconds = null,
    int? HttpTimeoutSeconds = null,
    bool? UseStopLossLimitOnOptions = null,
    decimal? StopLossLimitBufferPct = null);

public sealed record TelegramConfigPatch(
    string? BotToken = null,
    bool? ClearBotToken = null,
    string? SecretToken = null,
    bool? ClearSecretToken = null,
    long? OwnerChatId = null,
    string? PollingMode = null,
    string? WebhookPath = null);

public sealed record AiConfigPatch(
    bool? Enabled = null,
    string? Provider = null,
    string? ModelId = null,
    string? ApiKey = null,
    bool? ClearApiKey = null,
    string? Endpoint = null,
    int? TimeoutSeconds = null);

public sealed record DashboardConfigPatch(
    string? AuthToken = null,
    bool? ClearAuthToken = null,
    bool? RequireAuthForReads = null,
    int? StreamIntervalSeconds = null);

public sealed record NseMcpConfigPatch(
    bool? Enabled = null,
    string? BhavcopyEndpoint = null,
    string? MarketLiveEndpoint = null,
    int? TimeoutSeconds = null,
    int? MinRequestIntervalMs = null,
    bool? UseAsFallbackForDhan = null,
    string? BhavcopySyncTimeIst = null,
    int? CacheTtlSeconds = null);

public sealed record UniversalEngineConfigPatch(
    bool? EnableBackgroundSchedulers = null,
    bool? ScannersRecommendationsOnly = null,
    int? MaxQuoteAgeSeconds = null,
    int? MaxOptionChainAgeSeconds = null,
    int? MaxCandleDelaySeconds = null,
    int? MaxNewsAgeHours = null,
    int? ProviderHealthIntervalSeconds = null,
    int? LiveScannerIntervalSeconds = null,
    int? NewsPollIntervalSeconds = null,
    int? MacroPollIntervalSeconds = null,
    string[]? DefaultEquityUniverse = null,
    string[]? RssFeeds = null,
    string? NewsApiKey = null,
    bool? ClearNewsApiKey = null,
    string? NewsApiBaseUrl = null,
    string? AlphaVantageApiKey = null,
    bool? ClearAlphaVantageApiKey = null,
    string? TwelveDataApiKey = null,
    bool? ClearTwelveDataApiKey = null,
    string? FredApiKey = null,
    bool? ClearFredApiKey = null,
    bool? EnableEcbFxFeed = null,
    bool? NotifyTelegramOnScannerSignals = null,
    int? ScannerTelegramCooldownSeconds = null);

public sealed record InfrastructureConfigPatch(
    bool? AutoMigrateDatabase = null,
    int? ProposalSweeperIntervalSeconds = null);

public interface IRuntimeConfigService
{
    DateTime? LastUpdatedAtUtc { get; }
    Task LoadAsync(CancellationToken ct = default);
    object BuildMaskedConfigResponse();
    Task<(bool Succeeded, string? Error, IReadOnlyList<string> ChangedSections, bool DhanCredentialsChanged)> ApplyPatchAsync(
        RuntimeConfigPatch patch,
        CancellationToken ct = default);
}

/// <summary>
/// Manages live editable runtime configuration across all application option singletons,
/// persists overrides to Redis so updates survive restarts, and strictly masks ONLY secret values.
/// </summary>
public sealed class RuntimeConfigService : IRuntimeConfigService
{
    private sealed class PersistedConfigEnvelope
    {
        public DateTime UpdatedAtUtc { get; set; }
        public TradingOptions? Trading { get; set; }
        public RiskOptions? Risk { get; set; }
        public StrategyOptions? Strategy { get; set; }
        public DhanOptions? Dhan { get; set; }
        public TelegramOptions? Telegram { get; set; }
        public AiOptions? Ai { get; set; }
        public DashboardOptions? Dashboard { get; set; }
        public NseMcpOptions? NseMcp { get; set; }
        public UniversalEngineOptions? UniversalEngine { get; set; }
        public InfrastructureOptions? Infrastructure { get; set; }
    }

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Regex ConnSecretRegex = new(
        @"(Password|Pwd|Secret|Token)\s*=\s*[^;]*",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly TradingOptions _trading;
    private readonly RiskOptions _risk;
    private readonly StrategyOptions _strategy;
    private readonly DhanOptions _dhan;
    private readonly TelegramOptions _telegram;
    private readonly AiOptions _ai;
    private readonly DashboardOptions _dashboard;
    private readonly NseMcpOptions _nseMcp;
    private readonly UniversalEngineOptions _ume;
    private readonly InfrastructureOptions _infra;
    private readonly IExecutionSettingsService _execSettings;
    private readonly IClock _clock;
    private readonly ILogger<RuntimeConfigService> _logger;
    private readonly Func<CancellationToken, Task<string?>>? _loadJsonAsync;
    private readonly Func<string, CancellationToken, Task>? _saveJsonAsync;
    private readonly SemaphoreSlim _lock = new(1, 1);

    public DateTime? LastUpdatedAtUtc { get; private set; }

    public RuntimeConfigService(
        IOptions<TradingOptions> trading,
        IOptions<RiskOptions> risk,
        IOptions<StrategyOptions> strategy,
        IOptions<DhanOptions> dhan,
        IOptions<TelegramOptions> telegram,
        IOptions<AiOptions> ai,
        IOptions<DashboardOptions> dashboard,
        IOptions<NseMcpOptions> nseMcp,
        IOptions<UniversalEngineOptions> ume,
        IOptions<InfrastructureOptions> infra,
        IExecutionSettingsService execSettings,
        IClock clock,
        ILogger<RuntimeConfigService> logger,
        Func<CancellationToken, Task<string?>>? loadJsonAsync = null,
        Func<string, CancellationToken, Task>? saveJsonAsync = null)
    {
        _trading = trading.Value;
        _risk = risk.Value;
        _strategy = strategy.Value;
        _dhan = dhan.Value;
        _telegram = telegram.Value;
        _ai = ai.Value;
        _dashboard = dashboard.Value;
        _nseMcp = nseMcp.Value;
        _ume = ume.Value;
        _infra = infra.Value;
        _execSettings = execSettings;
        _clock = clock;
        _logger = logger;
        _loadJsonAsync = loadJsonAsync;
        _saveJsonAsync = saveJsonAsync;
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        if (_loadJsonAsync is null) return;
        await _lock.WaitAsync(ct);
        try
        {
            var json = await _loadJsonAsync(ct);
            if (string.IsNullOrWhiteSpace(json)) return;

            var env = JsonSerializer.Deserialize<PersistedConfigEnvelope>(json, JsonOpts);
            if (env is null) return;

            if (env.Trading is not null) CopyTrading(env.Trading, _trading);
            if (env.Risk is not null) CopyRisk(env.Risk, _risk);
            if (env.Strategy is not null) CopyStrategy(env.Strategy, _strategy);
            if (env.Dhan is not null) CopyDhan(env.Dhan, _dhan);
            if (env.Telegram is not null) CopyTelegram(env.Telegram, _telegram);
            if (env.Ai is not null) CopyAi(env.Ai, _ai);
            if (env.Dashboard is not null) CopyDashboard(env.Dashboard, _dashboard);
            if (env.NseMcp is not null) CopyNseMcp(env.NseMcp, _nseMcp);
            if (env.UniversalEngine is not null) CopyUme(env.UniversalEngine, _ume);
            if (env.Infrastructure is not null)
            {
                _infra.AutoMigrateDatabase = env.Infrastructure.AutoMigrateDatabase;
                _infra.ProposalSweeperIntervalSeconds = env.Infrastructure.ProposalSweeperIntervalSeconds;
            }

            LastUpdatedAtUtc = env.UpdatedAtUtc;
            _logger.LogInformation("Loaded persisted runtime configuration from Redis (updatedAt={UpdatedAt}, MaxOpenPositions={MaxOpen})",
                env.UpdatedAtUtc, _risk.MaxOpenPositions);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load persisted runtime config from Redis; retaining appsettings/env values");
        }
        finally
        {
            _lock.Release();
        }
    }

    public object BuildMaskedConfigResponse()
    {
        var exec = _execSettings.Current;
        return new
        {
            trading = new
            {
                executionMode = exec.ExecutionMode.ToString().ToUpperInvariant(),
                primaryUnderlying = _trading.PrimaryUnderlying,
                primarySpotSecurityId = _trading.PrimarySpotSecurityId,
                primarySpotSegment = _trading.PrimarySpotSegment,
                indiaVixSecurityId = _trading.IndiaVixSecurityId,
                bankNiftySecurityId = _trading.BankNiftySecurityId,
                defaultNiftyLotSize = _trading.DefaultNiftyLotSize,
                enableStockBasket = _trading.EnableStockBasket,
                stockBasketSymbols = _trading.StockBasketSymbols,
                proposalTtlSeconds = _trading.ProposalTtlSeconds,
                optionChainPollIntervalSeconds = _trading.OptionChainPollIntervalSeconds,
                scripMasterSyncTimeIst = _trading.ScripMasterSyncTimeIst.ToString("HH:mm"),
                tokenHealthCheckTimeIst = _trading.TokenHealthCheckTimeIst.ToString("HH:mm"),
                hardSquareOffTimeIst = _trading.HardSquareOffTimeIst.ToString("HH:mm"),
                autoExecuteInPaperMode = exec.AutoExecuteInPaperMode,
                autoExecuteInLiveMode = exec.AutoExecuteInLiveMode,
                autoExecuteScannerSignals = exec.AutoExecuteScannerSignals,
                notifyTelegramOnAllSignals = exec.NotifyTelegramOnAllSignals
            },
            risk = new
            {
                capitalInr = _risk.CapitalInr,
                maxRiskPerTradePct = _risk.MaxRiskPerTradePct,
                perTradeCapitalPct = _risk.EffectivePerTradeCapitalPct,
                maxDailyDrawdownPct = _risk.MaxDailyDrawdownPct,
                maxSlippagePct = _risk.MaxSlippagePct,
                maxConsecutiveLosses = _risk.MaxConsecutiveLosses,
                maxOpenPositions = _risk.MaxOpenPositions,
                symbolCooldownMinutes = _risk.SymbolCooldownMinutes,
                allowOneLotFloorOverride = _risk.AllowOneLotFloorOverride,
                backtestCostPerLotRoundTripInr = _risk.BacktestCostPerLotRoundTripInr,
                maximumTotalLossPerTradeInr = _risk.MaximumTotalLossPerTradeInr,
                preferredOptionStopPoints = _risk.PreferredOptionStopPoints,
                minimumRewardRisk = _risk.MinimumRewardRisk,
                includeChargesInRisk = _risk.IncludeChargesInRisk,
                includeSlippageInRisk = _risk.IncludeSlippageInRisk,
                aiApprovalMode = _risk.AiApprovalMode.ToString(),
                enableAiDisagreementGate = _risk.EnableAiDisagreementGate,
                minimumAiConfidenceScore = _risk.MinimumAiConfidenceScore,
                blockOnAiFallback = _risk.BlockOnAiFallback,
                aiHistoricalFeedbackEnabled = _risk.AiHistoricalFeedbackEnabled,
                aiHistoricalFeedbackMinimumSamples = _risk.AiHistoricalFeedbackMinimumSamples,
                aiHistoricalFeedbackLookbackTrades = _risk.AiHistoricalFeedbackLookbackTrades
            },
            strategy = new
            {
                name = _strategy.Name,
                morningWindow = $"{_strategy.MorningWindowStartIst:HH:mm}–{_strategy.MorningWindowEndIst:HH:mm} IST",
                afternoonWindow = $"{_strategy.AfternoonWindowStartIst:HH:mm}–{_strategy.AfternoonWindowEndIst:HH:mm} IST",
                morningWindowStartIst = _strategy.MorningWindowStartIst.ToString("HH:mm"),
                morningWindowEndIst = _strategy.MorningWindowEndIst.ToString("HH:mm"),
                afternoonWindowStartIst = _strategy.AfternoonWindowStartIst.ToString("HH:mm"),
                afternoonWindowEndIst = _strategy.AfternoonWindowEndIst.ToString("HH:mm"),
                bollingerPeriod = _strategy.BollingerPeriod,
                bollingerStdDev = _strategy.BollingerStdDev,
                keltnerPeriod = _strategy.KeltnerPeriod,
                keltnerAtrMultiplier = _strategy.KeltnerAtrMultiplier,
                emaTrendPeriod = _strategy.EmaTrendPeriod,
                emaRunnerPeriod = _strategy.EmaRunnerPeriod,
                volumeSmaPeriod = _strategy.VolumeSmaPeriod,
                atrPeriod = _strategy.AtrPeriod,
                minConsecutiveSqueezeBars = _strategy.MinConsecutiveSqueezeBars,
                squeezeLookbackBars = _strategy.SqueezeLookbackBars,
                longCandleCloseMinRatio = _strategy.LongCandleCloseMinRatio,
                shortCandleCloseMaxRatio = _strategy.ShortCandleCloseMaxRatio,
                minRvol = _strategy.MinRvol,
                explosiveRvol = _strategy.ExplosiveRvol,
                oiAdditionDominanceRatio = _strategy.OiAdditionDominanceRatio,
                oiLookbackMinutes = _strategy.OiLookbackMinutes,
                lowVixThreshold = _strategy.LowVixThreshold,
                blockTradesBelowLowVix = _strategy.BlockTradesBelowLowVix,
                highVixThreshold = _strategy.HighVixThreshold,
                highVixStopWidenFactor = _strategy.HighVixStopWidenFactor,
                minOptionOpenInterest = _strategy.MinOptionOpenInterest,
                maxBidAskSpreadPct = _strategy.MaxBidAskSpreadPct
            },
            integrations = new
            {
                dhan = new
                {
                    clientId = _dhan.ClientId,
                    hasAccessToken = !string.IsNullOrWhiteSpace(_dhan.AccessToken),
                    accessTokenMasked = MaskSecret(_dhan.AccessToken),
                    hasCredentials = !string.IsNullOrWhiteSpace(_dhan.ClientId) && !string.IsNullOrWhiteSpace(_dhan.AccessToken),
                    restBaseUrl = _dhan.RestBaseUrl,
                    marketFeedWsUrl = _dhan.MarketFeedWsUrl,
                    orderUpdateWsUrl = _dhan.OrderUpdateWsUrl,
                    scripMasterCsvUrl = _dhan.ScripMasterCsvUrl,
                    orderRateLimitPerSecond = _dhan.OrderRateLimitPerSecond,
                    dataRateLimitPerSecond = _dhan.DataRateLimitPerSecond,
                    optionChainMinIntervalMs = _dhan.OptionChainMinIntervalMs,
                    wsHeartbeatWatchdogSeconds = _dhan.WsHeartbeatWatchdogSeconds,
                    httpTimeoutSeconds = _dhan.HttpTimeoutSeconds,
                    useStopLossLimitOnOptions = _dhan.UseStopLossLimitOnOptions,
                    stopLossLimitBufferPct = _dhan.StopLossLimitBufferPct
                },
                telegram = new
                {
                    hasBotToken = !string.IsNullOrWhiteSpace(_telegram.BotToken),
                    botTokenMasked = MaskSecret(_telegram.BotToken),
                    hasSecretToken = !string.IsNullOrWhiteSpace(_telegram.SecretToken),
                    secretTokenMasked = MaskSecret(_telegram.SecretToken),
                    ownerChatId = _telegram.OwnerChatId,
                    configured = !string.IsNullOrWhiteSpace(_telegram.BotToken) && _telegram.OwnerChatId != 0,
                    pollingMode = _telegram.PollingMode,
                    webhookPath = _telegram.WebhookPath
                },
                ai = new
                {
                    enabled = _ai.Enabled,
                    provider = _ai.Provider,
                    modelId = _ai.ModelId,
                    endpoint = _ai.Endpoint ?? string.Empty,
                    hasApiKey = !string.IsNullOrWhiteSpace(_ai.ApiKey),
                    apiKeyMasked = MaskSecret(_ai.ApiKey),
                    timeoutSeconds = _ai.TimeoutSeconds
                },
                nseMcp = new
                {
                    enabled = _nseMcp.Enabled,
                    bhavcopyEndpoint = _nseMcp.BhavcopyEndpoint,
                    marketLiveEndpoint = _nseMcp.MarketLiveEndpoint,
                    timeoutSeconds = _nseMcp.TimeoutSeconds,
                    minRequestIntervalMs = _nseMcp.MinRequestIntervalMs,
                    useAsFallbackForDhan = _nseMcp.UseAsFallbackForDhan,
                    bhavcopySyncTimeIst = _nseMcp.BhavcopySyncTimeIst.ToString("HH:mm"),
                    cacheTtlSeconds = _nseMcp.CacheTtlSeconds
                },
                universalEngine = new
                {
                    enableBackgroundSchedulers = _ume.EnableBackgroundSchedulers,
                    scannersRecommendationsOnly = _ume.ScannersRecommendationsOnly,
                    maxQuoteAgeSeconds = _ume.MaxQuoteAgeSeconds,
                    maxOptionChainAgeSeconds = _ume.MaxOptionChainAgeSeconds,
                    maxCandleDelaySeconds = _ume.MaxCandleDelaySeconds,
                    maxNewsAgeHours = _ume.MaxNewsAgeHours,
                    providerHealthIntervalSeconds = _ume.ProviderHealthIntervalSeconds,
                    liveScannerIntervalSeconds = _ume.LiveScannerIntervalSeconds,
                    newsPollIntervalSeconds = _ume.NewsPollIntervalSeconds,
                    macroPollIntervalSeconds = _ume.MacroPollIntervalSeconds,
                    defaultEquityUniverse = _ume.DefaultEquityUniverse,
                    rssFeeds = _ume.RssFeeds,
                    hasNewsApiKey = !string.IsNullOrWhiteSpace(_ume.NewsApiKey),
                    newsApiKeyMasked = MaskSecret(_ume.NewsApiKey),
                    newsApiBaseUrl = _ume.NewsApiBaseUrl,
                    hasAlphaVantageApiKey = !string.IsNullOrWhiteSpace(_ume.AlphaVantageApiKey),
                    alphaVantageApiKeyMasked = MaskSecret(_ume.AlphaVantageApiKey),
                    hasTwelveDataApiKey = !string.IsNullOrWhiteSpace(_ume.TwelveDataApiKey),
                    twelveDataApiKeyMasked = MaskSecret(_ume.TwelveDataApiKey),
                    hasFredApiKey = !string.IsNullOrWhiteSpace(_ume.FredApiKey),
                    fredApiKeyMasked = MaskSecret(_ume.FredApiKey),
                    enableEcbFxFeed = _ume.EnableEcbFxFeed,
                    notifyTelegramOnScannerSignals = _ume.NotifyTelegramOnScannerSignals,
                    scannerTelegramCooldownSeconds = _ume.ScannerTelegramCooldownSeconds
                },
                infrastructure = new
                {
                    postgresConfigured = !string.IsNullOrWhiteSpace(_infra.PostgresConnectionString),
                    postgresConnectionMasked = MaskConnectionString(_infra.PostgresConnectionString),
                    redisConfigured = !string.IsNullOrWhiteSpace(_infra.RedisConnectionString),
                    redisConnectionMasked = MaskConnectionString(_infra.RedisConnectionString),
                    autoMigrateDatabase = _infra.AutoMigrateDatabase,
                    proposalSweeperIntervalSeconds = _infra.ProposalSweeperIntervalSeconds
                },
                dashboard = new
                {
                    authEnabled = DashboardAuth.IsConfigured(_dashboard),
                    hasAuthToken = !string.IsNullOrWhiteSpace(_dashboard.AuthToken),
                    authTokenMasked = MaskSecret(_dashboard.AuthToken),
                    requireAuthForReads = _dashboard.RequireAuthForReads,
                    streamIntervalSeconds = _dashboard.StreamIntervalSeconds
                }
            },
            updatedAtUtc = LastUpdatedAtUtc,
            generatedAtUtc = _clock.UtcNow
        };
    }

    public async Task<(bool Succeeded, string? Error, IReadOnlyList<string> ChangedSections, bool DhanCredentialsChanged)> ApplyPatchAsync(
        RuntimeConfigPatch patch,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var changed = new List<string>();
            var dhanCredsChanged = false;

            // Validate safety gate for LIVE mode / LIVE auto-execution first.
            if (patch.Trading is { } tp)
            {
                ExecutionMode? parsedMode = null;
                if (!string.IsNullOrWhiteSpace(tp.ExecutionMode))
                {
                    if (!Enum.TryParse<ExecutionMode>(tp.ExecutionMode.Trim(), ignoreCase: true, out var m))
                        return (false, "Invalid Trading.ExecutionMode. Expected 'Paper' or 'Live'.", [], false);
                    parsedMode = m;
                }

                var turningOnLiveMode = parsedMode == ExecutionMode.Live && _execSettings.Current.ExecutionMode != ExecutionMode.Live;
                var turningOnLiveAuto = tp.AutoExecuteInLiveMode == true && !_execSettings.Current.AutoExecuteInLiveMode;
                if ((turningOnLiveMode || turningOnLiveAuto)
                    && !string.Equals(patch.ConfirmLivePhrase?.Trim(), "ENABLE LIVE", StringComparison.Ordinal))
                {
                    return (false, "Confirmation phrase 'ENABLE LIVE' is required to enable LIVE mode or live auto-execution.", [], false);
                }

                if (tp.DefaultNiftyLotSize is <= 0) return (false, "DefaultNiftyLotSize must be > 0.", [], false);
                if (tp.ProposalTtlSeconds is < 15 or > 3600) return (false, "ProposalTtlSeconds must be between 15 and 3600.", [], false);
                if (tp.OptionChainPollIntervalSeconds is < 15 or > 600) return (false, "OptionChainPollIntervalSeconds must be between 15 and 600.", [], false);

                if (tp.PrimaryUnderlying is not null) _trading.PrimaryUnderlying = tp.PrimaryUnderlying.Trim().ToUpperInvariant();
                if (tp.PrimarySpotSecurityId is not null) _trading.PrimarySpotSecurityId = tp.PrimarySpotSecurityId.Trim();
                if (tp.PrimarySpotSegment is not null) _trading.PrimarySpotSegment = tp.PrimarySpotSegment.Trim().ToUpperInvariant();
                if (tp.IndiaVixSecurityId is not null) _trading.IndiaVixSecurityId = tp.IndiaVixSecurityId.Trim();
                if (tp.BankNiftySecurityId is not null) _trading.BankNiftySecurityId = tp.BankNiftySecurityId.Trim();
                if (tp.DefaultNiftyLotSize.HasValue) _trading.DefaultNiftyLotSize = tp.DefaultNiftyLotSize.Value;
                if (tp.EnableStockBasket.HasValue) _trading.EnableStockBasket = tp.EnableStockBasket.Value;
                if (tp.StockBasketSymbols is not null) _trading.StockBasketSymbols = CleanList(tp.StockBasketSymbols, upper: true);
                if (tp.ProposalTtlSeconds.HasValue) _trading.ProposalTtlSeconds = tp.ProposalTtlSeconds.Value;
                if (tp.OptionChainPollIntervalSeconds.HasValue) _trading.OptionChainPollIntervalSeconds = tp.OptionChainPollIntervalSeconds.Value;
                if (TryParseTimeOnly(tp.ScripMasterSyncTimeIst, out var smt)) _trading.ScripMasterSyncTimeIst = smt;
                if (TryParseTimeOnly(tp.TokenHealthCheckTimeIst, out var tht)) _trading.TokenHealthCheckTimeIst = tht;
                if (TryParseTimeOnly(tp.HardSquareOffTimeIst, out var hst)) _trading.HardSquareOffTimeIst = hst;

                if (parsedMode.HasValue || tp.AutoExecuteInPaperMode.HasValue || tp.AutoExecuteInLiveMode.HasValue
                    || tp.AutoExecuteScannerSignals.HasValue || tp.NotifyTelegramOnAllSignals.HasValue)
                {
                    await _execSettings.UpdateAsync(
                        parsedMode,
                        tp.AutoExecuteInPaperMode,
                        tp.AutoExecuteInLiveMode,
                        tp.AutoExecuteScannerSignals,
                        tp.NotifyTelegramOnAllSignals,
                        ct);
                }
                changed.Add("trading");
            }

            if (patch.Risk is { } rp)
            {
                if (rp.CapitalInr is <= 0) return (false, "Risk.CapitalInr must be > 0.", [], false);
                if (rp.MaxRiskPerTradePct is <= 0 or > 0.25m) return (false, "Risk.MaxRiskPerTradePct must be between 0 and 0.25 (25%).", [], false);
                if (rp.PerTradeCapitalPct is <= 0 or > 0.25m) return (false, "Risk.PerTradeCapitalPct must be between 0 and 0.25 (25%).", [], false);
                if (rp.MaxDailyDrawdownPct is <= 0 or > 0.50m) return (false, "Risk.MaxDailyDrawdownPct must be between 0 and 0.50 (50%).", [], false);
                if (rp.MaxSlippagePct is < 0 or > 0.25m) return (false, "Risk.MaxSlippagePct must be between 0 and 0.25.", [], false);
                if (rp.MaxConsecutiveLosses is < 1 or > 20) return (false, "Risk.MaxConsecutiveLosses must be between 1 and 20.", [], false);
                if (rp.MaxOpenPositions is < 1 or > 50) return (false, "Risk.MaxOpenPositions must be between 1 and 50.", [], false);
                if (rp.SymbolCooldownMinutes is < 0 or > 1440) return (false, "Risk.SymbolCooldownMinutes must be between 0 and 1440.", [], false);
                if (rp.BacktestCostPerLotRoundTripInr is < 0) return (false, "Risk.BacktestCostPerLotRoundTripInr cannot be negative.", [], false);
                if (rp.MaximumTotalLossPerTradeInr is < 0) return (false, "Risk.MaximumTotalLossPerTradeInr cannot be negative.", [], false);
                if (rp.AiApprovalMode is not null && !Enum.TryParse<AiApprovalMode>(rp.AiApprovalMode, true, out _)) return (false, "Risk.AiApprovalMode is invalid.", [], false);
                if (rp.MinimumAiConfidenceScore is < 1 or > 10) return (false, "Risk.MinimumAiConfidenceScore must be between 1 and 10.", [], false);
                if (rp.AiHistoricalFeedbackMinimumSamples is < 1 or > 10000) return (false, "Risk.AiHistoricalFeedbackMinimumSamples must be between 1 and 10000.", [], false);
                if (rp.AiHistoricalFeedbackLookbackTrades is < 1 or > 10000) return (false, "Risk.AiHistoricalFeedbackLookbackTrades must be between 1 and 10000.", [], false);

                if (rp.CapitalInr.HasValue) _risk.CapitalInr = rp.CapitalInr.Value;
                if (rp.MaxRiskPerTradePct.HasValue) _risk.MaxRiskPerTradePct = rp.MaxRiskPerTradePct.Value;
                if (rp.PerTradeCapitalPct.HasValue) _risk.PerTradeCapitalPct = rp.PerTradeCapitalPct.Value;
                if (rp.MaxDailyDrawdownPct.HasValue) _risk.MaxDailyDrawdownPct = rp.MaxDailyDrawdownPct.Value;
                if (rp.MaxSlippagePct.HasValue) _risk.MaxSlippagePct = rp.MaxSlippagePct.Value;
                if (rp.MaxConsecutiveLosses.HasValue) _risk.MaxConsecutiveLosses = rp.MaxConsecutiveLosses.Value;
                if (rp.MaxOpenPositions.HasValue) _risk.MaxOpenPositions = rp.MaxOpenPositions.Value;
                if (rp.SymbolCooldownMinutes.HasValue) _risk.SymbolCooldownMinutes = rp.SymbolCooldownMinutes.Value;
                if (rp.AllowOneLotFloorOverride.HasValue) _risk.AllowOneLotFloorOverride = rp.AllowOneLotFloorOverride.Value;
                if (rp.BacktestCostPerLotRoundTripInr.HasValue) _risk.BacktestCostPerLotRoundTripInr = rp.BacktestCostPerLotRoundTripInr.Value;
                if (rp.MaximumTotalLossPerTradeInr.HasValue) _risk.MaximumTotalLossPerTradeInr = rp.MaximumTotalLossPerTradeInr.Value;
                if (rp.PreferredOptionStopPoints.HasValue) _risk.PreferredOptionStopPoints = rp.PreferredOptionStopPoints.Value;
                if (rp.MinimumRewardRisk.HasValue) _risk.MinimumRewardRisk = rp.MinimumRewardRisk.Value;
                if (rp.IncludeChargesInRisk.HasValue) _risk.IncludeChargesInRisk = rp.IncludeChargesInRisk.Value;
                if (rp.IncludeSlippageInRisk.HasValue) _risk.IncludeSlippageInRisk = rp.IncludeSlippageInRisk.Value;
                if (rp.AiApprovalMode is not null && Enum.TryParse<AiApprovalMode>(rp.AiApprovalMode, true, out var aiMode)) _risk.AiApprovalMode = aiMode;
                if (rp.EnableAiDisagreementGate.HasValue) _risk.EnableAiDisagreementGate = rp.EnableAiDisagreementGate.Value;
                if (rp.MinimumAiConfidenceScore.HasValue) _risk.MinimumAiConfidenceScore = rp.MinimumAiConfidenceScore.Value;
                if (rp.BlockOnAiFallback.HasValue) _risk.BlockOnAiFallback = rp.BlockOnAiFallback.Value;
                if (rp.AiHistoricalFeedbackEnabled.HasValue) _risk.AiHistoricalFeedbackEnabled = rp.AiHistoricalFeedbackEnabled.Value;
                if (rp.AiHistoricalFeedbackMinimumSamples.HasValue) _risk.AiHistoricalFeedbackMinimumSamples = rp.AiHistoricalFeedbackMinimumSamples.Value;
                if (rp.AiHistoricalFeedbackLookbackTrades.HasValue) _risk.AiHistoricalFeedbackLookbackTrades = rp.AiHistoricalFeedbackLookbackTrades.Value;
                changed.Add("risk");
            }

            if (patch.Strategy is { } sp)
            {
                if (sp.BollingerPeriod is < 2 or > 200) return (false, "Strategy.BollingerPeriod must be between 2 and 200.", [], false);
                if (sp.KeltnerPeriod is < 2 or > 200) return (false, "Strategy.KeltnerPeriod must be between 2 and 200.", [], false);
                if (sp.MinConsecutiveSqueezeBars is < 1 or > 50) return (false, "Strategy.MinConsecutiveSqueezeBars must be between 1 and 50.", [], false);
                if (sp.MinRvol is < 0 or > 20) return (false, "Strategy.MinRvol must be between 0 and 20.", [], false);
                if (sp.MinOptionOpenInterest is < 0) return (false, "Strategy.MinOptionOpenInterest cannot be negative.", [], false);
                if (sp.MaxBidAskSpreadPct is < 0 or > 0.50m) return (false, "Strategy.MaxBidAskSpreadPct must be between 0 and 0.50.", [], false);

                if (sp.Name is not null) _strategy.Name = sp.Name.Trim();
                if (TryParseTimeOnly(sp.MorningWindowStartIst, out var mws)) _strategy.MorningWindowStartIst = mws;
                if (TryParseTimeOnly(sp.MorningWindowEndIst, out var mwe)) _strategy.MorningWindowEndIst = mwe;
                if (TryParseTimeOnly(sp.AfternoonWindowStartIst, out var aws)) _strategy.AfternoonWindowStartIst = aws;
                if (TryParseTimeOnly(sp.AfternoonWindowEndIst, out var awe)) _strategy.AfternoonWindowEndIst = awe;
                if (sp.BollingerPeriod.HasValue) _strategy.BollingerPeriod = sp.BollingerPeriod.Value;
                if (sp.BollingerStdDev.HasValue) _strategy.BollingerStdDev = sp.BollingerStdDev.Value;
                if (sp.KeltnerPeriod.HasValue) _strategy.KeltnerPeriod = sp.KeltnerPeriod.Value;
                if (sp.KeltnerAtrMultiplier.HasValue) _strategy.KeltnerAtrMultiplier = sp.KeltnerAtrMultiplier.Value;
                if (sp.EmaTrendPeriod.HasValue) _strategy.EmaTrendPeriod = sp.EmaTrendPeriod.Value;
                if (sp.EmaRunnerPeriod.HasValue) _strategy.EmaRunnerPeriod = sp.EmaRunnerPeriod.Value;
                if (sp.VolumeSmaPeriod.HasValue) _strategy.VolumeSmaPeriod = sp.VolumeSmaPeriod.Value;
                if (sp.AtrPeriod.HasValue) _strategy.AtrPeriod = sp.AtrPeriod.Value;
                if (sp.MinConsecutiveSqueezeBars.HasValue) _strategy.MinConsecutiveSqueezeBars = sp.MinConsecutiveSqueezeBars.Value;
                if (sp.SqueezeLookbackBars.HasValue) _strategy.SqueezeLookbackBars = sp.SqueezeLookbackBars.Value;
                if (sp.LongCandleCloseMinRatio.HasValue) _strategy.LongCandleCloseMinRatio = sp.LongCandleCloseMinRatio.Value;
                if (sp.ShortCandleCloseMaxRatio.HasValue) _strategy.ShortCandleCloseMaxRatio = sp.ShortCandleCloseMaxRatio.Value;
                if (sp.MinRvol.HasValue) _strategy.MinRvol = sp.MinRvol.Value;
                if (sp.ExplosiveRvol.HasValue) _strategy.ExplosiveRvol = sp.ExplosiveRvol.Value;
                if (sp.OiAdditionDominanceRatio.HasValue) _strategy.OiAdditionDominanceRatio = sp.OiAdditionDominanceRatio.Value;
                if (sp.OiLookbackMinutes.HasValue) _strategy.OiLookbackMinutes = sp.OiLookbackMinutes.Value;
                if (sp.LowVixThreshold.HasValue) _strategy.LowVixThreshold = sp.LowVixThreshold.Value;
                if (sp.BlockTradesBelowLowVix.HasValue) _strategy.BlockTradesBelowLowVix = sp.BlockTradesBelowLowVix.Value;
                if (sp.HighVixThreshold.HasValue) _strategy.HighVixThreshold = sp.HighVixThreshold.Value;
                if (sp.HighVixStopWidenFactor.HasValue) _strategy.HighVixStopWidenFactor = sp.HighVixStopWidenFactor.Value;
                if (sp.MinOptionOpenInterest.HasValue) _strategy.MinOptionOpenInterest = sp.MinOptionOpenInterest.Value;
                if (sp.MaxBidAskSpreadPct.HasValue) _strategy.MaxBidAskSpreadPct = sp.MaxBidAskSpreadPct.Value;
                changed.Add("strategy");
            }

            if (patch.Dhan is { } dp)
            {
                if (dp.ClientId is not null)
                {
                    if (!string.Equals(_dhan.ClientId, dp.ClientId.Trim(), StringComparison.Ordinal)) dhanCredsChanged = true;
                    _dhan.ClientId = dp.ClientId.Trim();
                }
                if (ApplySecret(dp.AccessToken, dp.ClearAccessToken == true, v => _dhan.AccessToken = v))
                {
                    dhanCredsChanged = true;
                }
                if (!string.IsNullOrWhiteSpace(dp.RestBaseUrl)) _dhan.RestBaseUrl = dp.RestBaseUrl.Trim();
                if (!string.IsNullOrWhiteSpace(dp.MarketFeedWsUrl)) _dhan.MarketFeedWsUrl = dp.MarketFeedWsUrl.Trim();
                if (!string.IsNullOrWhiteSpace(dp.OrderUpdateWsUrl)) _dhan.OrderUpdateWsUrl = dp.OrderUpdateWsUrl.Trim();
                if (!string.IsNullOrWhiteSpace(dp.ScripMasterCsvUrl)) _dhan.ScripMasterCsvUrl = dp.ScripMasterCsvUrl.Trim();
                if (dp.OrderRateLimitPerSecond is >= 1 and <= 100) _dhan.OrderRateLimitPerSecond = dp.OrderRateLimitPerSecond.Value;
                if (dp.DataRateLimitPerSecond is >= 1 and <= 50) _dhan.DataRateLimitPerSecond = dp.DataRateLimitPerSecond.Value;
                if (dp.OptionChainMinIntervalMs is >= 1000 and <= 60000) _dhan.OptionChainMinIntervalMs = dp.OptionChainMinIntervalMs.Value;
                if (dp.WsHeartbeatWatchdogSeconds is >= 5 and <= 300) _dhan.WsHeartbeatWatchdogSeconds = dp.WsHeartbeatWatchdogSeconds.Value;
                if (dp.HttpTimeoutSeconds is >= 3 and <= 120) _dhan.HttpTimeoutSeconds = dp.HttpTimeoutSeconds.Value;
                if (dp.UseStopLossLimitOnOptions.HasValue) _dhan.UseStopLossLimitOnOptions = dp.UseStopLossLimitOnOptions.Value;
                if (dp.StopLossLimitBufferPct is >= 0 and <= 0.20m) _dhan.StopLossLimitBufferPct = dp.StopLossLimitBufferPct.Value;
                changed.Add("dhan");
            }

            if (patch.Telegram is { } tgp)
            {
                ApplySecret(tgp.BotToken, tgp.ClearBotToken == true, v => _telegram.BotToken = v);
                ApplySecret(tgp.SecretToken, tgp.ClearSecretToken == true, v => _telegram.SecretToken = v);
                if (tgp.OwnerChatId.HasValue) _telegram.OwnerChatId = tgp.OwnerChatId.Value;
                if (!string.IsNullOrWhiteSpace(tgp.PollingMode)) _telegram.PollingMode = tgp.PollingMode.Trim();
                if (!string.IsNullOrWhiteSpace(tgp.WebhookPath)) _telegram.WebhookPath = tgp.WebhookPath.Trim();
                changed.Add("telegram");
            }

            if (patch.Ai is { } ap)
            {
                if (ap.Enabled.HasValue) _ai.Enabled = ap.Enabled.Value;
                if (!string.IsNullOrWhiteSpace(ap.Provider)) _ai.Provider = ap.Provider.Trim();
                if (!string.IsNullOrWhiteSpace(ap.ModelId)) _ai.ModelId = ap.ModelId.Trim();
                if (ap.Endpoint is not null) _ai.Endpoint = string.IsNullOrWhiteSpace(ap.Endpoint) ? null : ap.Endpoint.Trim();
                if (ap.TimeoutSeconds is >= 1 and <= 120) _ai.TimeoutSeconds = ap.TimeoutSeconds.Value;
                ApplySecret(ap.ApiKey, ap.ClearApiKey == true, v => _ai.ApiKey = v);
                changed.Add("ai");
            }

            if (patch.Dashboard is { } dbp)
            {
                ApplySecret(dbp.AuthToken, dbp.ClearAuthToken == true, v => _dashboard.AuthToken = v);
                if (dbp.RequireAuthForReads.HasValue) _dashboard.RequireAuthForReads = dbp.RequireAuthForReads.Value;
                if (dbp.StreamIntervalSeconds is >= 1 and <= 30) _dashboard.StreamIntervalSeconds = dbp.StreamIntervalSeconds.Value;
                changed.Add("dashboard");
            }

            if (patch.NseMcp is { } mcp)
            {
                if (mcp.Enabled.HasValue) _nseMcp.Enabled = mcp.Enabled.Value;
                if (!string.IsNullOrWhiteSpace(mcp.BhavcopyEndpoint)) _nseMcp.BhavcopyEndpoint = mcp.BhavcopyEndpoint.Trim();
                if (!string.IsNullOrWhiteSpace(mcp.MarketLiveEndpoint)) _nseMcp.MarketLiveEndpoint = mcp.MarketLiveEndpoint.Trim();
                if (mcp.TimeoutSeconds is >= 3 and <= 60) _nseMcp.TimeoutSeconds = mcp.TimeoutSeconds.Value;
                if (mcp.MinRequestIntervalMs is >= 0 and <= 10000) _nseMcp.MinRequestIntervalMs = mcp.MinRequestIntervalMs.Value;
                if (mcp.UseAsFallbackForDhan.HasValue) _nseMcp.UseAsFallbackForDhan = mcp.UseAsFallbackForDhan.Value;
                if (TryParseTimeOnly(mcp.BhavcopySyncTimeIst, out var bst)) _nseMcp.BhavcopySyncTimeIst = bst;
                if (mcp.CacheTtlSeconds is >= 0 and <= 3600) _nseMcp.CacheTtlSeconds = mcp.CacheTtlSeconds.Value;
                changed.Add("nseMcp");
            }

            if (patch.UniversalEngine is { } uep)
            {
                if (uep.EnableBackgroundSchedulers.HasValue) _ume.EnableBackgroundSchedulers = uep.EnableBackgroundSchedulers.Value;
                if (uep.ScannersRecommendationsOnly.HasValue) _ume.ScannersRecommendationsOnly = uep.ScannersRecommendationsOnly.Value;
                if (uep.MaxQuoteAgeSeconds is >= 5 and <= 3600) _ume.MaxQuoteAgeSeconds = uep.MaxQuoteAgeSeconds.Value;
                if (uep.MaxOptionChainAgeSeconds is >= 15 and <= 3600) _ume.MaxOptionChainAgeSeconds = uep.MaxOptionChainAgeSeconds.Value;
                if (uep.MaxCandleDelaySeconds is >= 10 and <= 3600) _ume.MaxCandleDelaySeconds = uep.MaxCandleDelaySeconds.Value;
                if (uep.MaxNewsAgeHours is >= 1 and <= 720) _ume.MaxNewsAgeHours = uep.MaxNewsAgeHours.Value;
                if (uep.ProviderHealthIntervalSeconds is >= 15 and <= 3600) _ume.ProviderHealthIntervalSeconds = uep.ProviderHealthIntervalSeconds.Value;
                if (uep.LiveScannerIntervalSeconds is >= 30 and <= 3600) _ume.LiveScannerIntervalSeconds = uep.LiveScannerIntervalSeconds.Value;
                if (uep.NewsPollIntervalSeconds is >= 60 and <= 7200) _ume.NewsPollIntervalSeconds = uep.NewsPollIntervalSeconds.Value;
                if (uep.MacroPollIntervalSeconds is >= 60 and <= 7200) _ume.MacroPollIntervalSeconds = uep.MacroPollIntervalSeconds.Value;
                if (uep.DefaultEquityUniverse is not null) _ume.DefaultEquityUniverse = CleanList(uep.DefaultEquityUniverse, upper: true);
                if (uep.RssFeeds is not null) _ume.RssFeeds = CleanList(uep.RssFeeds, upper: false);
                ApplySecret(uep.NewsApiKey, uep.ClearNewsApiKey == true, v => _ume.NewsApiKey = v);
                if (!string.IsNullOrWhiteSpace(uep.NewsApiBaseUrl)) _ume.NewsApiBaseUrl = uep.NewsApiBaseUrl.Trim();
                ApplySecret(uep.AlphaVantageApiKey, uep.ClearAlphaVantageApiKey == true, v => _ume.AlphaVantageApiKey = v);
                ApplySecret(uep.TwelveDataApiKey, uep.ClearTwelveDataApiKey == true, v => _ume.TwelveDataApiKey = v);
                ApplySecret(uep.FredApiKey, uep.ClearFredApiKey == true, v => _ume.FredApiKey = v);
                if (uep.EnableEcbFxFeed.HasValue) _ume.EnableEcbFxFeed = uep.EnableEcbFxFeed.Value;
                if (uep.NotifyTelegramOnScannerSignals.HasValue) _ume.NotifyTelegramOnScannerSignals = uep.NotifyTelegramOnScannerSignals.Value;
                if (uep.ScannerTelegramCooldownSeconds is >= 10 and <= 3600) _ume.ScannerTelegramCooldownSeconds = uep.ScannerTelegramCooldownSeconds.Value;
                changed.Add("universalEngine");
            }

            if (patch.Infrastructure is { } ip)
            {
                if (ip.AutoMigrateDatabase.HasValue) _infra.AutoMigrateDatabase = ip.AutoMigrateDatabase.Value;
                if (ip.ProposalSweeperIntervalSeconds is >= 5 and <= 600) _infra.ProposalSweeperIntervalSeconds = ip.ProposalSweeperIntervalSeconds.Value;
                changed.Add("infrastructure");
            }

            LastUpdatedAtUtc = _clock.UtcNow;

            if (_saveJsonAsync is not null)
            {
                var envelope = new PersistedConfigEnvelope
                {
                    UpdatedAtUtc = LastUpdatedAtUtc.Value,
                    Trading = _trading,
                    Risk = _risk,
                    Strategy = _strategy,
                    Dhan = _dhan,
                    Telegram = _telegram,
                    Ai = _ai,
                    Dashboard = _dashboard,
                    NseMcp = _nseMcp,
                    UniversalEngine = _ume,
                    Infrastructure = new InfrastructureOptions
                    {
                        AutoMigrateDatabase = _infra.AutoMigrateDatabase,
                        ProposalSweeperIntervalSeconds = _infra.ProposalSweeperIntervalSeconds
                    }
                };
                try
                {
                    await _saveJsonAsync(JsonSerializer.Serialize(envelope, JsonOpts), ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed persisting runtime config to Redis (in-memory updates still active)");
                }
            }

            _logger.LogWarning("Runtime config updated from UI: sections=[{Sections}], MaxOpenPositions={MaxOpen}, Mode={Mode}",
                string.Join(",", changed), _risk.MaxOpenPositions, _execSettings.Current.ExecutionMode);

            return (true, null, changed, dhanCredsChanged);
        }
        finally
        {
            _lock.Release();
        }
    }

    public static string? MaskSecret(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var trimmed = raw.Trim();
        return trimmed.Length <= 4 ? "••••" : $"••••{trimmed[^4..]}";
    }

    public static string MaskConnectionString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return ConnSecretRegex.Replace(raw, "$1=••••");
    }

    private static bool ApplySecret(string? incoming, bool clear, Action<string> setter)
    {
        if (clear)
        {
            setter(string.Empty);
            return true;
        }
        if (string.IsNullOrWhiteSpace(incoming)) return false;
        var trimmed = incoming.Trim();
        if (trimmed.StartsWith("••", StringComparison.Ordinal)) return false;
        setter(trimmed);
        return true;
    }

    private static bool TryParseTimeOnly(string? raw, out TimeOnly time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        return TimeOnly.TryParse(raw.Trim(), out time);
    }

    private static string[] CleanList(string[] values, bool upper) =>
        values.Select(v => v?.Trim() ?? string.Empty)
              .Where(v => v.Length > 0)
              .Select(v => upper ? v.ToUpperInvariant() : v)
              .Distinct(StringComparer.OrdinalIgnoreCase)
              .ToArray();

    private static void CopyTrading(TradingOptions src, TradingOptions dst)
    {
        dst.ExecutionMode = src.ExecutionMode;
        dst.PrimaryUnderlying = src.PrimaryUnderlying;
        dst.PrimarySpotSecurityId = src.PrimarySpotSecurityId;
        dst.PrimarySpotSegment = src.PrimarySpotSegment;
        dst.IndiaVixSecurityId = src.IndiaVixSecurityId;
        dst.BankNiftySecurityId = src.BankNiftySecurityId;
        dst.DefaultNiftyLotSize = src.DefaultNiftyLotSize;
        dst.EnableStockBasket = src.EnableStockBasket;
        dst.StockBasketSymbols = src.StockBasketSymbols;
        dst.ProposalTtlSeconds = src.ProposalTtlSeconds;
        dst.OptionChainPollIntervalSeconds = src.OptionChainPollIntervalSeconds;
        dst.ScripMasterSyncTimeIst = src.ScripMasterSyncTimeIst;
        dst.TokenHealthCheckTimeIst = src.TokenHealthCheckTimeIst;
        dst.HardSquareOffTimeIst = src.HardSquareOffTimeIst;
        dst.AutoExecuteInPaperMode = src.AutoExecuteInPaperMode;
        dst.AutoExecuteInLiveMode = src.AutoExecuteInLiveMode;
        dst.AutoExecuteScannerSignals = src.AutoExecuteScannerSignals;
        dst.NotifyTelegramOnAllSignals = src.NotifyTelegramOnAllSignals;
    }

    private static void CopyRisk(RiskOptions src, RiskOptions dst)
    {
        dst.CapitalInr = src.CapitalInr;
        dst.MaxRiskPerTradePct = src.MaxRiskPerTradePct;
        dst.PerTradeCapitalPct = src.PerTradeCapitalPct;
        dst.MaxDailyDrawdownPct = src.MaxDailyDrawdownPct;
        dst.MaxSlippagePct = src.MaxSlippagePct;
        dst.MaxConsecutiveLosses = src.MaxConsecutiveLosses;
        dst.MaxOpenPositions = src.MaxOpenPositions;
        dst.SymbolCooldownMinutes = src.SymbolCooldownMinutes;
        dst.AllowOneLotFloorOverride = src.AllowOneLotFloorOverride;
        dst.BacktestCostPerLotRoundTripInr = src.BacktestCostPerLotRoundTripInr;
        dst.MaximumTotalLossPerTradeInr = src.MaximumTotalLossPerTradeInr;
        dst.PreferredOptionStopPoints = src.PreferredOptionStopPoints;
        dst.MinimumRewardRisk = src.MinimumRewardRisk;
        dst.IncludeChargesInRisk = src.IncludeChargesInRisk;
        dst.IncludeSlippageInRisk = src.IncludeSlippageInRisk;
        dst.AiApprovalMode = src.AiApprovalMode;
        dst.EnableAiDisagreementGate = src.EnableAiDisagreementGate;
        dst.MinimumAiConfidenceScore = src.MinimumAiConfidenceScore;
        dst.BlockOnAiFallback = src.BlockOnAiFallback;
        dst.AiHistoricalFeedbackEnabled = src.AiHistoricalFeedbackEnabled;
        dst.AiHistoricalFeedbackMinimumSamples = src.AiHistoricalFeedbackMinimumSamples;
        dst.AiHistoricalFeedbackLookbackTrades = src.AiHistoricalFeedbackLookbackTrades;
    }

    private static void CopyStrategy(StrategyOptions src, StrategyOptions dst)
    {
        dst.Name = src.Name;
        dst.MorningWindowStartIst = src.MorningWindowStartIst;
        dst.MorningWindowEndIst = src.MorningWindowEndIst;
        dst.AfternoonWindowStartIst = src.AfternoonWindowStartIst;
        dst.AfternoonWindowEndIst = src.AfternoonWindowEndIst;
        dst.BollingerPeriod = src.BollingerPeriod;
        dst.BollingerStdDev = src.BollingerStdDev;
        dst.KeltnerPeriod = src.KeltnerPeriod;
        dst.KeltnerAtrMultiplier = src.KeltnerAtrMultiplier;
        dst.EmaTrendPeriod = src.EmaTrendPeriod;
        dst.EmaRunnerPeriod = src.EmaRunnerPeriod;
        dst.VolumeSmaPeriod = src.VolumeSmaPeriod;
        dst.AtrPeriod = src.AtrPeriod;
        dst.MinConsecutiveSqueezeBars = src.MinConsecutiveSqueezeBars;
        dst.SqueezeLookbackBars = src.SqueezeLookbackBars;
        dst.LongCandleCloseMinRatio = src.LongCandleCloseMinRatio;
        dst.ShortCandleCloseMaxRatio = src.ShortCandleCloseMaxRatio;
        dst.MinRvol = src.MinRvol;
        dst.ExplosiveRvol = src.ExplosiveRvol;
        dst.OiAdditionDominanceRatio = src.OiAdditionDominanceRatio;
        dst.OiLookbackMinutes = src.OiLookbackMinutes;
        dst.LowVixThreshold = src.LowVixThreshold;
        dst.BlockTradesBelowLowVix = src.BlockTradesBelowLowVix;
        dst.HighVixThreshold = src.HighVixThreshold;
        dst.HighVixStopWidenFactor = src.HighVixStopWidenFactor;
        dst.MinOptionOpenInterest = src.MinOptionOpenInterest;
        dst.MaxBidAskSpreadPct = src.MaxBidAskSpreadPct;
    }

    private static void CopyDhan(DhanOptions src, DhanOptions dst)
    {
        dst.ClientId = src.ClientId;
        dst.AccessToken = src.AccessToken;
        dst.RestBaseUrl = src.RestBaseUrl;
        dst.MarketFeedWsUrl = src.MarketFeedWsUrl;
        dst.OrderUpdateWsUrl = src.OrderUpdateWsUrl;
        dst.ScripMasterCsvUrl = src.ScripMasterCsvUrl;
        dst.OrderRateLimitPerSecond = src.OrderRateLimitPerSecond;
        dst.DataRateLimitPerSecond = src.DataRateLimitPerSecond;
        dst.OptionChainMinIntervalMs = src.OptionChainMinIntervalMs;
        dst.WsHeartbeatWatchdogSeconds = src.WsHeartbeatWatchdogSeconds;
        dst.HttpTimeoutSeconds = src.HttpTimeoutSeconds;
        dst.UseStopLossLimitOnOptions = src.UseStopLossLimitOnOptions;
        dst.StopLossLimitBufferPct = src.StopLossLimitBufferPct;
    }

    private static void CopyTelegram(TelegramOptions src, TelegramOptions dst)
    {
        dst.BotToken = src.BotToken;
        dst.SecretToken = src.SecretToken;
        dst.OwnerChatId = src.OwnerChatId;
        dst.PollingMode = src.PollingMode;
        dst.WebhookPath = src.WebhookPath;
    }

    private static void CopyAi(AiOptions src, AiOptions dst)
    {
        dst.Enabled = src.Enabled;
        dst.Provider = src.Provider;
        dst.ModelId = src.ModelId;
        dst.ApiKey = src.ApiKey;
        dst.Endpoint = src.Endpoint;
        dst.TimeoutSeconds = src.TimeoutSeconds;
    }

    private static void CopyDashboard(DashboardOptions src, DashboardOptions dst)
    {
        dst.AuthToken = src.AuthToken;
        dst.RequireAuthForReads = src.RequireAuthForReads;
        dst.StreamIntervalSeconds = src.StreamIntervalSeconds;
    }

    private static void CopyNseMcp(NseMcpOptions src, NseMcpOptions dst)
    {
        dst.Enabled = src.Enabled;
        dst.BhavcopyEndpoint = src.BhavcopyEndpoint;
        dst.MarketLiveEndpoint = src.MarketLiveEndpoint;
        dst.TimeoutSeconds = src.TimeoutSeconds;
        dst.MinRequestIntervalMs = src.MinRequestIntervalMs;
        dst.UseAsFallbackForDhan = src.UseAsFallbackForDhan;
        dst.BhavcopySyncTimeIst = src.BhavcopySyncTimeIst;
        dst.CacheTtlSeconds = src.CacheTtlSeconds;
    }

    private static void CopyUme(UniversalEngineOptions src, UniversalEngineOptions dst)
    {
        dst.EnableBackgroundSchedulers = src.EnableBackgroundSchedulers;
        dst.ScannersRecommendationsOnly = src.ScannersRecommendationsOnly;
        dst.MaxQuoteAgeSeconds = src.MaxQuoteAgeSeconds;
        dst.MaxOptionChainAgeSeconds = src.MaxOptionChainAgeSeconds;
        dst.MaxCandleDelaySeconds = src.MaxCandleDelaySeconds;
        dst.MaxNewsAgeHours = src.MaxNewsAgeHours;
        dst.ProviderHealthIntervalSeconds = src.ProviderHealthIntervalSeconds;
        dst.LiveScannerIntervalSeconds = src.LiveScannerIntervalSeconds;
        dst.NewsPollIntervalSeconds = src.NewsPollIntervalSeconds;
        dst.MacroPollIntervalSeconds = src.MacroPollIntervalSeconds;
        dst.DefaultEquityUniverse = src.DefaultEquityUniverse;
        dst.RssFeeds = src.RssFeeds;
        dst.NewsApiKey = src.NewsApiKey;
        dst.NewsApiBaseUrl = src.NewsApiBaseUrl;
        dst.AlphaVantageApiKey = src.AlphaVantageApiKey;
        dst.TwelveDataApiKey = src.TwelveDataApiKey;
        dst.FredApiKey = src.FredApiKey;
        dst.EnableEcbFxFeed = src.EnableEcbFxFeed;
        dst.NotifyTelegramOnScannerSignals = src.NotifyTelegramOnScannerSignals;
        dst.ScannerTelegramCooldownSeconds = src.ScannerTelegramCooldownSeconds;
    }
}
