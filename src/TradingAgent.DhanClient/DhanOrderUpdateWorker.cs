using System.Buffers;
using System.Buffers.Binary;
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
    private static readonly TimeSpan ConnectionLimitBackoff = TimeSpan.FromSeconds(120);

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
        var attempt = 0;
        string? failedCredentialSig = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            if (string.IsNullOrWhiteSpace(_options.AccessToken) || string.IsNullOrWhiteSpace(_options.ClientId))
            {
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                continue;
            }

            var currentCredSig = $"{_options.ClientId}|{_options.AccessToken}";
            if (failedCredentialSig is not null && string.Equals(failedCredentialSig, currentCredSig, StringComparison.Ordinal))
            {
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                continue;
            }
            failedCredentialSig = null;

            try
            {
                var disconnectCode = await RunLoopAsync(stoppingToken);
                if (disconnectCode.HasValue)
                {
                    var (action, reason) = DhanMarketFeedWorker.ClassifyDisconnectCode(disconnectCode.Value);
                    if (action == DisconnectAction.StopReconnecting)
                    {
                        failedCredentialSig = currentCredSig;
                        _logger.LogCritical(
                            "Dhan order update fatal disconnect code={Code} ({Reason}). Paused reconnect until credentials are updated.",
                            disconnectCode.Value, reason);
                        continue;
                    }

                    attempt++;
                    var dcDelay = action == DisconnectAction.LongBackoff
                        ? ConnectionLimitBackoff
                        : TimeSpan.FromSeconds(BackoffSeconds[Math.Min(attempt - 1, BackoffSeconds.Length - 1)]);
                    _logger.LogWarning(
                        "Dhan order update stream disconnect code={Code} ({Reason}); reconnecting in {DelaySeconds}s",
                        disconnectCode.Value, reason, (int)dcDelay.TotalSeconds);
                    await Task.Delay(dcDelay, stoppingToken);
                    continue;
                }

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

    private async Task<short?> RunLoopAsync(CancellationToken ct)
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

        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        using var messageBuffer = new MemoryStream(1024);
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                messageBuffer.SetLength(0);
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), ct);
                    if (result.MessageType == WebSocketMessageType.Close) return null;
                    messageBuffer.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    if (TryParseBinaryDisconnectCode(messageBuffer, out var dcCode))
                    {
                        _logger.LogError("Dhan order update stream sent binary disconnect code={Code}", dcCode);
                        return dcCode;
                    }
                    continue;
                }

                if (result.MessageType != WebSocketMessageType.Text) continue;

                var json = Encoding.UTF8.GetString(messageBuffer.GetBuffer(), 0, (int)messageBuffer.Length);
                var update = ParseOrderUpdateJson(json, _clock.UtcNow);
                if (update is not null)
                {
                    await _positionMonitor.OnOrderUpdateAsync(update, ct);
                }
            }
        }
        finally
        {
            IsConnected = false;
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return null;
    }

    private static bool TryParseBinaryDisconnectCode(MemoryStream messageBuffer, out short disconnectCode) =>
        TryParseBinaryDisconnectCode(messageBuffer.GetBuffer().AsSpan(0, (int)messageBuffer.Length), out disconnectCode);

    public static bool TryParseBinaryDisconnectCode(ReadOnlySpan<byte> frame, out short disconnectCode)
    {
        disconnectCode = 0;
        // Dhan sends binary disconnect frames starting with ResponseCode=50 ('2'):
        // 5-byte Order Update format [50, len(2), code(2)] or 10-byte Market Feed format.
        if (frame.Length < 5 || frame[0] != (byte)DhanFeedResponseCode.Disconnect)
        {
            return false;
        }

        var codeOffset = frame.Length >= DhanBinaryPacketDecoder.DisconnectPacketLength ? 8 : 3;
        disconnectCode = BinaryPrimitives.ReadInt16LittleEndian(frame.Slice(codeOffset, 2));
        return true;
    }

    public static OrderUpdateEvent? ParseOrderUpdateJson(string json, DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        json = json.Trim('\0', ' ', '\t', '\r', '\n');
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
