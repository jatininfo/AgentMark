using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;

namespace TradingAgent.Execution;

public sealed class KillSwitchService : IKillSwitchService
{
    private readonly IRedisStateService _redis;
    private readonly IPositionMonitor _positionMonitor;
    private readonly IDhanRestClient _dhanRestClient;
    private readonly IExecutionAdapter _executionAdapter;
    private readonly ITelegramHitlService _telegram;
    private readonly ILogger<KillSwitchService> _logger;

    public KillSwitchService(
        IRedisStateService redis,
        IPositionMonitor positionMonitor,
        IDhanRestClient dhanRestClient,
        IExecutionAdapter executionAdapter,
        ITelegramHitlService telegram,
        ILogger<KillSwitchService> logger)
    {
        _redis = redis;
        _positionMonitor = positionMonitor;
        _dhanRestClient = dhanRestClient;
        _executionAdapter = executionAdapter;
        _telegram = telegram;
        _logger = logger;
    }

    public async Task ExecuteKillSwitchAsync(string reason, CancellationToken ct = default)
    {
        _logger.LogCritical("KILL SWITCH TRIGGERED: {Reason}", reason);
        await _redis.SetSystemHaltedAsync(true, reason, ct);

        // Cancel pending broker orders in LIVE mode.
        var cancelledCount = 0;
        if (_executionAdapter.Mode == ExecutionMode.Live)
        {
            try
            {
                var book = await _dhanRestClient.GetOrderBookAsync(ct);
                foreach (var order in book.Where(o => o.Status is BrokerOrderStatus.Pending or BrokerOrderStatus.Transit or BrokerOrderStatus.PartTraded))
                {
                    if (await _executionAdapter.CancelOrderAsync(order.BrokerOrderId, ct))
                    {
                        cancelledCount++;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error cancelling pending orders during kill switch");
            }
        }

        var openCount = _positionMonitor.OpenPositions.Count;
        await _positionMonitor.SquareOffAllAsync(ExitReason.ManualKillSwitch, ct);

        await _telegram.SendAlertAsync(
            $"🚨 KILL SWITCH EXECUTED\nReason: {reason}\nSystem Halted: TRUE\nPending orders cancelled: {cancelledCount}\nOpen positions squared off: {openCount}",
            ct);
    }

    public async Task ResumeAsync(CancellationToken ct = default)
    {
        await _redis.SetSystemHaltedAsync(false, null, ct);
        await _telegram.SendAlertAsync("▶️ System resumed (`system:halted = false`).", ct);
    }
}
