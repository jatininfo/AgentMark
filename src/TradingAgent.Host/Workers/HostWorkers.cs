using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Strategies;

namespace TradingAgent.Host.Workers;

/// <summary>
/// Consumes closed 5-minute Futures candles from MarketDataPipeline, feeds AdaptivePositionMonitor
/// (Structural SL & 9 EMA runner trail), and evaluates VSqueezeOptionStrategy for new signals.
/// </summary>
public sealed class StrategyExecutionWorker : BackgroundService
{
    private readonly ICandleFeed _candleFeed;
    private readonly IReadOnlyList<IStrategy> _strategies;
    private readonly IStrategyRegistry? _strategyRegistry;
    private readonly IProposalOrchestrator _orchestrator;
    private readonly IPositionMonitor _positionMonitor;
    private readonly IStrategySignalLogRepository _signalLogRepo;
    private readonly TradingOptions _tradingOptions;
    private readonly IExecutionSettingsService? _executionSettings;
    private readonly ILogger<StrategyExecutionWorker> _logger;

    public StrategyExecutionWorker(
        ICandleFeed candleFeed,
        IEnumerable<IStrategy> strategies,
        IProposalOrchestrator orchestrator,
        IPositionMonitor positionMonitor,
        IStrategySignalLogRepository signalLogRepo,
        IOptions<TradingOptions> tradingOptions,
        ILogger<StrategyExecutionWorker> logger,
        IExecutionSettingsService? executionSettings = null,
        IStrategyRegistry? strategyRegistry = null)
    {
        _candleFeed = candleFeed;
        _strategies = strategies.ToList();
        _strategyRegistry = strategyRegistry;
        _orchestrator = orchestrator;
        _positionMonitor = positionMonitor;
        _signalLogRepo = signalLogRepo;
        _tradingOptions = tradingOptions.Value;
        _executionSettings = executionSettings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("StrategyExecutionWorker listening for closed 5-minute candles ({Count} registered strategies)", _strategies.Count);

        await foreach (var candle in _candleFeed.ClosedCandles.ReadAllAsync(stoppingToken))
        {
            if (candle.Timeframe != CandleTimeframe.FiveMinutes || !candle.IsClosed) continue;

            try
            {
                var history = _candleFeed.GetHistory(candle.SecurityId, CandleTimeframe.FiveMinutes);
                var ema9 = IndicatorCalculator.ComputeEma9(history);
                await _positionMonitor.OnFuturesCandleCloseAsync(candle, ema9, stoppingToken);

                var vwap = _candleFeed.GetSessionVwap(candle.SecurityId);
                var activeStrategies = _strategyRegistry is not null
                    ? _strategyRegistry.GetEnabledStrategies()
                    : _strategies;

                foreach (var strategy in activeStrategies)
                {
                    var evaluatedAtUtc = candle.OpenTimeUtc.AddMinutes(5);
                    try
                    {
                        var eval = strategy.EvaluateWithDiagnostics(candle, history, vwap);
                        if (eval.Signal is not null)
                        {
                            _strategyRegistry?.RecordEvaluation(strategy.StrategyId, evaluatedAtUtc, true, $"Signal: {eval.Signal.Direction}");
                            // ProposalOrchestrator runs ISignalScoringWorkflow and persists the final outcome.
                            await _orchestrator.HandleSignalAsync(eval.Signal, stoppingToken);
                        }
                        else if (eval.AuditLog is not null)
                        {
                            _strategyRegistry?.RecordEvaluation(strategy.StrategyId, evaluatedAtUtc, false, eval.AuditLog.OutcomeReason);
                            var mode = (_executionSettings?.Current.ExecutionMode ?? _tradingOptions.ExecutionMode).ToString().ToUpperInvariant();
                            await _signalLogRepo.AddAsync(eval.AuditLog with { ExecutionMode = mode }, stoppingToken);
                        }
                        else
                        {
                            _strategyRegistry?.RecordEvaluation(strategy.StrategyId, evaluatedAtUtc, false, "No signal");
                        }
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        _logger.LogError(ex, "Error evaluating strategy {StrategyId} on closed candle {SecId}", strategy.StrategyId, candle.SecurityId);
                        _strategyRegistry?.RecordEvaluation(strategy.StrategyId, evaluatedAtUtc, false, $"Error: {ex.Message}");
                    }
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error processing closed candle for securityId={SecId}", candle.SecurityId);
            }
        }
    }
}

public interface IMarketSyncTrigger
{
    Task<bool> RunScripMasterAndWarmupAsync(DateOnly todayIst, CancellationToken ct);
}

/// <summary>
/// Runs daily IST operational jobs from spec §5.1 & §4.6:
/// 08:30 Scrip Master sync + Futures warm-up, 08:40 Token health check,
/// periodic Option Chain polling (for 15m OI unwinding history), and 15:15 hard intraday square-off.
/// </summary>
public sealed class MarketScheduleWorker : BackgroundService, IMarketSyncTrigger
{
    private static readonly int[] WarmupRetrySeconds = [30, 60, 120, 300];

