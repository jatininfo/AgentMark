using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Execution;

/// <summary>
/// Live DhanHQ v2 execution adapter. Never blindly retries POST /v2/orders;
/// on ambiguous failures reconciles via GET /v2/orders/external/{correlationId}.
/// </summary>
public sealed class DhanLiveExecutionAdapter : IExecutionAdapter
{
    private readonly IDhanRestClient _dhanRestClient;
    private readonly ILogger<DhanLiveExecutionAdapter> _logger;

    public ExecutionMode Mode => ExecutionMode.Live;

    public DhanLiveExecutionAdapter(IDhanRestClient dhanRestClient, ILogger<DhanLiveExecutionAdapter> logger)
    {
        _dhanRestClient = dhanRestClient;
        _logger = logger;
    }

    public async Task<OrderResult> PlaceOrderAsync(OrderRequest request, CancellationToken ct = default)
    {
        var result = await _dhanRestClient.PlaceOrderAsync(request, ct);
        if (result.RequiresReconciliation)
        {
            _logger.LogWarning("Reconciling ambiguous Dhan order placement for correlationId={CorrelationId}", request.CorrelationId);
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
            var reconciled = await _dhanRestClient.GetOrderByCorrelationIdAsync(request.CorrelationId, ct);
            if (reconciled is not null)
            {
                return reconciled;
            }
        }
        return result;
    }

    public Task<OrderResult> ModifyOrderAsync(
        string brokerOrderId,
        OrderType orderType,
        int quantity,
        decimal price,
        decimal triggerPrice,
        CancellationToken ct = default) =>
        _dhanRestClient.ModifyOrderAsync(brokerOrderId, orderType, quantity, price, triggerPrice, "DAY", ct);

    public Task<bool> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default) =>
        _dhanRestClient.CancelOrderAsync(brokerOrderId, ct);

    public Task<OrderResult?> ReconcileOrderAsync(string correlationId, CancellationToken ct = default) =>
        _dhanRestClient.GetOrderByCorrelationIdAsync(correlationId, ct);
}
