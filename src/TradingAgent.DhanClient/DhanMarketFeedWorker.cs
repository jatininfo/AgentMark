using System.Buffers;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;

namespace TradingAgent.DhanClient;

public sealed class DhanMarketFeedWorker : BackgroundService, IMarketFeedSubscriptionManager
{
    private const int MaxInstrumentsPerSubscribePacket = 100;
    private static readonly int[] BackoffSeconds = [1, 2, 4, 8, 16, 30];

    private readonly DhanOptions _options;
    private readonly ITickPublisher _tickPublisher;
    private readonly ILogger<DhanMarketFeedWorker> _logger;
    private readonly ConcurrentDictionary<string, (DhanExchangeSegment Segment, string SecurityId, int RequestCode)> _subscriptions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private ClientWebSocket? _socket;
    public bool IsConnected { get; private set; }
    public DateTime? LastTickAtUtc { get; private set; }

    public DhanMarketFeedWorker(
        IOptions<DhanOptions> options,
        ITickPublisher tickPublisher,
        ILogger<DhanMarketFeedWorker> logger)
    {
        _options = options.Value;
        _tickPublisher = tickPublisher;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_options.AccessToken) || string.IsNullOrWhiteSpace(_options.ClientId))
        {
            _logger.LogWarning("Dhan credentials missing; DhanMarketFeedWorker running in idle mode until configured.");
            await Task.Delay(Timeout.Infinite, stoppingToken);
            return;
        }

        var attempt = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunConnectionLoopAsync(stoppingToken);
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
                _logger.LogWarning(ex, "Dhan market feed disconnected; reconnecting in {DelaySeconds}s (attempt {Attempt})", delay, attempt);
                await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            }
        }
    }

    private async Task RunConnectionLoopAsync(CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
        _socket = socket;

        var wsUri = BuildFeedUri();
        _logger.LogInformation("Connecting to DhanHQ Market Feed WebSocket");
        await socket.ConnectAsync(wsUri, ct);
        IsConnected = true;
        LastTickAtUtc = DateTime.UtcNow;

        await ResubscribeAllAsync(ct);

        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var messageBuffer = new MemoryStream(1024);
        try
        {
            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                watchdogCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(15, _options.WsHeartbeatWatchdogSeconds * 2)));

                messageBuffer.SetLength(0);
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), watchdogCts.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _logger.LogWarning("Dhan market feed closed by server: {Status} {Desc}", socket.CloseStatus, socket.CloseStatusDescription);
                        return;
                    }
                    messageBuffer.Write(buffer, 0, result.Count);
                } while (!result.EndOfMessage);

                if (result.MessageType != WebSocketMessageType.Binary) continue;

                LastTickAtUtc = DateTime.UtcNow;
                var packets = DecodeMessageBuffer(messageBuffer);
                foreach (var pkt in packets)
                {
                    if (pkt.DisconnectCode.HasValue)
                    {
                        _logger.LogError("Dhan feed sent disconnect packet code={Code}", pkt.DisconnectCode.Value);
                        return;
                    }
                    if (pkt.Tick is not null)
                    {
                        await _tickPublisher.PublishAsync(pkt.Tick, ct);
                    }
                }
            }
        }
        finally
        {
            IsConnected = false;
            _socket = null;
            ArrayPool<byte>.Shared.Return(buffer);
            await messageBuffer.DisposeAsync();
        }
    }

    public async Task SubscribeAsync(
        IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)> instruments,
        int requestCode = 21,
        CancellationToken ct = default)
    {
        if (instruments.Count == 0) return;

        foreach (var (seg, secId) in instruments)
        {
            _subscriptions[SubscriptionKey(seg, secId)] = (seg, secId, requestCode);
        }

        if (_socket is { State: WebSocketState.Open })
        {
            await SendSubscriptionBatchesAsync(_socket, instruments.Select(x => (x.Segment, x.SecurityId, requestCode)).ToList(), ct);
        }
    }

    public async Task UnsubscribeAsync(
        IReadOnlyCollection<(DhanExchangeSegment Segment, string SecurityId)> instruments,
        CancellationToken ct = default)
    {
        if (instruments.Count == 0) return;

        foreach (var (seg, secId) in instruments)
        {
            _subscriptions.TryRemove(SubscriptionKey(seg, secId), out _);
        }

        if (_socket is { State: WebSocketState.Open })
        {
            // RequestCode 22 unsubscribes Full packets; use 16 for Ticker, 18 for Quote
            await SendSubscriptionBatchesAsync(_socket, instruments.Select(x => (x.Segment, x.SecurityId, 22)).ToList(), ct);
        }
    }

    private async Task ResubscribeAllAsync(CancellationToken ct)
    {
        if (_socket is not { State: WebSocketState.Open } || _subscriptions.IsEmpty) return;

        var grouped = _subscriptions.Values.GroupBy(s => s.RequestCode);
        foreach (var group in grouped)
        {
            await SendSubscriptionBatchesAsync(_socket, group.ToList(), ct);
        }
        _logger.LogInformation("Re-subscribed to {Count} Dhan market feed instruments", _subscriptions.Count);
    }

    private async Task SendSubscriptionBatchesAsync(
        ClientWebSocket socket,
        IReadOnlyList<(DhanExchangeSegment Segment, string SecurityId, int RequestCode)> items,
        CancellationToken ct)
    {
        await _sendLock.WaitAsync(ct);
        try
        {
            foreach (var group in items.GroupBy(i => i.RequestCode))
            {
                foreach (var chunk in group.Chunk(MaxInstrumentsPerSubscribePacket))
                {
                    var payload = new
                    {
                        RequestCode = group.Key,
                        InstrumentCount = chunk.Length,
                        InstrumentList = chunk.Select(c => new
                        {
                            ExchangeSegment = c.Segment.ToApiString(),
                            SecurityId = c.SecurityId
                        }).ToArray()
                    };
                    var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
                    await socket.SendAsync(jsonBytes, WebSocketMessageType.Text, endOfMessage: true, ct);
                }
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    private Uri BuildFeedUri()
    {
        var baseUrl = _options.MarketFeedWsUrl.TrimEnd('/');
        var query = $"version=2&token={Uri.EscapeDataString(_options.AccessToken)}&clientId={Uri.EscapeDataString(_options.ClientId)}&authType=2";
        return new Uri($"{baseUrl}?{query}");
    }

    private static List<DecodedFeedPacket> DecodeMessageBuffer(MemoryStream messageBuffer) =>
        DhanBinaryPacketDecoder.DecodeFrame(messageBuffer.GetBuffer().AsSpan(0, (int)messageBuffer.Length));

    private static string SubscriptionKey(DhanExchangeSegment segment, string securityId) => $"{(byte)segment}:{securityId}";
}
