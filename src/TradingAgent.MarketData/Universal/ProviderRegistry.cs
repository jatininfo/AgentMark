using System.Collections.Concurrent;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.MarketData.Universal;

/// <summary>
/// Centralized registry of configured market data, derivatives, news, macro, and fundamentals providers
/// with live health tracking, priority ordering, and secret-free inspection.
/// </summary>
public sealed class ProviderRegistry : IProviderRegistry
{
    private sealed class MutableState
    {
        public required ProviderRegistryEntry Entry { get; set; }
        public Func<CancellationToken, Task<(bool Healthy, string Detail)>>? HealthProbe { get; init; }
    }

    private readonly ConcurrentDictionary<string, MutableState> _providers = new(StringComparer.OrdinalIgnoreCase);
    private readonly IClock _clock;

    public ProviderRegistry(IClock clock)
    {
        _clock = clock;
    }

    public void Register(
        string providerId,
        string providerName,
        string providerType,
        int priority,
        bool isPrimary,
        IReadOnlyList<string> supportedDatasets,
        int rateLimitPerSecond,
        string secretReference,
        bool isConfigured,
        Func<CancellationToken, Task<(bool Healthy, string Detail)>>? healthProbe = null)
    {
        var entry = new ProviderRegistryEntry(
            providerId,
            providerName,
            providerType,
            Enabled: isConfigured,
            Priority: priority,
            IsPrimary: isPrimary,
            SupportedDatasets: supportedDatasets,
            RateLimitPerSecond: rateLimitPerSecond,
            HealthStatus: isConfigured ? "UNKNOWN" : "UNCONFIGURED",
            LastSuccessUtc: null,
            LastError: isConfigured ? null : "Credentials/API key not configured in environment.",
            LastCheckedUtc: null,
            SecretReference: secretReference,
            IsConfigured: isConfigured);

        _providers[providerId] = new MutableState { Entry = entry, HealthProbe = healthProbe };
    }

    public IReadOnlyList<ProviderRegistryEntry> GetAllProviders() =>
        _providers.Values.Select(v => v.Entry).OrderBy(e => e.ProviderType).ThenBy(e => e.Priority).ToList();

    public async Task<IReadOnlyList<ProviderRegistryEntry>> RefreshHealthAsync(CancellationToken ct = default)
    {
        var tasks = _providers.Keys.Select(id => TestProviderAsync(id, ct)).ToList();
        await Task.WhenAll(tasks);
        return GetAllProviders();
    }

    public async Task<ProviderRegistryEntry?> TestProviderAsync(string providerId, CancellationToken ct = default)
    {
        if (!_providers.TryGetValue(providerId, out var state)) return null;
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);

        if (!state.Entry.IsConfigured)
        {
            state.Entry = state.Entry with
            {
                HealthStatus = "UNCONFIGURED",
                LastCheckedUtc = now,
                LastError = "Not configured — set provider secret/key via environment variables."
            };
            return state.Entry;
        }

        if (state.HealthProbe is null)
        {
            state.Entry = state.Entry with
            {
                HealthStatus = state.Entry.Enabled ? "HEALTHY" : "DISABLED",
                LastCheckedUtc = now
            };
            return state.Entry;
        }

        try
        {
            var (healthy, detail) = await state.HealthProbe(ct);
            state.Entry = state.Entry with
            {
                HealthStatus = healthy ? "HEALTHY" : "DEGRADED",
                LastSuccessUtc = healthy ? now : state.Entry.LastSuccessUtc,
                LastError = healthy ? null : detail,
                LastCheckedUtc = now
            };
        }
        catch (Exception ex)
        {
            state.Entry = state.Entry with
            {
                HealthStatus = "UNHEALTHY",
                LastError = ex.Message.Length > 200 ? ex.Message[..200] : ex.Message,
                LastCheckedUtc = now
            };
        }

        return state.Entry;
    }

    public void RecordSuccess(string providerId)
    {
        if (!_providers.TryGetValue(providerId, out var state)) return;
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        state.Entry = state.Entry with
        {
            HealthStatus = "HEALTHY",
            LastSuccessUtc = now,
            LastError = null,
            LastCheckedUtc = now
        };
    }

    public void RecordError(string providerId, string error)
    {
        if (!_providers.TryGetValue(providerId, out var state)) return;
        var now = new DateTimeOffset(_clock.UtcNow, TimeSpan.Zero);
        state.Entry = state.Entry with
        {
            HealthStatus = "DEGRADED",
            LastError = error.Length > 200 ? error[..200] : error,
            LastCheckedUtc = now
        };
    }

    public void UpsertConfiguration(string providerId, bool enabled, int priority, bool isPrimary)
    {
        if (!_providers.TryGetValue(providerId, out var state)) return;
        state.Entry = state.Entry with
        {
            Enabled = enabled,
            Priority = Math.Clamp(priority, 1, 100),
            IsPrimary = isPrimary,
            HealthStatus = !enabled ? "DISABLED" : state.Entry.HealthStatus
        };
    }
}
