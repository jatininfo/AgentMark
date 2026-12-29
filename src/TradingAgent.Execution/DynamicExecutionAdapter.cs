using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Execution;

/// <summary>
/// Runtime-switching execution adapter ensuring PAPER mode ALWAYS routes to PaperExecutionAdapter
/// (zero broker orders ever leave the process) and LIVE mode routes to DhanLiveExecutionAdapter.
/// </summary>
public sealed class DynamicExecutionAdapter : IExecutionAdapter
{
    private readonly IExecutionSettingsService _settings;
    private readonly PaperExecutionAdapter _paper;
    private readonly DhanLiveExecutionAdapter _live;

    public ExecutionMode Mode => _settings.Current.ExecutionMode;

    public DynamicExecutionAdapter(
        IExecutionSettingsService settings,
        PaperExecutionAdapter paper,
        DhanLiveExecutionAdapter live)
    {
        _settings = settings;
        _paper = paper;
        _live = live;
    }

    private IExecutionAdapter Active => Mode == ExecutionMode.Live ? _live : _paper;

    public Task<OrderResult> PlaceOrderAsync(OrderRequest request, CancellationToken ct = default) =>
        Active.PlaceOrderAsync(request, ct);

    public Task<OrderResult> ModifyOrderAsync(
        string brokerOrderId,
        OrderType orderType,
        int quantity,
        decimal price,
        decimal triggerPrice,
        CancellationToken ct = default) =>
        brokerOrderId.StartsWith("PAPER-", StringComparison.OrdinalIgnoreCase)
            ? _paper.ModifyOrderAsync(brokerOrderId, orderType, quantity, price, triggerPrice, ct)
            : Active.ModifyOrderAsync(brokerOrderId, orderType, quantity, price, triggerPrice, ct);

    public Task<bool> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default) =>
        brokerOrderId.StartsWith("PAPER-", StringComparison.OrdinalIgnoreCase)
            ? _paper.CancelOrderAsync(brokerOrderId, ct)
            : Active.CancelOrderAsync(brokerOrderId, ct);

    public Task<OrderResult?> ReconcileOrderAsync(string correlationId, CancellationToken ct = default) =>
        Active.ReconcileOrderAsync(correlationId, ct);
}
