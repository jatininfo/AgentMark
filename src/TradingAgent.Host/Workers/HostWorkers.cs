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
    private readonly IStrategy _strategy;
    private readonly IProposalOrchestrator _orchestrator;
    private readonly IPositionMonitor _positionMonitor;
    private readonly ILogger<StrategyExecutionWorker> _logger;

    public StrategyExecutionWorker(
        ICandleFeed candleFeed,
        IStrategy strategy,
        IProposalOrchestrator orchestrator,
        IPositionMonitor positionMonitor,
        ILogger<StrategyExecutionWorker> logger)
    {
        _candleFeed = candleFeed;
        _strategy = strategy;
        _orchestrator = orchestrator;
        _positionMonitor = positionMonitor;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("StrategyExecutionWorker listening for closed 5-minute candles");

        await foreach (var candle in _candleFeed.ClosedCandles.ReadAllAsync(stoppingToken))
        {
            if (candle.Timeframe != CandleTimeframe.FiveMinutes || !candle.IsClosed) continue;

            try
            {
                var history = _candleFeed.GetHistory(candle.SecurityId, CandleTimeframe.FiveMinutes);
                var ema9 = IndicatorCalculator.ComputeEma9(history);
                await _positionMonitor.OnFuturesCandleCloseAsync(candle, ema9, stoppingToken);

                var vwap = _candleFeed.GetSessionVwap(candle.SecurityId);
                var signal = _strategy.EvaluateCandleClose(candle, history, vwap);
                if (signal is not null)
                {
                    await _orchestrator.HandleSignalAsync(signal, stoppingToken);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error evaluating closed candle for securityId={SecId}", candle.SecurityId);
            }
        }
    }
}

/// <summary>
/// Runs daily IST operational jobs from spec §5.1 & §4.6:
/// 08:30 Scrip Master sync + Futures warm-up, 08:40 Token health check,
/// periodic Option Chain polling (for 15m OI unwinding history), and 15:15 hard intraday square-off.
/// </summary>
public sealed class MarketScheduleWorker : BackgroundService
{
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

    private DateOnly? _lastScripSyncDate;
    private DateOnly? _lastTokenCheckDate;
    private DateOnly? _lastSquareOffDate;
    private DateTime _lastOptionChainPollUtc = DateTime.MinValue;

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
        ILogger<MarketScheduleWorker> logger)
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
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Rehydrate open positions on startup for crash safety.
        try
        {
            await _positionMonitor.RehydrateAsync(stoppingToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Position rehydration failed on startup (DB may still be initializing)");
        }

        if (!string.IsNullOrWhiteSpace(_dhanOptions.AccessToken))
        {
            await RunScripMasterAndWarmupAsync(IstTime.TodayIst(_clock.UtcNow), stoppingToken);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var nowUtc = _clock.UtcNow;
                var todayIst = IstTime.TodayIst(nowUtc);
                var timeIst = IstTime.TimeOfDayIst(nowUtc);
                var isTradingDay = IstTime.ToIst(nowUtc).DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday;

                if (isTradingDay && !string.IsNullOrWhiteSpace(_dhanOptions.AccessToken))
                {
                    // 08:30 IST Scrip Master sync + indicator warm-up.
                    if (timeIst >= _tradingOptions.ScripMasterSyncTimeIst && _lastScripSyncDate != todayIst)
                    {
                        await RunScripMasterAndWarmupAsync(todayIst, stoppingToken);
                        _lastScripSyncDate = todayIst;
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
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "Error in MarketScheduleWorker loop");
            }

            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }

    private async Task RunScripMasterAndWarmupAsync(DateOnly todayIst, CancellationToken ct)
    {
        try
        {
            await _scripMaster.SyncAsync(ct);
            await _vixProvider.RefreshAsync(ct);

            var activeFut = _scripMaster.GetCurrentMonthFuture(_tradingOptions.PrimaryUnderlying, todayIst);
            if (activeFut is null) return;

            await _subscriptions.SubscribeAsync(
            [
                (DhanExchangeSegment.NseFno, activeFut.SecurityId),
                (DhanExchangeSegment.IdxI, _tradingOptions.PrimarySpotSecurityId)
            ], requestCode: 21, ct);

            // Fetch trailing 5-minute Futures bars across previous 5 calendar days for 20-bar warm-up.
            var warmupCandles = await _dhanRestClient.GetIntradayHistoricalAsync(
                activeFut.SecurityId,
                "NSE_FNO",
                "FUTIDX",
                intervalMinutes: 5,
                fromUtc: _clock.UtcNow.AddDays(-5),
                toUtc: _clock.UtcNow,
                ct);

            _candleFeed.WarmUp(activeFut.SecurityId, warmupCandles);
            _logger.LogInformation("Warmed up {Count} 5m candles for {Symbol} ({SecId})",
                warmupCandles.Count, activeFut.TradingSymbol, activeFut.SecurityId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed morning Scrip Master sync / warm-up");
        }
    }

    private async Task PollOptionChainAsync(DateOnly todayIst, CancellationToken ct)
    {
        var scripId = int.TryParse(_tradingOptions.PrimarySpotSecurityId, out var id) ? id : 13;
        var expiries = _scripMaster.GetUpcomingOptionExpiries(_tradingOptions.PrimaryUnderlying, todayIst);
        if (expiries.Count == 0)
        {
            expiries = await _dhanRestClient.GetOptionExpiryListAsync(scripId, _tradingOptions.PrimarySpotSegment, ct);
        }
        if (expiries.Count == 0) return;

        var snapshot = await _dhanRestClient.GetOptionChainAsync(
            scripId,
            _tradingOptions.PrimarySpotSegment,
            expiries[0],
            _tradingOptions.PrimaryUnderlying,
            ct);

        _oiStore.RecordSnapshot(snapshot);
    }
}
