using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.MarketData;

/// <summary>
/// Tracks India VIX and its 5-day slope: ΔVIX_5d = VIX_{t-1} - VIX_{t-6}.
/// Uses DhanHQ daily historical first, with automatic fallback to NSE Bhavcopy MCP (market mood / index history).
/// </summary>
public sealed class DhanVixProvider : IVixProvider
{
    private readonly IDhanRestClient _dhanRestClient;
    private readonly INseMcpClient? _nseMcp;
    private readonly TradingOptions _tradingOptions;
    private readonly StrategyOptions _strategyOptions;
    private readonly IClock _clock;
    private readonly ILogger<DhanVixProvider> _logger;

    public decimal CurrentVix { get; private set; } = 14.0m;
    public decimal Vix5DaySlope { get; private set; } = 0.0m;

    public string RegimeLabel
    {
        get
        {
            if (CurrentVix < _strategyOptions.LowVixThreshold) return "LOW_VIX";
            if (CurrentVix > _strategyOptions.HighVixThreshold) return "HIGH_VIX";
            return Vix5DaySlope < 0m ? "VIX_DECAY" : "VIX_NORMAL_EXPANDING";
        }
    }

    public DhanVixProvider(
        IDhanRestClient dhanRestClient,
        IOptions<TradingOptions> tradingOptions,
        IOptions<StrategyOptions> strategyOptions,
        IClock clock,
        ILogger<DhanVixProvider> logger,
        INseMcpClient? nseMcp = null)
    {
        _dhanRestClient = dhanRestClient;
        _nseMcp = nseMcp;
        _tradingOptions = tradingOptions.Value;
        _strategyOptions = strategyOptions.Value;
        _clock = clock;
        _logger = logger;
    }

    public void SetSnapshot(decimal currentVix, decimal vix5DaySlope)
    {
        CurrentVix = currentVix;
        Vix5DaySlope = vix5DaySlope;
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var todayIst = IstTime.TodayIst(_clock.UtcNow);
        var refreshed = false;

        try
        {
            var fromDate = todayIst.AddDays(-20);
            var candles = await _dhanRestClient.GetDailyHistoricalAsync(
                _tradingOptions.IndiaVixSecurityId,
                "IDX_I",
                "INDEX",
                fromDate,
                todayIst.AddDays(1),
                expiryCode: 0,
                ct);

            var ordered = candles.OrderBy(c => c.OpenTimeUtc).ToList();
            if (ordered.Count >= 6)
            {
                // Formula from spec §4.3: ΔVIX_5d = VIX_{t-1} - VIX_{t-6}
                CurrentVix = ordered[^1].Close;
                Vix5DaySlope = Math.Round(ordered[^1].Close - ordered[^6].Close, 2);
                refreshed = true;
                _logger.LogInformation("VIX refreshed from DhanHQ: current={Vix}, slope5d={Slope}, regime={Regime}", CurrentVix, Vix5DaySlope, RegimeLabel);
            }
            else if (ordered.Count > 0)
            {
                CurrentVix = ordered[^1].Close;
                Vix5DaySlope = 0m;
                refreshed = true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh India VIX from DhanHQ; attempting NSE Bhavcopy MCP fallback.");
        }

        if (!refreshed && _nseMcp is { IsEnabled: true })
        {
            try
            {
                var hist = await _nseMcp.GetIndexHistoryAsync("INDIA VIX", 20, todayIst, ct);
                if (hist.Count >= 6)
                {
                    CurrentVix = hist[^1].Close;
                    Vix5DaySlope = Math.Round(hist[^1].Close - hist[^6].Close, 2);
                    _logger.LogInformation("VIX refreshed from NSE Bhavcopy MCP history: current={Vix}, slope5d={Slope}, regime={Regime}", CurrentVix, Vix5DaySlope, RegimeLabel);
                    return;
                }

                var mood = await _nseMcp.GetMarketMoodAsync(null, ct);
                if (mood?.Vix is > 0m)
                {
                    CurrentVix = mood.Vix.Value;
                    Vix5DaySlope = mood.VixChangePct.HasValue ? Math.Round(mood.Vix.Value * mood.VixChangePct.Value / 100m, 2) : 0m;
                    _logger.LogInformation("VIX refreshed from NSE Bhavcopy MCP market mood: current={Vix}, regime={Regime}", CurrentVix, RegimeLabel);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "NSE Bhavcopy MCP VIX fallback failed; retaining VIX={Vix}, slope={Slope}", CurrentVix, Vix5DaySlope);
            }
        }
    }
}
