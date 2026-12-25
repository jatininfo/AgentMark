using System.Threading.Channels;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.MarketData;

/// <summary>
/// Backpressure-safe Channel&lt;Tick&gt; pipeline that consumes live ticks, updates candle aggregation,
/// notifies tick listeners (Redis LTP / position monitor), and emits closed candles.
/// </summary>
public sealed class MarketDataPipeline : BackgroundService, ITickPublisher, ICandleFeed
{
    private readonly Channel<Tick> _tickChannel;
    private readonly Channel<Candle> _closedCandleChannel;
    private readonly CandleAggregator _aggregator;
    private readonly ILogger<MarketDataPipeline> _logger;
    private readonly List<Func<Tick, CancellationToken, Task>> _tickListeners = [];

    public ChannelReader<Candle> ClosedCandles => _closedCandleChannel.Reader;

    public MarketDataPipeline(CandleAggregator aggregator, ILogger<MarketDataPipeline> logger)
    {
        _aggregator = aggregator;
        _logger = logger;

        _tickChannel = Channel.CreateBounded<Tick>(new BoundedChannelOptions(16_384)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.DropOldest
        });

        _closedCandleChannel = Channel.CreateBounded<Candle>(new BoundedChannelOptions(4_096)
        {
            SingleReader = false,
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait
        });
    }

    public void RegisterTickListener(Func<Tick, CancellationToken, Task> listener) =>
        _tickListeners.Add(listener);

    public ValueTask PublishAsync(Tick tick, CancellationToken ct = default) =>
        _tickChannel.Writer.WriteAsync(tick, ct);

    public IReadOnlyList<Candle> GetHistory(string securityId, CandleTimeframe timeframe) =>
        _aggregator.GetHistory(securityId, timeframe);

    public decimal GetSessionVwap(string securityId) =>
        _aggregator.GetSessionVwap(securityId);

    public void WarmUp(string securityId, IEnumerable<Candle> historicalFiveMinuteCandles) =>
        _aggregator.WarmUpFiveMinuteCandles(securityId, historicalFiveMinuteCandles);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("MarketDataPipeline started");
        await foreach (var tick in _tickChannel.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                var closed = _aggregator.OnTick(tick);
                foreach (var candle in closed)
                {
                    await _closedCandleChannel.Writer.WriteAsync(candle, stoppingToken);
                }

                for (var i = 0; i < _tickListeners.Count; i++)
                {
                    await _tickListeners[i](tick, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing tick for securityId={SecurityId}", tick.SecurityId);
            }
        }
    }
}
