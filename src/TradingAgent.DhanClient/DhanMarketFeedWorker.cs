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
using TradingAgent.Domain.Time;

namespace TradingAgent.DhanClient;

public enum DisconnectAction
{
    RetryWithBackoff = 0,
    LongBackoff = 1,
    StopReconnecting = 2
}

public sealed class DhanMarketFeedWorker : BackgroundService, IMarketFeedSubscriptionManager
{
    private const int MaxInstrumentsPerSubscribePacket = 100;
    private static readonly int[] BackoffSeconds = [1, 2, 4, 8, 16, 30];
    private static readonly TimeSpan ConnectionLimitBackoff = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan HealthySessionThreshold = TimeSpan.FromSeconds(60);

    private readonly DhanOptions _options;
    private readonly ITickPublisher _tickPublisher;
    private readonly ILogger<DhanMarketFeedWorker> _logger;
    private readonly ConcurrentDictionary<string, (DhanExchangeSegment Segment, string SecurityId, int RequestCode)> _subscriptions = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    private ClientWebSocket? _socket;
    public bool IsConnected { get; private set; }
    public DateTime? LastTickAtUtc { get; private set; }
    public short? LastDisconnectCode { get; private set; }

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
                // Fatal auth/subscription error on these exact credentials — wait until user updates them in UI.
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
                continue;
            }
            failedCredentialSig = null;

            var sessionStartUtc = DateTime.UtcNow;
            short? disconnectCode = null;
            try
            {
                disconnectCode = await RunConnectionLoopAsync(stoppingToken);
                if (disconnectCode.HasValue)
                {
                    LastDisconnectCode = disconnectCode.Value;
                    var (action, reason) = ClassifyDisconnectCode(disconnectCode.Value);
                    if (action == DisconnectAction.StopReconnecting)
                    {
                        failedCredentialSig = currentCredSig;
                        _logger.LogCritical(
                            "Dhan market feed fatal disconnect code={Code} ({Reason}). Paused reconnect until credentials are updated.",
                            disconnectCode.Value, reason);
                        continue;
                    }

                    if (action == DisconnectAction.LongBackoff)
                    {
                        attempt++;
                        _logger.LogWarning(
                            "Dhan market feed disconnect code={Code} ({Reason}); backing off {DelaySeconds}s before reconnect.",
                            disconnectCode.Value, reason, (int)ConnectionLimitBackoff.TotalSeconds);
                        await Task.Delay(ConnectionLimitBackoff, stoppingToken);
                        continue;
                    }

                    attempt++;
                    var dcDelay = BackoffSeconds[Math.Min(attempt - 1, BackoffSeconds.Length - 1)];
                    _logger.LogWarning(
                        "Dhan market feed disconnect code={Code} ({Reason}); reconnecting in {DelaySeconds}s (attempt {Attempt}).",
                        disconnectCode.Value, reason, dcDelay, attempt);
                    await Task.Delay(TimeSpan.FromSeconds(dcDelay), stoppingToken);
                    continue;
                }

                // Reset backoff only when the session stayed healthy for at least 60 seconds.
                if (DateTime.UtcNow - sessionStartUtc >= HealthySessionThreshold)
                {
                    attempt = 0;
                }
                else
                {
                    attempt++;
                }

                var delay = BackoffSeconds[Math.Min(Math.Max(0, attempt - 1), BackoffSeconds.Length - 1)];
                _logger.LogWarning("Dhan market feed closed; reconnecting in {DelaySeconds}s (attempt {Attempt}).", delay, attempt);
                await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (WebSocketException ex)
            {
                IsConnected = false;
                if (DateTime.UtcNow - sessionStartUtc >= HealthySessionThreshold)
                {
                    attempt = 0;
                }
                attempt++;
                var delay = BackoffSeconds[Math.Min(attempt - 1, BackoffSeconds.Length - 1)];
                _logger.LogWarning(ex, "Dhan market feed WebSocket error (WebSocketErrorCode={WsError}); reconnecting in {DelaySeconds}s (attempt {Attempt})",
                    ex.WebSocketErrorCode, delay, attempt);
                await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            }
            catch (Exception ex)
            {
                IsConnected = false;
                attempt++;
                var delay = BackoffSeconds[Math.Min(attempt - 1, BackoffSeconds.Length - 1)];
                _logger.LogWarning(ex, "Dhan market feed disconnected; reconnecting in {DelaySeconds}s (attempt {Attempt})", delay, attempt);
                await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            }
        }
    }

    private async Task<short?> RunConnectionLoopAsync(CancellationToken ct)
    {
        using var socket = new ClientWebSocket();
        socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(10);
        _socket = socket;

        var wsUri = BuildFeedUri();
        _logger.LogInformation("Connecting to DhanHQ Market Feed WebSocket");
        await socket.ConnectAsync(wsUri, ct);
        IsConnected = true;
        LastTickAtUtc = DateTime.UtcNow;
        _logger.LogInformation("Connected to DhanHQ Market Feed WebSocket");

        await ResubscribeAllAsync(ct);

        var staleTimeout = TimeSpan.FromSeconds(Math.Max(30, _options.WsHeartbeatWatchdogSeconds * 2));
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        var messageBuffer = new MemoryStream(1024);
        using var watchdogCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var watchdogTimer = new PeriodicTimer(TimeSpan.FromSeconds(10));

        // Only force a reconnect for tick silence during live NSE market hours when subscribed.
        // ClientWebSocket replies to server Ping frames internally without returning from ReceiveAsync,
        // so an unconditional ReceiveAsync timeout causes spurious disconnect loops on weekends/off-hours.
        var watchdogTask = MonitorStaleTicksAsync(watchdogTimer, staleTimeout, watchdogCts);

        try
        {
            while (socket.State == WebSocketState.Open && !watchdogCts.Token.IsCancellationRequested)
            {
                messageBuffer.SetLength(0);
                ValueWebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(buffer.AsMemory(), watchdogCts.Token);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        _logger.LogWarning("Dhan market feed closed by server: {Status} {Desc}", socket.CloseStatus, socket.CloseStatusDescription);
                        return null;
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
                        return pkt.DisconnectCode.Value;
                    }
                    if (pkt.Tick is not null)
                    {
                        await _tickPublisher.PublishAsync(pkt.Tick, ct);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && watchdogCts.IsCancellationRequested)
        {
            _logger.LogWarning("Dhan market feed stale during live market hours (no binary ticks for >{TimeoutSeconds}s); triggering reconnect.",
                (int)staleTimeout.TotalSeconds);
            return null;
        }
        finally
        {
            IsConnected = false;
            _socket = null;
            await watchdogCts.CancelAsync();
            try
            {
                await watchdogTask;
            }
            catch (OperationCanceledException)
            {
            }
            ArrayPool<byte>.Shared.Return(buffer);
            await messageBuffer.DisposeAsync();
        }

        return null;
    }

    private async Task MonitorStaleTicksAsync(PeriodicTimer timer, TimeSpan staleTimeout, CancellationTokenSource watchdogCts)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(watchdogCts.Token))
            {
                var nowUtc = DateTime.UtcNow;
                if (ShouldEnforceTickWatchdog(nowUtc, _subscriptions.Count, LastTickAtUtc, staleTimeout))
                {
                    await watchdogCts.CancelAsync();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public static bool ShouldEnforceTickWatchdog(
        DateTime utcNow,
        int subscriptionCount,
        DateTime? lastTickAtUtc,
        TimeSpan staleTimeout)
    {
        if (subscriptionCount <= 0 || !lastTickAtUtc.HasValue) return false;

        var ist = IstTime.ToIst(utcNow);
        if (ist.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return false;

        var timeIst = TimeOnly.FromDateTime(ist);
        if (timeIst < new TimeOnly(9, 15, 0) || timeIst > new TimeOnly(15, 30, 0)) return false;

        return utcNow - lastTickAtUtc.Value > staleTimeout;
    }

    public static (DisconnectAction Action, string Reason) ClassifyDisconnectCode(short code) => code switch
    {
        805 => (DisconnectAction.LongBackoff, "Maximum 5 concurrent WebSocket connections exceeded"),
        806 => (DisconnectAction.StopReconnecting, "Data APIs not subscribed on Dhan account"),
        807 => (DisconnectAction.StopReconnecting, "Access token expired"),
        808 => (DisconnectAction.StopReconnecting, "Authentication failed"),
        809 => (DisconnectAction.StopReconnecting, "Invalid access token"),
        810 => (DisconnectAction.StopReconnecting, "Invalid client ID"),
        _ => (DisconnectAction.RetryWithBackoff, $"Server disconnect code {code}")
    };

    public static int GetUnsubscribeRequestCode(int subscribeRequestCode) => subscribeRequestCode switch
    {
        15 => 16, // Ticker unsubscribe
        17 => 18, // Quote unsubscribe
        21 => 22, // Full unsubscribe
        _ => 22
    };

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

        var unsubscribeItems = new List<(DhanExchangeSegment Segment, string SecurityId, int RequestCode)>(instruments.Count);
        foreach (var (seg, secId) in instruments)
        {
            var code = _subscriptions.TryRemove(SubscriptionKey(seg, secId), out var existing)
                ? GetUnsubscribeRequestCode(existing.RequestCode)
                : 22;
            unsubscribeItems.Add((seg, secId, code));
        }

        if (_socket is { State: WebSocketState.Open })
        {
            await SendSubscriptionBatchesAsync(_socket, unsubscribeItems, ct);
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
