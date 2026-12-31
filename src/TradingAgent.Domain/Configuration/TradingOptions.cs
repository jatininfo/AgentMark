using TradingAgent.Domain.Enums;

namespace TradingAgent.Domain.Configuration;

public sealed class TradingOptions
{
    public const string SectionName = "Trading";

    /// <summary>Default MUST always be Paper for safety.</summary>
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.Paper;
    public string PrimaryUnderlying { get; set; } = "NIFTY";
    public string PrimarySpotSecurityId { get; set; } = "13";
    public string PrimarySpotSegment { get; set; } = "IDX_I";
    public string IndiaVixSecurityId { get; set; } = "21";
    public string BankNiftySecurityId { get; set; } = "25";
    public int DefaultNiftyLotSize { get; set; } = 65;
    public bool EnableStockBasket { get; set; } = false;
    public string[] StockBasketSymbols { get; set; } =
    [
        "RELIANCE", "HDFCBANK", "ICICIBANK", "SBIN", "INFY", "TCS", "TATAMOTORS"
    ];
    public int ProposalTtlSeconds { get; set; } = 180;
    public int OptionChainPollIntervalSeconds { get; set; } = 60;
    public TimeOnly ScripMasterSyncTimeIst { get; set; } = new(8, 30, 0);
    public TimeOnly TokenHealthCheckTimeIst { get; set; } = new(8, 40, 0);
    public TimeOnly HardSquareOffTimeIst { get; set; } = new(15, 15, 0);
    /// <summary>When true and ExecutionMode == Paper, automatically simulates entry & tracks P&L on triggered V-Squeeze signals. Strictly ignored in Live mode.</summary>
    public bool AutoExecuteInPaperMode { get; set; } = true;
    /// <summary>When true and ExecutionMode == Live, automatically submits live broker orders after PreTradeRiskGate passes. Default false for safety.</summary>
    public bool AutoExecuteInLiveMode { get; set; } = false;
    /// <summary>When true, automatically executes CONFIRMED_TRADE_CANDIDATE scanner signals (simulated in Paper mode with zero broker orders; live only for verified scrip master instruments when AutoExecuteInLiveMode is true).</summary>
    public bool AutoExecuteScannerSignals { get; set; } = false;
    /// <summary>Send concise Telegram notifications whenever a strategy signal triggers (including filtered signals).</summary>
    public bool NotifyTelegramOnAllSignals { get; set; } = true;
}

public sealed class DhanOptions
{
    public const string SectionName = "Dhan";

    public string ClientId { get; set; } = string.Empty;
    public string AccessToken { get; set; } = string.Empty;
    public string RestBaseUrl { get; set; } = "https://api.dhan.co/v2";
    public string MarketFeedWsUrl { get; set; } = "wss://api-feed.dhan.co";
    public string OrderUpdateWsUrl { get; set; } = "wss://api-order-update.dhan.co";
    public string ScripMasterCsvUrl { get; set; } = "https://images.dhan.co/api-data/api-scrip-master.csv";
    public int OrderRateLimitPerSecond { get; set; } = 10;
    public int DataRateLimitPerSecond { get; set; } = 5;
    public int OptionChainMinIntervalMs { get; set; } = 3100;
    public int WsHeartbeatWatchdogSeconds { get; set; } = 15;
    public int HttpTimeoutSeconds { get; set; } = 10;
    public bool UseStopLossLimitOnOptions { get; set; } = true;
    public decimal StopLossLimitBufferPct { get; set; } = 0.02m;
}

public sealed class RiskOptions
{
    public const string SectionName = "Risk";

    public decimal CapitalInr { get; set; } = 200_000m;
    public decimal MaxRiskPerTradePct { get; set; } = 0.015m;
    /// <summary>Maximum capital allocation per trade as a fraction of CapitalInr (default 0.25 = 25%, hard-capped at 0.25).</summary>
    public decimal PerTradeCapitalPct { get; set; } = 0.25m;
    public decimal MaxDailyDrawdownPct { get; set; } = 0.04m;
    public decimal MaxSlippagePct { get; set; } = 0.03m;
    public int MaxConsecutiveLosses { get; set; } = 2;
    public int MaxOpenPositions { get; set; } = 5;
    public int SymbolCooldownMinutes { get; set; } = 30;
    public bool AllowOneLotFloorOverride { get; set; } = true;
    public decimal BacktestCostPerLotRoundTripInr { get; set; } = 100m;

