using System.Globalization;
using StackExchange.Redis;
using TradingAgent.Domain.Interfaces;

namespace TradingAgent.Infrastructure.Redis;

/// <summary>
/// Implements the exact Redis key schema from spec §6.3:
/// lock:proposal:{proposalId}, cooldown:{underlying}, ltp:{securityId},
/// risk:daily_pnl:{yyyyMMdd}, risk:daily_losses:{yyyyMMdd}, system:halted.
/// </summary>
public sealed class RedisStateService : IRedisStateService
{
    private const string SystemHaltedKey = "system:halted";
    private const string SystemHaltedReasonKey = "system:halted_reason";

    private readonly IConnectionMultiplexer _redis;

    public RedisStateService(IConnectionMultiplexer redis)
    {
        _redis = redis;
    }

    private IDatabase Db => _redis.GetDatabase();

    public Task<bool> TryAcquireProposalLockAsync(Guid proposalId, TimeSpan ttl, CancellationToken ct = default) =>
        Db.StringSetAsync($"lock:proposal:{proposalId}", "1", ttl, When.NotExists);

    public Task ReleaseProposalLockAsync(Guid proposalId, CancellationToken ct = default) =>
        Db.KeyDeleteAsync($"lock:proposal:{proposalId}");

    public Task SetCooldownAsync(string underlying, TimeSpan duration, CancellationToken ct = default) =>
        Db.StringSetAsync($"cooldown:{underlying.ToUpperInvariant()}", "1", duration);

    public Task<bool> IsInCooldownAsync(string underlying, CancellationToken ct = default) =>
        Db.KeyExistsAsync($"cooldown:{underlying.ToUpperInvariant()}");

    public Task SetLtpAsync(string securityId, decimal ltp, CancellationToken ct = default) =>
        Db.StringSetAsync($"ltp:{securityId}", ltp.ToString(CultureInfo.InvariantCulture), TimeSpan.FromMinutes(15));

    public async Task<decimal?> GetLtpAsync(string securityId, CancellationToken ct = default)
    {
        var value = await Db.StringGetAsync($"ltp:{securityId}");
        if (!value.HasValue) return null;
        return decimal.TryParse(value.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    public async Task<decimal> AddDailyPnlAsync(DateOnly dateIst, decimal deltaInr, CancellationToken ct = default)
    {
        var key = $"risk:daily_pnl:{dateIst:yyyyMMdd}";
        var newVal = await Db.StringIncrementAsync(key, (double)deltaInr);
        await Db.KeyExpireAsync(key, TimeSpan.FromDays(7));
        return Math.Round((decimal)newVal, 2);
    }

    public async Task<decimal> GetDailyPnlAsync(DateOnly dateIst, CancellationToken ct = default)
    {
        var val = await Db.StringGetAsync($"risk:daily_pnl:{dateIst:yyyyMMdd}");
        return val.HasValue && decimal.TryParse(val.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0m;
    }

    public async Task<int> IncrementConsecutiveLossesAsync(DateOnly dateIst, CancellationToken ct = default)
    {
        var key = $"risk:daily_losses:{dateIst:yyyyMMdd}";
        var newVal = await Db.StringIncrementAsync(key, 1);
        await Db.KeyExpireAsync(key, TimeSpan.FromDays(7));
        return (int)newVal;
    }

    public Task ResetConsecutiveLossesAsync(DateOnly dateIst, CancellationToken ct = default) =>
        Db.StringSetAsync($"risk:daily_losses:{dateIst:yyyyMMdd}", "0", TimeSpan.FromDays(7));

    public async Task<int> GetConsecutiveLossesAsync(DateOnly dateIst, CancellationToken ct = default)
    {
        var val = await Db.StringGetAsync($"risk:daily_losses:{dateIst:yyyyMMdd}");
        return val.HasValue && int.TryParse(val.ToString(), out var parsed) ? parsed : 0;
    }

    public async Task SetSystemHaltedAsync(bool halted, string? reason = null, CancellationToken ct = default)
    {
        await Db.StringSetAsync(SystemHaltedKey, halted ? "true" : "false");
        if (halted && !string.IsNullOrWhiteSpace(reason))
        {
            await Db.StringSetAsync(SystemHaltedReasonKey, reason);
        }
        else if (!halted)
        {
            await Db.KeyDeleteAsync(SystemHaltedReasonKey);
        }
    }

    public async Task<(bool Halted, string? Reason)> GetSystemHaltedAsync(CancellationToken ct = default)
    {
        var flag = await Db.StringGetAsync(SystemHaltedKey);
        var halted = flag.HasValue && flag.ToString().Equals("true", StringComparison.OrdinalIgnoreCase);
        if (!halted) return (false, null);

        var reason = await Db.StringGetAsync(SystemHaltedReasonKey);
        return (true, reason.HasValue ? reason.ToString() : null);
    }
}
