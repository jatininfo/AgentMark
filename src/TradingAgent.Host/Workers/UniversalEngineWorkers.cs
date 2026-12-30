using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Host.Workers;

/// <summary>
/// Automated background worker for the Universal Market Intelligence Engine:
/// - Polls official RSS / licensed News feeds on schedule (no manual upload).
/// - Polls automated ECB FX / optional FRED Macro data on schedule.
/// - Refreshes Provider Registry health & pushes changes over SignalR.
/// - Triggers scheduled Pre-Market, Live Intraday, EOD, 52W Recovery & Performance scans respecting NSE calendar.
/// </summary>
public sealed class UniversalEngineSchedulerWorker : BackgroundService
{
    private readonly IEnumerable<INewsProvider> _newsProviders;
    private readonly IMacroDataProvider _macroProvider;
    private readonly IProviderRegistry _providerRegistry;
    private readonly IScannerOrchestrator _orchestrator;
    private readonly ITradingCalendar _calendar;
    private readonly IUniversalRepository _repo;
    private readonly IMarketRealtimePublisher _publisher;
    private readonly UniversalEngineOptions _options;
    private readonly INseMcpClient? _nseMcp;
    private readonly NseMcpOptions _nseMcpOptions;
    private readonly IClock _clock;
    private readonly ILogger<UniversalEngineSchedulerWorker> _logger;

    private DateTimeOffset _lastNewsPoll = DateTimeOffset.MinValue;
    private DateTimeOffset _lastMacroPoll = DateTimeOffset.MinValue;
    private DateTimeOffset _lastHealthPoll = DateTimeOffset.MinValue;
    private DateTimeOffset _lastLiveScan = DateTimeOffset.MinValue;
    private DateOnly? _lastPreMarketDate;
    private DateOnly? _lastEodDate;
    private DateOnly? _lastBhavcopySyncDate;
    private bool _initialBreadthSynced;

    public UniversalEngineSchedulerWorker(
        IEnumerable<INewsProvider> newsProviders,
        IMacroDataProvider macroProvider,
        IProviderRegistry providerRegistry,
        IScannerOrchestrator orchestrator,
        ITradingCalendar calendar,
        IUniversalRepository repo,
        IMarketRealtimePublisher publisher,
        IOptions<UniversalEngineOptions> options,
        IClock clock,
        ILogger<UniversalEngineSchedulerWorker> logger,
        INseMcpClient? nseMcp = null,
        IOptions<NseMcpOptions>? nseMcpOptions = null)
    {
        _newsProviders = newsProviders;
        _macroProvider = macroProvider;
        _providerRegistry = providerRegistry;
        _orchestrator = orchestrator;
        _calendar = calendar;
        _repo = repo;
        _publisher = publisher;
        _options = options.Value;
        _nseMcp = nseMcp;
        _nseMcpOptions = nseMcpOptions?.Value ?? new NseMcpOptions();
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableBackgroundSchedulers) return;