    // Unified Central Risk Engine properties shared by scanners and execution
    /// <summary>Optional hard cap in INR per trade (0 = derive from CapitalInr * MaxRiskPerTradePct).</summary>
    public decimal MaximumTotalLossPerTradeInr { get; set; } = 0m;
    public decimal PreferredOptionStopPoints { get; set; } = 20m;
    public decimal MinimumRewardRisk { get; set; } = 2.0m;
    public bool IncludeChargesInRisk { get; set; } = true;
    public bool IncludeSlippageInRisk { get; set; } = true;
    public AiApprovalMode AiApprovalMode { get; set; } = AiApprovalMode.BlockOnReject;
    public bool EnableAiDisagreementGate { get; set; } = true;
    public int MinimumAiConfidenceScore { get; set; } = 7;
    public bool BlockOnAiFallback { get; set; } = true;
    public bool AiHistoricalFeedbackEnabled { get; set; } = true;
    public int AiHistoricalFeedbackMinimumSamples { get; set; } = 20;
    public int AiHistoricalFeedbackLookbackTrades { get; set; } = 200;
    public decimal EffectivePerTradeCapitalPct => Math.Clamp(PerTradeCapitalPct <= 0m ? 0.25m : PerTradeCapitalPct, 0.01m, 0.25m);
    public decimal EffectiveMaxCapitalPerTradeInr => Math.Round(CapitalInr * EffectivePerTradeCapitalPct, 2);
    public decimal EffectiveMaxLossPerTradeInr =>
        MaximumTotalLossPerTradeInr > 0m
            ? MaximumTotalLossPerTradeInr
            : Math.Round(CapitalInr * MaxRiskPerTradePct, 2);
}

public sealed class StrategyOptions
{
    public const string SectionName = "Strategy";

    public string Name { get; set; } = "VSqueezeOptionStrategy";
    public TimeOnly MorningWindowStartIst { get; set; } = new(9, 30, 0);
    public TimeOnly MorningWindowEndIst { get; set; } = new(11, 15, 0);
    public TimeOnly AfternoonWindowStartIst { get; set; } = new(13, 30, 0);
    public TimeOnly AfternoonWindowEndIst { get; set; } = new(14, 45, 0);

    public int BollingerPeriod { get; set; } = 20;
    public double BollingerStdDev { get; set; } = 2.0;
    public int KeltnerPeriod { get; set; } = 20;
    public double KeltnerAtrMultiplier { get; set; } = 1.5;
    public int EmaTrendPeriod { get; set; } = 20;
    public int EmaRunnerPeriod { get; set; } = 9;
    public int VolumeSmaPeriod { get; set; } = 20;
    public int AtrPeriod { get; set; } = 5;

    public int MinConsecutiveSqueezeBars { get; set; } = 3;
    public int SqueezeLookbackBars { get; set; } = 6;
    public decimal LongCandleCloseMinRatio { get; set; } = 0.70m;
    public decimal ShortCandleCloseMaxRatio { get; set; } = 0.30m;
    public decimal MinRvol { get; set; } = 1.8m;
    public decimal ExplosiveRvol { get; set; } = 2.2m;
    public decimal OiAdditionDominanceRatio { get; set; } = 1.5m;
    public int OiLookbackMinutes { get; set; } = 15;

    public decimal LowVixThreshold { get; set; } = 11.0m;
    public bool BlockTradesBelowLowVix { get; set; } = false;
    public decimal HighVixThreshold { get; set; } = 24.0m;
    public decimal HighVixStopWidenFactor { get; set; } = 1.25m;

    public long MinOptionOpenInterest { get; set; } = 50_000;
    public decimal MaxBidAskSpreadPct { get; set; } = 0.005m;
}

public sealed class TelegramOptions
{
    public const string SectionName = "Telegram";

    public string BotToken { get; set; } = string.Empty;
    public string SecretToken { get; set; } = string.Empty;
    public long OwnerChatId { get; set; }
    public string WebhookPath { get; set; } = "/api/telegram/webhook";
    /// <summary>Auto (poll when no webhook is set), Always (clear webhook and poll), or Disabled (webhook only).</summary>
    public string PollingMode { get; set; } = "Auto";
}

public sealed class AiOptions
{
    public const string SectionName = "Ai";

    public bool Enabled { get; set; } = true;
    public string Provider { get; set; } = "OpenAI";
    public string ModelId { get; set; } = "gpt-4o-mini";
    public string ApiKey { get; set; } = string.Empty;
    public string? Endpoint { get; set; }
    public int TimeoutSeconds { get; set; } = 5;
}

public sealed class InfrastructureOptions
{
    public const string SectionName = "Infrastructure";

    public string PostgresConnectionString { get; set; } = string.Empty;
    public string RedisConnectionString { get; set; } = "localhost:6379";
    public bool AutoMigrateDatabase { get; set; } = true;
    public int ProposalSweeperIntervalSeconds { get; set; } = 15;
}

