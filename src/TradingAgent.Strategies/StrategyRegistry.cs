using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;

namespace TradingAgent.Strategies;

public sealed class StrategyRegistry : IStrategyRegistry
{
    private sealed class StrategyRuntimeState
    {
        public bool Enabled { get; set; }
        public DateOnly SessionDateIst { get; set; }
        public int SignalsGeneratedToday { get; set; }
        public DateTime? LastEvaluatedAtUtc { get; set; }
        public DateTime? LastSignalAtUtc { get; set; }
        public string? LastOutcomeReason { get; set; }
    }

    private readonly IReadOnlyList<IStrategy> _strategies;
    private readonly ConcurrentDictionary<string, StrategyRuntimeState> _states = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<CancellationToken, Task<string?>>? _loadJsonAsync;
    private readonly Func<string, CancellationToken, Task>? _saveJsonAsync;
    private readonly ILogger<StrategyRegistry> _logger;

    public StrategyRegistry(
        IEnumerable<IStrategy> strategies,
        ILogger<StrategyRegistry> logger,
        Func<CancellationToken, Task<string?>>? loadJsonAsync = null,
        Func<string, CancellationToken, Task>? saveJsonAsync = null)
    {
        _strategies = strategies.ToList();
        _logger = logger;
        _loadJsonAsync = loadJsonAsync;
        _saveJsonAsync = saveJsonAsync;

        var todayIst = IstTime.TodayIst(DateTime.UtcNow);
        foreach (var s in _strategies)
        {
            _states[s.StrategyId] = new StrategyRuntimeState
            {
                Enabled = s.EnabledByDefault,
                SessionDateIst = todayIst
            };
        }

        if (_loadJsonAsync is not null)
        {
            try
            {
                var raw = _loadJsonAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (!string.IsNullOrWhiteSpace(raw))
                {
                    var map = JsonSerializer.Deserialize<Dictionary<string, bool>>(raw);
                    if (map is not null)
                    {
                        foreach (var kv in map)
                        {
                            if (_states.TryGetValue(kv.Key, out var st))
                            {
                                st.Enabled = kv.Value;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed loading persisted strategy toggle states; using defaults.");
            }
        }
    }

    public IReadOnlyList<StrategyDescriptor> GetStrategies() =>
        _strategies.Select(ToDescriptor).ToList();

    public StrategyDescriptor? GetStrategy(string strategyId)
    {
        var strat = _strategies.FirstOrDefault(s =>
            s.StrategyId.Equals(strategyId, StringComparison.OrdinalIgnoreCase)
            || s.Name.Equals(strategyId, StringComparison.OrdinalIgnoreCase));
        return strat is null ? null : ToDescriptor(strat);
    }

    public bool IsEnabled(string strategyId) =>
        _states.TryGetValue(strategyId, out var st) && st.Enabled;

    public StrategyDescriptor SetEnabled(string strategyId, bool enabled)
    {
        var strat = _strategies.FirstOrDefault(s =>
            s.StrategyId.Equals(strategyId, StringComparison.OrdinalIgnoreCase)
            || s.Name.Equals(strategyId, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Strategy '{strategyId}' not found.");

        var state = _states.GetOrAdd(strat.StrategyId, _ => new StrategyRuntimeState
        {
            SessionDateIst = IstTime.TodayIst(DateTime.UtcNow)
        });
        state.Enabled = enabled;

        if (_saveJsonAsync is not null)
        {
            try
            {
                var map = _states.ToDictionary(kv => kv.Key, kv => kv.Value.Enabled, StringComparer.OrdinalIgnoreCase);
                _saveJsonAsync(JsonSerializer.Serialize(map), CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed persisting strategy toggle state for {StrategyId}", strat.StrategyId);
            }
        }

        _logger.LogInformation("Strategy {StrategyId} ({DisplayName}) {State}",
            strat.StrategyId, strat.DisplayName, enabled ? "ENABLED" : "DISABLED");
        return ToDescriptor(strat);
    }

    public IReadOnlyList<IStrategy> GetEnabledStrategies() =>
        _strategies.Where(s => IsEnabled(s.StrategyId)).ToList();

    public void RecordEvaluation(string strategyId, DateTime utcNow, bool signalGenerated, string? outcomeReason = null)
    {
        if (!_states.TryGetValue(strategyId, out var state)) return;
        var todayIst = IstTime.TodayIst(utcNow);
        if (state.SessionDateIst != todayIst)
        {
            state.SessionDateIst = todayIst;
            state.SignalsGeneratedToday = 0;
        }
        state.LastEvaluatedAtUtc = utcNow;
        if (signalGenerated)
        {
            state.SignalsGeneratedToday++;
            state.LastSignalAtUtc = utcNow;
        }
        if (!string.IsNullOrWhiteSpace(outcomeReason))
        {
            state.LastOutcomeReason = outcomeReason;
        }
    }

    private StrategyDescriptor ToDescriptor(IStrategy s)
    {
        var state = _states.GetOrAdd(s.StrategyId, _ => new StrategyRuntimeState
        {
            Enabled = s.EnabledByDefault,
            SessionDateIst = IstTime.TodayIst(DateTime.UtcNow)
        });
        return new StrategyDescriptor(
            s.StrategyId,
            s.DisplayName,
            s.Category,
            s.Description,
            s.Version,
            s.Timeframe,
            state.Enabled,
            state.SignalsGeneratedToday,
            state.LastEvaluatedAtUtc,
            state.LastSignalAtUtc,
            state.LastOutcomeReason);
    }
}