        // Initial warm-up delay so DB schema & Dhan workers come up cleanly first.
        await Task.Delay(TimeSpan.FromSeconds(8), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
            var todayIst = IstTime.TodayIst(now.UtcDateTime);
            var timeIst = IstTime.TimeOfDayIst(now.UtcDateTime);

            try
            {
                if ((now - _lastHealthPoll).TotalSeconds >= Math.Max(30, _options.ProviderHealthIntervalSeconds))
                {
                    var providers = await _providerRegistry.RefreshHealthAsync(stoppingToken);
                    await _publisher.PublishAsync("ProviderHealth", "ProviderHealthChanged", new { providers, checkedAtUtc = now }, stoppingToken);
                    _lastHealthPoll = now;
                }

                if ((now - _lastNewsPoll).TotalSeconds >= Math.Max(120, _options.NewsPollIntervalSeconds))
                {
                    await PollNewsAsync(stoppingToken);
                    _lastNewsPoll = now;
                }

                if ((now - _lastMacroPoll).TotalSeconds >= Math.Max(180, _options.MacroPollIntervalSeconds))
                {
                    await PollMacroAsync(stoppingToken);
                    _lastMacroPoll = now;
                }

                if (!_initialBreadthSynced && _nseMcp is { IsEnabled: true })
                {
                    _initialBreadthSynced = true;
                    var existing = await _repo.GetLatestBreadthAsync(stoppingToken);
                    if (existing is null)
                    {
                        await SyncBhavcopyBreadthAsync(null, stoppingToken);
                    }
                }

                if (_calendar.IsTradingDay(todayIst))
                {
                    if (timeIst >= new TimeOnly(8, 45) && timeIst < new TimeOnly(9, 15) && _lastPreMarketDate != todayIst)
                    {
                        await _orchestrator.RunScannerAsync("PRE_MARKET", "scheduled", todayIst, stoppingToken);
                        _lastPreMarketDate = todayIst;
                    }

                    if (_calendar.IsMarketOpen(now) && (now - _lastLiveScan).TotalSeconds >= Math.Max(60, _options.LiveScannerIntervalSeconds))
                    {
                        await _orchestrator.RunScannerAsync("LIVE_INTRADAY", "scheduled", todayIst, stoppingToken);
                        await _orchestrator.RunScannerAsync("NIFTY_OPTIONS", "scheduled", todayIst, stoppingToken);
                        await _orchestrator.RunScannerAsync("BREAKOUT_MOMENTUM", "scheduled", todayIst, stoppingToken);
                        await _orchestrator.RunScannerAsync("VWAP_PROFILE", "scheduled", todayIst, stoppingToken);
                        await _orchestrator.RunScannerAsync("SMC_SCANNER", "scheduled", todayIst, stoppingToken);
                        _lastLiveScan = now;
                    }

                    if (timeIst >= new TimeOnly(16, 0) && _lastEodDate != todayIst)
                    {
                        await _orchestrator.RunScannerAsync("NSE_EOD", "scheduled", todayIst, stoppingToken);
                        await _orchestrator.RunScannerAsync("RECOVERY_52W", "scheduled", todayIst, stoppingToken);
                        await _orchestrator.RunScannerAsync("PERFORMANCE", "scheduled", todayIst, stoppingToken);
                        _lastEodDate = todayIst;
                    }

                    if (_nseMcp is { IsEnabled: true } && timeIst >= _nseMcpOptions.BhavcopySyncTimeIst && _lastBhavcopySyncDate != todayIst)
                    {
                        await SyncBhavcopyBreadthAsync(todayIst, stoppingToken);
                        _lastBhavcopySyncDate = todayIst;
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "UniversalEngineSchedulerWorker iteration failed");
            }

            await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
        }
    }

    private async Task SyncBhavcopyBreadthAsync(DateOnly? sessionDate, CancellationToken ct)
    {
        if (_nseMcp is null || !_nseMcp.IsEnabled) return;
        try
        {
            var breadth = await _nseMcp.GetMarketBreadthAsync(sessionDate, ct);
            if (breadth is not null)
            {
                await _repo.SaveBreadthSnapshotAsync(breadth, ct);
                _providerRegistry.RecordSuccess("NSE_MCP_BHAVCOPY");
                _logger.LogInformation("Synced NSE Bhavcopy market breadth for {Date}: A={Adv} D={Dec} Ratio={Ratio}",
                    breadth.SessionDateIst, breadth.Advancers, breadth.Decliners, breadth.AdvanceDeclineRatio);
            }
        }
        catch (Exception ex)
        {
            _providerRegistry.RecordError("NSE_MCP_BHAVCOPY", ex.Message);
            _logger.LogWarning(ex, "NSE Bhavcopy market breadth sync failed");
        }
    }

    private async Task PollNewsAsync(CancellationToken ct)
    {
        foreach (var provider in _newsProviders.Where(p => p.IsConfigured))
        {
            try
            {
                var items = await provider.FetchLatestAsync(null, ct);
                if (items.Count > 0)
                {
                    await _repo.SaveNewsItemsAsync(items, ct);
                    _providerRegistry.RecordSuccess(provider.ProviderId);
                    await _publisher.PublishAsync("Alerts", "NewsEventReceived", new { provider = provider.ProviderId, count = items.Count, fetchedAtUtc = _clock.UtcNow }, ct);
                }
            }
            catch (Exception ex)
            {
                _providerRegistry.RecordError(provider.ProviderId, ex.Message);
                _logger.LogWarning(ex, "Automated news poll failed for {Provider}", provider.ProviderId);
            }
        }
    }

    private async Task PollMacroAsync(CancellationToken ct)
    {
        if (!_macroProvider.IsConfigured) return;
        try
        {
            var snap = await _macroProvider.GetLatestMacroAsync(ct);
            if (snap is not null)
            {
                await _repo.SaveMacroSnapshotAsync(snap, ct);
                _providerRegistry.RecordSuccess(_macroProvider.ProviderId);
            }
        }
        catch (Exception ex)
        {
            _providerRegistry.RecordError(_macroProvider.ProviderId, ex.Message);
            _logger.LogWarning(ex, "Automated macro poll failed");
        }
    }
}