public sealed class DashboardOptions
{
    public const string SectionName = "Dashboard";

    /// <summary>When non-empty, protects dashboard API write/read endpoints and /kill, /resume.</summary>
    public string AuthToken { get; set; } = string.Empty;
    public bool RequireAuthForReads { get; set; } = true;
    public int StreamIntervalSeconds { get; set; } = 2;
    public string[] AllowedCorsOrigins { get; set; } =
    [
        "http://localhost:5173",
        "http://127.0.0.1:5173",
        "http://localhost:3000",
        "http://127.0.0.1:3000"
    ];
}

public sealed class UniversalEngineOptions
{
    public const string SectionName = "UniversalEngine";

    public bool EnableBackgroundSchedulers { get; set; } = true;
    /// <summary>Scanners always remain recommendations-only; never trigger broker orders automatically.</summary>
    public bool ScannersRecommendationsOnly { get; set; } = true;

    public int MaxQuoteAgeSeconds { get; set; } = 60;
    public int MaxOptionChainAgeSeconds { get; set; } = 300;
    public int MaxCandleDelaySeconds { get; set; } = 90;
    public int MaxNewsAgeHours { get; set; } = 24;

    public int ProviderHealthIntervalSeconds { get; set; } = 60;
    public int LiveScannerIntervalSeconds { get; set; } = 120;
    public int NewsPollIntervalSeconds { get; set; } = 600;
    public int MacroPollIntervalSeconds { get; set; } = 900;

    /// <summary>Watchlist / equity scan universe symbols evaluated when no full bhavcopy cache exists.</summary>
    public string[] DefaultEquityUniverse { get; set; } =
    [
        "RELIANCE", "HDFCBANK", "ICICIBANK", "INFY", "TCS", "SBIN", "AXISBANK", "KOTAKBANK",
        "LT", "ITC", "BHARTIARTL", "BAJFINANCE", "HINDUNILVR", "MARUTI", "SUNPHARMA",
        "TATAMOTORS", "TATASTEEL", "NTPC", "POWERGRID", "M&M"
    ];

    /// <summary>Public official RSS feeds polled automatically (no scraping of paywalled content).</summary>
    public string[] RssFeeds { get; set; } =
    [
        "https://www.rbi.org.in/pressreleases_rss.xml",
        "https://www.sebi.gov.in/sebirss.xml",
        "https://www.nseindia.com/rss-feed",
        "https://www.bseindia.com/rss.aspx"
    ];

    /// <summary>Optional licensed API keys (always server-side, never returned to browser).</summary>
    public string NewsApiKey { get; set; } = string.Empty;
    public string NewsApiBaseUrl { get; set; } = "https://newsapi.org/v2";
    public string[] NewsApiQueries { get; set; } = ["India stock market", "NIFTY OR Sensex", "RBI OR Fed OR inflation", "crude oil OR geopolitics"];
    public string AlphaVantageApiKey { get; set; } = string.Empty;
    public string TwelveDataApiKey { get; set; } = string.Empty;
    public string FredApiKey { get; set; } = string.Empty;
    public bool EnableEcbFxFeed { get; set; } = true;
    /// <summary>Send Telegram notifications whenever any of the 12 scanners produces candidates.</summary>
    public bool NotifyTelegramOnScannerSignals { get; set; } = true;
    /// <summary>Deduplication window (seconds) for identical scheduled scanner alerts on Telegram.</summary>
    public int ScannerTelegramCooldownSeconds { get; set; } = 300;
}

/// <summary>
/// Configuration for NSE's official free Streamable-HTTP MCP servers (mcp.nseindia.in).
/// Note: CM Live data is delayed 1-3 min and EOD bhavcopy prices are unadjusted for splits/bonuses;
/// DhanHQ remains primary for live V-Squeeze execution, ticks, and option chains.
/// </summary>
public sealed class NseMcpOptions
{
    public const string SectionName = "NseMcp";

    public bool Enabled { get; set; } = true;
    public string BhavcopyEndpoint { get; set; } = "https://mcp.nseindia.in/bhavcopy/cm/mcp";
    public string MarketLiveEndpoint { get; set; } = "https://mcp.nseindia.in/cmmkt/mcp";
    public int TimeoutSeconds { get; set; } = 15;
    public int MinRequestIntervalMs { get; set; } = 500;
    public bool UseAsFallbackForDhan { get; set; } = true;
    public TimeOnly BhavcopySyncTimeIst { get; set; } = new(17, 0, 0);
    public int CacheTtlSeconds { get; set; } = 60;
}
