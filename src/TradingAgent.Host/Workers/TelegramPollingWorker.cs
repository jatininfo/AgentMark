using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Host.Services;
using TradingAgent.Infrastructure.Telegram;

namespace TradingAgent.Host.Workers;

/// <summary>
/// Long-polling Telegram receiver so bot commands and inline buttons work seamlessly in local dev
/// without requiring a public HTTPS webhook tunnel. Automatically stays idle if a webhook is active
/// when Telegram:PollingMode is "Auto".
/// </summary>
public sealed class TelegramPollingWorker : BackgroundService
{
    private static readonly int[] BackoffSeconds = [2, 5, 10, 30];

    private readonly ITelegramBotMessenger _telegram;
    private readonly TelegramUpdateHandler _updateHandler;
    private readonly TelegramOptions _options;
    private readonly ILogger<TelegramPollingWorker> _logger;

    public TelegramPollingWorker(
        ITelegramBotMessenger telegram,
        TelegramUpdateHandler updateHandler,
        IOptions<TelegramOptions> options,
        ILogger<TelegramPollingWorker> logger)
    {
        _telegram = telegram;
        _updateHandler = updateHandler;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_telegram.IsPollingConfigured)
        {
            _logger.LogInformation("Telegram BotToken not configured; TelegramPollingWorker idle.");
            return;
        }

        var mode = (_options.PollingMode ?? "Auto").Trim();
        if (mode.Equals("Disabled", StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogInformation("Telegram PollingMode=Disabled; relying solely on webhook {WebhookPath}", _options.WebhookPath);
            return;
        }

        // Small startup delay so StartupNotificationWorker & HTTP pipeline finish initializing.
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);

        try
        {
            var webhookUrl = await _telegram.GetWebhookUrlAsync(stoppingToken);
            if (!string.IsNullOrWhiteSpace(webhookUrl))
            {
                if (mode.Equals("Always", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning("Clearing existing Telegram webhook ({Url}) because PollingMode=Always", webhookUrl);
                    await _telegram.DeleteWebhookAsync(stoppingToken);
                }
                else
                {
                    _logger.LogInformation("Telegram webhook active ({Url}); long polling disabled (PollingMode=Auto).", webhookUrl);
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not inspect Telegram webhook status; proceeding with long polling.");
        }

        _logger.LogInformation("Starting Telegram long polling (PollingMode={Mode}, OwnerChatId={OwnerChatId})",
            mode, _options.OwnerChatId);

        int? offset = null;
        var attempt = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var updates = await _telegram.GetUpdatesAsync(offset, timeoutSeconds: 25, stoppingToken);
                attempt = 0;

                foreach (var update in updates)
                {
                    offset = update.Id + 1;
                    try
                    {
                        await _updateHandler.HandleUpdateAsync(update, stoppingToken);
                    }
                    catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                    {
                        _logger.LogError(ex, "Error handling Telegram updateId={UpdateId}", update.Id);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // 409 Conflict happens if another instance or webhook starts receiving updates simultaneously.
                if (ex.Message.Contains("409", StringComparison.OrdinalIgnoreCase)
                    || ex.Message.Contains("Conflict", StringComparison.OrdinalIgnoreCase))
                {
                    _logger.LogWarning("Telegram getUpdates returned 409 Conflict (webhook or second bot instance active); backing off 30s.");
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
                    continue;
                }

                var delay = BackoffSeconds[Math.Min(attempt, BackoffSeconds.Length - 1)];
                attempt++;
                _logger.LogWarning(ex, "Telegram polling error; retrying in {DelaySeconds}s", delay);
                await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            }
        }
    }
}

