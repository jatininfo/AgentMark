using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Execution;

/// <summary>
/// Simulated execution adapter for PAPER mode. Uses live Redis LTP ticks for realistic fills
/// without ever dispatching real orders to DhanHQ.
/// </summary>
public sealed class PaperExecutionAdapter : IExecutionAdapter
{
    private readonly IRedisStateService _redis;
    private readonly ILogger<PaperExecutionAdapter> _logger;
    private readonly ConcurrentDictionary<string, OrderResult> _ordersByCorrelation = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, OrderRequest> _openOrders = new(StringComparer.Ordinal);

    public ExecutionMode Mode => ExecutionMode.Paper;

    public PaperExecutionAdapter(IRedisStateService redis, ILogger<PaperExecutionAdapter> logger)
    {
        _redis = redis;
        _logger = logger;
    }

    public async Task<OrderResult> PlaceOrderAsync(OrderRequest request, CancellationToken ct = default)
    {
        var brokerOrderId = $"PAPER-{Guid.NewGuid().ToString("N")[..10].ToUpperInvariant()}";

        // Stop-loss orders rest open until triggered by AdaptivePositionMonitor.
        if (request.OrderType is OrderType.StopLoss or OrderType.StopLossMarket)
        {
            _openOrders[brokerOrderId] = request;
            var pending = new OrderResult(true, request.CorrelationId, brokerOrderId, BrokerOrderStatus.Pending, null, 0);
            _ordersByCorrelation[request.CorrelationId] = pending;
            _logger.LogInformation("[PAPER] Placed resting SL order {OrderId}: {Side} {Qty} {Symbol} @ trigger ₹{Trigger:0.00}",
                brokerOrderId, request.Side, request.Quantity, request.TradingSymbol, request.TriggerPrice);
            return pending;
        }

        var liveLtp = await _redis.GetLtpAsync(request.SecurityId, ct);
        var fillPrice = liveLtp is > 0m ? liveLtp.Value : (request.Price > 0m ? request.Price : 0m);
        var result = new OrderResult(true, request.CorrelationId, brokerOrderId, BrokerOrderStatus.Traded, fillPrice, request.Quantity);
        _ordersByCorrelation[request.CorrelationId] = result;

        _logger.LogInformation("[PAPER] Filled {OrderId}: {Side} {Qty} {Symbol} @ ₹{Price:0.00}",
            brokerOrderId, request.Side, request.Quantity, request.TradingSymbol, fillPrice);

        return result;
    }

    public Task<OrderResult> ModifyOrderAsync(
        string brokerOrderId,
        OrderType orderType,
        int quantity,
        decimal price,
        decimal triggerPrice,
        CancellationToken ct = default)
    {
        if (_openOrders.TryGetValue(brokerOrderId, out var existing))
        {
            _openOrders[brokerOrderId] = existing with
            {
                OrderType = orderType,
                Quantity = quantity,
                Price = price,
                TriggerPrice = triggerPrice
            };
        }

        _logger.LogInformation("[PAPER] Modified order {OrderId}: Qty={Qty}, Trigger=₹{Trigger:0.00}, Price=₹{Price:0.00}",
            brokerOrderId, quantity, triggerPrice, price);

        return Task.FromResult(new OrderResult(true, brokerOrderId, brokerOrderId, BrokerOrderStatus.Pending, null, 0));
    }

    public Task<bool> CancelOrderAsync(string brokerOrderId, CancellationToken ct = default)
    {
        var removed = _openOrders.TryRemove(brokerOrderId, out _);
        _logger.LogInformation("[PAPER] Cancelled order {OrderId} (existed={Existed})", brokerOrderId, removed);
        return Task.FromResult(true);
    }

    public Task<OrderResult?> ReconcileOrderAsync(string correlationId, CancellationToken ct = default)
    {
        _ordersByCorrelation.TryGetValue(correlationId, out var result);
        return Task.FromResult(result);
    }
}
