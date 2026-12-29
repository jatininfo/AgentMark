using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;

namespace TradingAgent.Execution;

/// <summary>
/// Runtime-configurable system settings controlling Paper vs. Live execution mode and
/// automatic signal execution. Syncs changes back onto the shared TradingOptions singleton
/// and optionally persists JSON via Redis delegates so toggles survive restarts.
/// </summary>
public sealed class ExecutionSettingsService : IExecutionSettingsService
{
    private readonly TradingOptions _options;
    private readonly IClock _clock;
    private readonly ILogger<ExecutionSettingsService> _logger;
    private readonly Func<CancellationToken, Task<string?>>? _loadJsonAsync;
    private readonly Func<string, CancellationToken, Task>? _saveJsonAsync;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private ExecutionSettingsSnapshot _current;

    public ExecutionSettingsSnapshot Current => _current;

    public ExecutionSettingsService(
        IOptions<TradingOptions> options,
        IClock clock,
        ILogger<ExecutionSettingsService> logger,
        Func<CancellationToken, Task<string?>>? loadJsonAsync = null,
        Func<string, CancellationToken, Task>? saveJsonAsync = null)
    {
        _options = options.Value;
        _clock = clock;
        _logger = logger;
        _loadJsonAsync = loadJsonAsync;
        _saveJsonAsync = saveJsonAsync;

        _current = new ExecutionSettingsSnapshot(
            _options.ExecutionMode,
            _options.AutoExecuteInPaperMode,
            _options.AutoExecuteInLiveMode,
            _options.AutoExecuteScannerSignals,
            _options.NotifyTelegramOnAllSignals,
            _clock.UtcNow);
    }

    public async Task<ExecutionSettingsSnapshot> LoadAsync(CancellationToken ct = default)
    {
        if (_loadJsonAsync is null) return _current;

        await _lock.WaitAsync(ct);
        try
        {
            var json = await _loadJsonAsync(ct);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var loaded = JsonSerializer.Deserialize<ExecutionSettingsSnapshot>(json);
                if (loaded is not null)
                {
                    ApplyToOptions(loaded);
                    _current = loaded;
                    _logger.LogInformation(
                        "Loaded persisted execution settings: Mode={Mode}, AutoPaper={AutoPaper}, AutoLive={AutoLive}, AutoScanner={AutoScan}",
                        loaded.ExecutionMode, loaded.AutoExecuteInPaperMode, loaded.AutoExecuteInLiveMode, loaded.AutoExecuteScannerSignals);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not load persisted execution settings; keeping startup defaults");
        }
        finally
        {
            _lock.Release();
        }

        return _current;
    }

    public async Task<ExecutionSettingsSnapshot> UpdateAsync(
        ExecutionMode? executionMode = null,
        bool? autoExecuteInPaperMode = null,
        bool? autoExecuteInLiveMode = null,
        bool? autoExecuteScannerSignals = null,
        bool? notifyTelegramOnAllSignals = null,
        CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var updated = new ExecutionSettingsSnapshot(
                executionMode ?? _current.ExecutionMode,
                autoExecuteInPaperMode ?? _current.AutoExecuteInPaperMode,
                autoExecuteInLiveMode ?? _current.AutoExecuteInLiveMode,
                autoExecuteScannerSignals ?? _current.AutoExecuteScannerSignals,
                notifyTelegramOnAllSignals ?? _current.NotifyTelegramOnAllSignals,
                _clock.UtcNow);

            ApplyToOptions(updated);
            _current = updated;

            if (_saveJsonAsync is not null)
            {
                try
                {
                    await _saveJsonAsync(JsonSerializer.Serialize(updated), ct);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed persisting execution settings to Redis");
                }
            }

            _logger.LogWarning(
                "Execution settings updated: Mode={Mode}, AutoPaper={AutoPaper}, AutoLive={AutoLive}, AutoScanner={AutoScan}, NotifyAll={NotifyAll}",
                updated.ExecutionMode, updated.AutoExecuteInPaperMode, updated.AutoExecuteInLiveMode,
                updated.AutoExecuteScannerSignals, updated.NotifyTelegramOnAllSignals);

            return updated;
        }
        finally
        {
            _lock.Release();
        }
    }

    private void ApplyToOptions(ExecutionSettingsSnapshot s)
    {
        _options.ExecutionMode = s.ExecutionMode;
        _options.AutoExecuteInPaperMode = s.AutoExecuteInPaperMode;
        _options.AutoExecuteInLiveMode = s.AutoExecuteInLiveMode;
        _options.AutoExecuteScannerSignals = s.AutoExecuteScannerSignals;
        _options.NotifyTelegramOnAllSignals = s.NotifyTelegramOnAllSignals;
    }
}