    private readonly IDhanScripMasterService _scripMaster;
    private readonly IDhanRestClient _dhanRestClient;
    private readonly IMarketFeedSubscriptionManager _subscriptions;
    private readonly ICandleFeed _candleFeed;
    private readonly IOptionChainSnapshotStore _oiStore;
    private readonly IVixProvider _vixProvider;
    private readonly IPositionMonitor _positionMonitor;
    private readonly ITelegramHitlService _telegram;
    private readonly TradingOptions _tradingOptions;
    private readonly DhanOptions _dhanOptions;
    private readonly IClock _clock;
    private readonly ILogger<MarketScheduleWorker> _logger;
    private readonly IRedisStateService? _redis;
    private readonly TradingAgent.Domain.Universal.INseMcpClient? _nseMcp;

    private bool _rehydrated;
    private bool _initialWarmupCompleted;
    private int _warmupRetryAttempt;
    private DateTime _nextWarmupRetryUtc = DateTime.MinValue;
    private DateOnly? _lastScripSyncDate;
    private DateOnly? _lastTokenCheckDate;
    private DateOnly? _lastSquareOffDate;
    private DateTime _lastOptionChainPollUtc = DateTime.MinValue;
    private DateTime _lastOpenPosRefreshUtc = DateTime.MinValue;

