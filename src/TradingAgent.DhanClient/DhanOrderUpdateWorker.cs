using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.DhanClient;

public sealed class DhanOrderUpdateWorker : BackgroundService
{
    private static readonly int[] BackoffSeconds = [1, 2, 4, 8, 16, 30];

    private readonly DhanOptions _options;
    private readonly IPositionMonitor _positionMonitor;
    private readonly IClock _clock;
    private readonly ILogger<DhanOrderUpdateWorker> _logger;

    public bool IsConnected { get; private set; }

    public DhanOrderUpdateWorker(
        IOptions<DhanOptions> options,
        IPositionMonitor positionMonitor,
        IClock clock,
        ILogger<DhanOrderUpdateWorker> logger)
    {
        _options = options.Value;
        _positionMonitor = positionMonitor;
        _clock = clock;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_options.AccessToken) || string.IsNullOrWhiteSpace(_options.ClientId))
        {
            _logger.LogWarning("Dhan credentials missing; DhanOrderUpdateWorker running in idle mode.");
            await Task.Delay(Timeout.Infinite, stoppingToken);
            return;
        }

        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunLoopAsync(stoppingToken);
                attempt = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                IsConnected = false;
                var delay = BackoffSeconds[Math.Min(attempt, BackoffSeconds.Length - 1)];
                attempt++;
                _logger.LogWarning(ex, "Dhan order update stream disconnected; reconnecting in {Delay}s", delay);
                await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            }
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(15);

        await socket.ConnectAsync(new Uri(_options.OrderUpdateWsUrl), ct);

        var authPayload = new
        {
            LoginReq = new
            {
                MsgCode = 42,
                ClientId = _options.ClientId,
                Token = _options.AccessToken
            },
            UserType = "SELF"
        };
        var authBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(authPayload));
        await socket.SendAsync(authBytes, WebSocketMessageType.Text, endOfMessage: true, ct);

        IsConnected = true;
        _logger.LogInformation("Connected to DhanHQ Order Update WebSocket");

        var buffer = new byte[16 * 1024];
        var sb = new StringBuilder();
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                sb.Clear();
                WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer, ct);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    sb.Append(Encoding.UTF8.GetString(buffer, 0, result.Count));
                } while (!result.EndOfMessage);

                var update = ParseOrderUpdateJson(sb.ToString(), _clock.UtcNow);
                if (update is not null)
                {
                    await _positionMonitor.OnOrderUpdateAsync(update, ct);
                }
            }
        }
        finally
        {
            IsConnected = false;
        }
    }

    public static OrderUpdateEvent? ParseOrderUpdateJson(string json, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var data = root.TryGetProperty("Data", out var d) ? d : root;

            if (!data.TryGetProperty("orderNo", out var orderNoProp) && !data.TryGetProperty("orderId", out orderNoProp))
            {
                return null;
            }

            var orderId = orderNoProp.GetString() ?? orderNoProp.GetRawText();
            var correlationId = data.TryGetProperty("correlationId", out var c) ? c.GetString() : null;
            var securityId = data.TryGetProperty("securityId", out var s) ? (s.ValueKind == JsonValueKind.String ? s.GetString() : s.GetRawText()) ?? string.Empty : string.Empty;
            var txn = data.TryGetProperty("txnType", out var t) ? t.GetString() : data.TryGetProperty("transactionType", out var t2) ? t2.GetString() : "B";
            var side = txn is not null && (txn.Equals("S", StringComparison.OrdinalIgnoreCase) || txn.Equals("SELL", StringComparison.OrdinalIgnoreCase))
                ? OrderSide.Sell
                : OrderSide.Buy;

            var statusRaw = data.TryGetProperty("status", out var st) ? st.GetString() : data.TryGetProperty("orderStatus", out var st2) ? st2.GetString() : null;
            var avgPrice = data.TryGetProperty("avgTradedPrice", out var ap) && ap.TryGetDecimal(out var apv) ? apv : 0m;
            var filledQty = data.TryGetProperty("filledQty", out var fq) && fq.TryGetInt32(out var fqv) ? fqv : 0;
            var remainingQty = data.TryGetProperty("remainingQuantity", out var rq) && rq.TryGetInt32(out var rqv) ? rqv : 0;
            var reason = data.TryGetProperty("omsErrorDescription", out var r) ? r.GetString() : null;

            return new OrderUpdateEvent(
                orderId,
                string.IsNullOrWhiteSpace(correlationId) ? null : correlationId,
                securityId,
                side,
                DhanRestClient.ParseOrderStatus(statusRaw),
                avgPrice,
                filledQty,
                remainingQty,
                string.IsNullOrWhiteSpace(reason) ? null : reason,
                utcNow);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
