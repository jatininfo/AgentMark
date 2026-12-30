using Microsoft.AspNetCore.SignalR;
using TradingAgent.Domain.Universal;

namespace TradingAgent.Host.Hubs;

/// <summary>
/// SignalR Hub for real-time Universal Market Intelligence Engine updates.
/// Supports groups: MarketIndices, MarketMovers, LiveScanner, Options, Watchlists, Alerts, ProviderHealth.
/// </summary>
public sealed class MarketHub : Hub
{
    public static readonly HashSet<string> ValidGroups = new(StringComparer.OrdinalIgnoreCase)
    {
        "MarketIndices",
        "MarketMovers",
        "LiveScanner",
        "Options",
        "Watchlists",
        "Alerts",
        "ProviderHealth",
        "Positions",
        "Proposals",
        "MarketMap"
    };

    public async Task SubscribeGroup(string groupName)
    {
        if (ValidGroups.Contains(groupName))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
        }
    }

    public async Task UnsubscribeGroup(string groupName)
    {
        if (ValidGroups.Contains(groupName))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);
        }
    }

    public async Task SubscribeAll()
    {
        foreach (var g in ValidGroups)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, g);
        }
    }
}

public sealed class SignalRRealtimePublisher : IMarketRealtimePublisher
{
    private readonly IHubContext<MarketHub> _hub;
    public SignalRRealtimePublisher(IHubContext<MarketHub> hub) => _hub = hub;

    public Task PublishAsync(string group, string eventName, object payload, CancellationToken ct = default) =>
        _hub.Clients.Group(group).SendAsync(eventName, payload, ct);
}