    public MarketScheduleWorker(
        IDhanScripMasterService scripMaster,
        IDhanRestClient dhanRestClient,
        IMarketFeedSubscriptionManager subscriptions,
        ICandleFeed candleFeed,
        IOptionChainSnapshotStore oiStore,
        IVixProvider vixProvider,
        IPositionMonitor positionMonitor,
        ITelegramHitlService telegram,
        IOptions<TradingOptions> tradingOptions,
        IOptions<DhanOptions> dhanOptions,
        IClock clock,
        ILogger<MarketScheduleWorker> logger,
        IRedisStateService? redis = null,
        TradingAgent.Domain.Universal.INseMcpClient? nseMcp = null)
    {
        _scripMaster = scripMaster;
        _dhanRestClient = dhanRestClient;
        _subscriptions = subscriptions;
        _candleFeed = candleFeed;
        _oiStore = oiStore;
        _vixProvider = vixProvider;
        _positionMonitor = positionMonitor;
        _telegram = telegram;
        _tradingOptions = tradingOptions.Value;
        _dhanOptions = dhanOptions.Value;
        _clock = clock;
        _logger = logger;
        _redis = redis;
        _nseMcp = nseMcp;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (!_rehydrated)
            {
                try
                {
                    await _positionMonitor.RehydrateAsync(stoppingToken);
                    _rehydrated = true;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Position rehydration failed (DB may still be initializing); will retry");
                }
            }
            try
            {
                var nowUtc = _clock.UtcNow;
                var todayIst = IstTime.TodayIst(nowUtc);
                var timeIst = IstTime.TimeOfDayIst(nowUtc);
                var isTradingDay = IstTime.ToIst(nowUtc).DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday;
                var hasToken = !string.IsNullOrWhiteSpace(_dhanOptions.AccessToken);

                // Retry initial Scrip Master sync + subscriptions until it succeeds (even on off-hours/weekends).
                if (hasToken && !_initialWarmupCompleted && nowUtc >= _nextWarmupRetryUtc)
                {
                    var ok = await RunScripMasterAndWarmupAsync(todayIst, stoppingToken);
                    if (ok)
                    {
                        _initialWarmupCompleted = true;
                        _warmupRetryAttempt = 0;
                        _lastScripSyncDate = todayIst;
                    }
                    else
                    {
                        var delaySec = WarmupRetrySeconds[Math.Min(_warmupRetryAttempt, WarmupRetrySeconds.Length - 1)];
                        _warmupRetryAttempt++;
                        _nextWarmupRetryUtc = nowUtc.AddSeconds(delaySec);
                        _logger.LogWarning("Initial Scrip Master/subscription sync failed; retrying in {DelaySeconds}s (attempt {Attempt}).",
                            delaySec, _warmupRetryAttempt);
                    }
                }

                if (isTradingDay && hasToken)
                {
                    // 08:30 IST Scrip Master sync + indicator warm-up.
                    if (timeIst >= _tradingOptions.ScripMasterSyncTimeIst && _lastScripSyncDate != todayIst)
                    {
                        if (await RunScripMasterAndWarmupAsync(todayIst, stoppingToken))
                        {
                            _lastScripSyncDate = todayIst;
                            _initialWarmupCompleted = true;
                        }
                    }

                    // 08:40 IST Profile / Token health check.
                    if (timeIst >= _tradingOptions.TokenHealthCheckTimeIst && _lastTokenCheckDate != todayIst)
                    {
                        var healthy = await _dhanRestClient.CheckProfileHealthAsync(stoppingToken);
                        if (!healthy)
                        {
                            await _telegram.SendAlertAsync("🚨 URGENT: DhanHQ Access Token health check FAILED at 08:40 IST. Renew token before 09:15 IST!", stoppingToken);
                        }
                        else
                        {
                            await _telegram.SendAlertAsync($"✅ DhanHQ Token OK ({_tradingOptions.ExecutionMode} mode). VIX={_vixProvider.CurrentVix:0.00} (5D slope {_vixProvider.Vix5DaySlope:+0.00;-0.00;0.00}).", stoppingToken);
                        }
                        _lastTokenCheckDate = todayIst;
                    }

                    // Periodic Option Chain polling during market hours (09:15 - 15:00 IST) for 15m OI unwinding history.
                    if (timeIst >= new TimeOnly(9, 15) && timeIst <= new TimeOnly(15, 0)
                        && (nowUtc - _lastOptionChainPollUtc).TotalSeconds >= Math.Max(15, _tradingOptions.OptionChainPollIntervalSeconds))
                    {
                        await PollOptionChainAsync(todayIst, stoppingToken);
                        _lastOptionChainPollUtc = nowUtc;
                    }

                    // 15:15 IST Hard Intraday Square-Off.
                    if (timeIst >= _tradingOptions.HardSquareOffTimeIst && _lastSquareOffDate != todayIst)
                    {
                        _logger.LogWarning("Executing 15:15 IST hard intraday square-off");
                        await _positionMonitor.SquareOffAllAsync(ExitReason.EndOfDaySquareOff, stoppingToken);
                        _lastSquareOffDate = todayIst;
                    }
                }

                // Live fallback LTP refresh for open positions whose WebSocket feed hasn't ticked in >15s
                // (e.g., equity scanner positions, reconnect windows, or delayed NSE quotes).
                if (_positionMonitor.OpenPositions.Count > 0 && (nowUtc - _lastOpenPosRefreshUtc).TotalSeconds >= 15)
                {
                    await RefreshStaleOpenPositionPricesAsync(nowUtc, stoppingToken);
                    _lastOpenPosRefreshUtc = nowUtc;
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error in MarketScheduleWorker loop");
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    public async Task<bool> RunScripMasterAndWarmupAsync(DateOnly todayIst, CancellationToken ct)
    {
        string activeFutSecId;
        string activeFutSymbol;

        try
        {
            await _scripMaster.SyncAsync(ct);

            var activeFut = _scripMaster.GetCurrentMonthFuture(_tradingOptions.PrimaryUnderlying, todayIst);
            if (activeFut is null)
            {
                _logger.LogWarning("No active current-month future found for {Underlying} as of {Date}",
                    _tradingOptions.PrimaryUnderlying, todayIst);
                return false;
            }

            activeFutSecId = activeFut.SecurityId;
            activeFutSymbol = activeFut.TradingSymbol;

            // Futures support Full Packet (RequestCode 21: LTP + Volume + OI + 5-level depth).
            await _subscriptions.SubscribeAsync(
                [(DhanExchangeSegment.NseFno, activeFut.SecurityId)],
                requestCode: 21,
                ct);

            // Spot indices (IDX_I) do NOT have depth or OI — DhanHQ only pushes ticks for Ticker mode (RequestCode 15).
            await _subscriptions.SubscribeAsync(
                [(DhanExchangeSegment.IdxI, _tradingOptions.PrimarySpotSecurityId)],
                requestCode: 15,
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed Scrip Master sync / WebSocket subscription");
            return false;
        }

        // Historical warm-up and VIX refresh run independently so a chart API error never blocks live subscriptions.
        await _vixProvider.RefreshAsync(ct);

        try
        {
            var warmupCandles = await _dhanRestClient.GetIntradayHistoricalAsync(
                activeFutSecId,
                "NSE_FNO",
                "FUTIDX",
                intervalMinutes: 5,
                fromUtc: _clock.UtcNow.AddDays(-5),
                toUtc: _clock.UtcNow,
                ct);

            _candleFeed.WarmUp(activeFutSecId, warmupCandles);
            _logger.LogInformation("Warmed up {Count} 5m candles for {Symbol} ({SecId})",
                warmupCandles.Count, activeFutSymbol, activeFutSecId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Historical 5m warm-up failed for {Symbol} ({SecId}); live feed subscriptions remain active.",
                activeFutSymbol, activeFutSecId);
        }

        var nowIst = IstTime.ToIst(_clock.UtcNow);
        var timeIst = IstTime.TimeOfDayIst(_clock.UtcNow);
        if (nowIst.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday
            && timeIst >= new TimeOnly(9, 15) && timeIst <= new TimeOnly(15, 0))
        {
            await PollOptionChainAsync(todayIst, ct);
            _lastOptionChainPollUtc = _clock.UtcNow;
        }

        return true;
    }

    private async Task PollOptionChainAsync(DateOnly todayIst, CancellationToken ct)
    {
        try
        {
            var scripId = int.TryParse(_tradingOptions.PrimarySpotSecurityId, out var id) ? id : 13;
            var expiries = _scripMaster.GetUpcomingOptionExpiries(_tradingOptions.PrimaryUnderlying, todayIst);
            if (expiries.Count == 0)
            {
                expiries = await _dhanRestClient.GetOptionExpiryListAsync(scripId, _tradingOptions.PrimarySpotSegment, ct);
            }
            if (expiries.Count == 0)
            {
                _logger.LogWarning("Option chain poll skipped: no upcoming expiries for {Underlying}", _tradingOptions.PrimaryUnderlying);
                return;
            }

            var snapshot = await _dhanRestClient.GetOptionChainAsync(
                scripId,
                _tradingOptions.PrimarySpotSegment,
                expiries[0],
                _tradingOptions.PrimaryUnderlying,
                ct);

            _oiStore.RecordSnapshot(snapshot);
            var count = _oiStore.GetSnapshotCount(_tradingOptions.PrimaryUnderlying);
            if (count <= 2)
            {
                _logger.LogInformation("Recorded option chain snapshot #{Count} for {Underlying} expiry {Expiry} ({Strikes} strikes)",
                    count, _tradingOptions.PrimaryUnderlying, expiries[0], snapshot.Strikes.Count);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Option chain poll failed for {Underlying}; will retry next interval.", _tradingOptions.PrimaryUnderlying);
        }
    }

    private async Task RefreshStaleOpenPositionPricesAsync(DateTime nowUtc, CancellationToken ct)
    {
        if (_redis is null) return;

        foreach (var pos in _positionMonitor.OpenPositions)
        {
            var lastTick = _positionMonitor.GetLastTickUtc(pos.OptionSecurityId);
            if (lastTick.HasValue && (nowUtc - lastTick.Value).TotalSeconds < 15)
            {
                continue;
            }

            try
            {
                decimal? freshLtp = null;
                DateTime tickTime = nowUtc;

                // 1. Check latest option chain snapshot for matching option contract.
                var chain = _oiStore.GetLatest(pos.Underlying);
                var strike = chain?.Strikes.FirstOrDefault(s => s.SecurityId == pos.OptionSecurityId);
                if (strike is not null && strike.LastPrice > 0m)
                {
                    freshLtp = strike.LastPrice;
                    tickTime = chain!.CapturedAtUtc;
                }
                else if (_nseMcp is { IsEnabled: true })
                {
                    // 2. Fallback for equity scanner positions (NSE MCP delayed live / bhavcopy EOD quote).
                    var scrip = _scripMaster.GetBySecurityId(pos.OptionSecurityId);
                    var looksLikeOption = pos.TradingSymbol.EndsWith("CE", StringComparison.OrdinalIgnoreCase)
                                          || pos.TradingSymbol.EndsWith("PE", StringComparison.OrdinalIgnoreCase);
                    var isEquity = (scrip is null && !looksLikeOption) || scrip?.Segment.Equals("E", StringComparison.OrdinalIgnoreCase) == true;
                    if (isEquity)
                    {
                        var quote = await _nseMcp.GetEquityQuoteAsync(pos.Underlying, ct);
                        if (quote is not null && quote.LastTradedPrice > 0m)
                        {
                            freshLtp = quote.LastTradedPrice;
                            tickTime = quote.RetrievedAtUtc.UtcDateTime;
                        }
                    }
                }

                if (freshLtp.HasValue && freshLtp.Value > 0m)
                {
                    await _redis.SetLtpAsync(pos.OptionSecurityId, freshLtp.Value, ct);
                    await _positionMonitor.OnOptionTickAsync(new TradingAgent.Domain.Models.Tick(
                        pos.OptionSecurityId,
                        freshLtp.Value,
                        0,
                        tickTime,
                        freshLtp.Value,
                        freshLtp.Value), ct);
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "Fallback LTP refresh skipped for open position {Symbol}", pos.TradingSymbol);
            }
        }
    }
}

/// <summary>
/// Registers Telegram bot menu commands and sends a startup health notification
/// summarizing all dependency connections once background workers have had a brief moment to initialize.
/// </summary>
public sealed class StartupNotificationWorker : BackgroundService
{
    private readonly TradingAgent.Host.Services.IDependencyHealthService _healthService;
    private readonly TradingAgent.Infrastructure.Telegram.ITelegramBotMessenger _telegram;
    private readonly ILogger<StartupNotificationWorker> _logger;

    public StartupNotificationWorker(
        TradingAgent.Host.Services.IDependencyHealthService healthService,
        TradingAgent.Infrastructure.Telegram.ITelegramBotMessenger telegram,
        ILogger<StartupNotificationWorker> logger)
    {
        _healthService = healthService;
        _telegram = telegram;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Give DB/Redis/WebSocket workers and initial Scrip Master sync a moment to connect.
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

            await _telegram.RegisterCommandsAsync(stoppingToken);
            var report = await _healthService.CheckAllAsync(bypassCache: true, stoppingToken);
            var message = TradingAgent.Host.Services.DependencyHealthService.FormatTelegramReport(report, isStartup: true);
            await _telegram.SendHealthReportAsync(message, stoppingToken);
            _logger.LogInformation("Startup health notification sent (overall={Status})", report.Status);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send startup Telegram health notification");
        }
    }
}
