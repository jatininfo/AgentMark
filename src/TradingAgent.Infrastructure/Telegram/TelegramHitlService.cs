using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Infrastructure.Telegram;

public interface ITelegramBotMessenger : ITelegramHitlService, ITelegramHealthCheck
{
    bool IsPollingConfigured { get; }
    long OwnerChatId { get; }
    Task RegisterCommandsAsync(CancellationToken ct = default);
    Task SendHealthReportAsync(string reportText, CancellationToken ct = default);
    Task UpdateHealthReportAsync(long messageId, string reportText, CancellationToken ct = default);
    Task SendStatusMessageAsync(string text, bool isHalted, long? editMessageId = null, CancellationToken ct = default);
    Task SendPositionsMessageAsync(string text, bool hasOpenPositions, long? editMessageId = null, CancellationToken ct = default);
    Task SendScannersMessageAsync(string text, long? editMessageId = null, CancellationToken ct = default);
    Task SendSquareOffPromptAsync(string text, CancellationToken ct = default);
    Task EditPlainMessageAsync(long messageId, string text, CancellationToken ct = default);
    Task AnswerCallbackAsync(string callbackQueryId, string? text = null, bool showAlert = false, CancellationToken ct = default);
    Task<string> GetWebhookUrlAsync(CancellationToken ct = default);
    Task DeleteWebhookAsync(CancellationToken ct = default);
    Task<Update[]> GetUpdatesAsync(int? offset, int timeoutSeconds, CancellationToken ct = default);
}

public sealed class TelegramHitlService : ITelegramBotMessenger
{
    private readonly TelegramOptions _options;
    private readonly RiskOptions _riskOptions;
    private readonly object _clientLock = new();
    private string _cachedBotToken = string.Empty;
    private ITelegramBotClient? _cachedBotClient;
    private ITelegramBotClient? _botClient => GetBotClient();
    private readonly ILogger<TelegramHitlService> _logger;

    public bool IsPollingConfigured => GetBotClient() is not null;
    public long OwnerChatId => _options.OwnerChatId;

    public TelegramHitlService(
        IOptions<TelegramOptions> options,
        ILogger<TelegramHitlService> logger,
        IOptions<RiskOptions>? riskOptions = null)
    {
        _options = options.Value;
        _riskOptions = riskOptions?.Value ?? new RiskOptions();
        _logger = logger;
    }

    private ITelegramBotClient? GetBotClient()
    {
        var token = _options.BotToken?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(token))
        {
            lock (_clientLock)
            {
                _cachedBotToken = string.Empty;
                _cachedBotClient = null;
                return null;
            }
        }

        lock (_clientLock)
        {
            if (_cachedBotClient is not null && string.Equals(_cachedBotToken, token, StringComparison.Ordinal))
            {
                return _cachedBotClient;
            }
            _cachedBotToken = token;
            _cachedBotClient = new TelegramBotClient(token);
            return _cachedBotClient;
        }
    }

    public async Task<(bool Configured, bool Healthy, string Detail)> CheckHealthAsync(CancellationToken ct = default)
    {
        if (_botClient is null)
        {
            return (false, true, "TELEGRAM_BOT_TOKEN not configured (console fallback mode)");
        }

        try
        {
            var me = await _botClient.GetMe(ct);
            var ownerNote = _options.OwnerChatId == 0 ? " (warning: TELEGRAM_OWNER_CHAT_ID is 0)" : string.Empty;
            return (true, true, $"Connected as @{me.Username}{ownerNote}");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Telegram getMe health probe failed");
            return (true, false, ex.Message);
        }
    }

    public async Task<long?> SendTradeProposalAsync(TradeProposal proposal, decimal availableMargin, decimal dailyPnl, CancellationToken ct = default)
    {
        var text = FormatProposalCard(proposal, availableMargin, dailyPnl, _riskOptions.CapitalInr);

        if (_botClient is null || _options.OwnerChatId == 0)
        {
            _logger.LogInformation("Telegram not configured; Trade Proposal card logged:\n{Card}", text);
            return null;
        }

        var keyboard = new InlineKeyboardMarkup(new[]
        {
            new[]
            {
                InlineKeyboardButton.WithCallbackData("Approve", $"APPROVE:{proposal.ProposalId}"),
                InlineKeyboardButton.WithCallbackData("Half Qty", $"HALF:{proposal.ProposalId}"),
                InlineKeyboardButton.WithCallbackData("Reject", $"REJECT:{proposal.ProposalId}")
            }
        });

        try
        {
            var msg = await _botClient.SendMessage(
                chatId: _options.OwnerChatId,
                text: text,
                replyMarkup: keyboard,
                cancellationToken: ct);

            return msg.MessageId;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to send Telegram trade proposal {ProposalId} (Dashboard UI approval still active)", proposal.ProposalId);
            return null;
        }
    }

    public async Task SendAlertAsync(string message, CancellationToken ct = default)
    {
        if (_botClient is null || _options.OwnerChatId == 0)
        {
            _logger.LogInformation("Telegram alert (console fallback): {Message}", message);
            return;
        }

        try
        {
            foreach (var chunk in SplitMessageChunks(message))
            {
                await _botClient.SendMessage(chatId: _options.OwnerChatId, text: chunk, cancellationToken: ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Telegram alert");
        }
    }

    public async Task RegisterCommandsAsync(CancellationToken ct = default)
    {
        if (_botClient is null) return;

        try
        {
            await _botClient.SetMyCommands(
            [
                new BotCommand { Command = "start", Description = "Welcome & quick trading controls" },
                new BotCommand { Command = "help", Description = "List all commands & usage" },
                new BotCommand { Command = "status", Description = "Mode, feeds, positions, P&L & VIX" },
                new BotCommand { Command = "health", Description = "Check system & all dependency health" },
                new BotCommand { Command = "indices", Description = "NIFTY, BANKNIFTY, Futures & VIX" },
                new BotCommand { Command = "positions", Description = "Open positions & live unrealized P&L" },
                new BotCommand { Command = "funds", Description = "DhanHQ margin & available balance" },
                new BotCommand { Command = "proposals", Description = "Recent 5 trade proposals" },
                new BotCommand { Command = "orders", Description = "Today's orders & audit log" },
                new BotCommand { Command = "signals", Description = "Recent signal evaluations & gate funnel" },
                new BotCommand { Command = "performance", Description = "Win rate, profit factor, net P&L & drawdown" },
                new BotCommand { Command = "scanners", Description = "List scanners & last run status" },
                new BotCommand { Command = "scan", Description = "Run a scanner on demand (/scan <id>)" },
                new BotCommand { Command = "sync", Description = "Sync Scrip Master, VIX & candle warm-up" },
                new BotCommand { Command = "squareoff", Description = "Square off open positions (with confirm)" },
                new BotCommand { Command = "kill", Description = "Emergency halt, cancel orders & square off" },
                new BotCommand { Command = "resume", Description = "Clear halt flag & resume trading" }
            ], cancellationToken: ct);
            _logger.LogInformation("Registered 17 Telegram bot menu commands");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to register Telegram bot commands");
        }
    }

    public Task SendHealthReportAsync(string reportText, CancellationToken ct = default) =>
        SendWithKeyboardAsync(reportText, BuildHealthKeyboard(), "health report", ct);

    public Task UpdateHealthReportAsync(long messageId, string reportText, CancellationToken ct = default) =>
        EditOrSendWithKeyboardAsync(messageId, reportText, BuildHealthKeyboard(), "health report", ct);

    public Task SendStatusMessageAsync(string text, bool isHalted, long? editMessageId = null, CancellationToken ct = default)
    {
        var keyboard = BuildStatusKeyboard(isHalted);
        return editMessageId.HasValue
            ? EditOrSendWithKeyboardAsync(editMessageId.Value, text, keyboard, "status", ct)
            : SendWithKeyboardAsync(text, keyboard, "status", ct);
    }

    public Task SendPositionsMessageAsync(string text, bool hasOpenPositions, long? editMessageId = null, CancellationToken ct = default)
    {
        var keyboard = BuildPositionsKeyboard(hasOpenPositions);
        return editMessageId.HasValue
            ? EditOrSendWithKeyboardAsync(editMessageId.Value, text, keyboard, "positions", ct)
            : SendWithKeyboardAsync(text, keyboard, "positions", ct);
    }

    public Task SendScannersMessageAsync(string text, long? editMessageId = null, CancellationToken ct = default)
    {
        var keyboard = BuildScannersKeyboard();
        return editMessageId.HasValue
            ? EditOrSendWithKeyboardAsync(editMessageId.Value, text, keyboard, "scanners", ct)
            : SendWithKeyboardAsync(text, keyboard, "scanners", ct);
    }

    public Task SendSquareOffPromptAsync(string text, CancellationToken ct = default) =>
        SendWithKeyboardAsync(text, BuildSquareOffConfirmKeyboard(), "squareoff prompt", ct);

    public async Task EditPlainMessageAsync(long messageId, string text, CancellationToken ct = default)
    {
        if (_botClient is null || _options.OwnerChatId == 0)
        {
            _logger.LogInformation("Telegram message #{MsgId} update:\n{Text}", messageId, text);
            return;
        }

        try
        {
            await _botClient.EditMessageText(
                chatId: _options.OwnerChatId,
                messageId: (int)messageId,
                text: TruncateForTelegramEdit(text),
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not edit Telegram message #{MessageId}; sending alert instead", messageId);
            await SendAlertAsync(text, ct);
        }
    }

    public async Task AnswerCallbackAsync(string callbackQueryId, string? text = null, bool showAlert = false, CancellationToken ct = default)
    {
        if (_botClient is null || string.IsNullOrWhiteSpace(callbackQueryId)) return;

        try
        {
            await _botClient.AnswerCallbackQuery(
                callbackQueryId: callbackQueryId,
                text: text,
                showAlert: showAlert,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to answer Telegram callback query {CallbackId}", callbackQueryId);
        }
    }

    public async Task<string> GetWebhookUrlAsync(CancellationToken ct = default)
    {
        if (_botClient is null) return string.Empty;
        var info = await _botClient.GetWebhookInfo(ct);
        return info.Url ?? string.Empty;
    }

    public async Task DeleteWebhookAsync(CancellationToken ct = default)
    {
        if (_botClient is null) return;
        await _botClient.DeleteWebhook(dropPendingUpdates: false, cancellationToken: ct);
    }

    public async Task<Update[]> GetUpdatesAsync(int? offset, int timeoutSeconds, CancellationToken ct = default)
    {
        if (_botClient is null) return [];
        return await _botClient.GetUpdates(
            offset: offset,
            limit: 100,
            timeout: timeoutSeconds,
            allowedUpdates: [UpdateType.Message, UpdateType.CallbackQuery],
            cancellationToken: ct);
    }

    private async Task SendWithKeyboardAsync(string text, InlineKeyboardMarkup keyboard, string kind, CancellationToken ct)
    {
        if (_botClient is null || _options.OwnerChatId == 0)
        {
            _logger.LogInformation("Telegram {Kind} (console fallback):\n{Text}", kind, text);
            return;
        }

        try
        {
            var chunks = SplitMessageChunks(text);
            for (var i = 0; i < chunks.Count; i++)
            {
                await _botClient.SendMessage(
                    chatId: _options.OwnerChatId,
                    text: chunks[i],
                    replyMarkup: i == chunks.Count - 1 ? keyboard : null,
                    cancellationToken: ct);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Telegram {Kind}", kind);
        }
    }

    private async Task EditOrSendWithKeyboardAsync(long messageId, string text, InlineKeyboardMarkup keyboard, string kind, CancellationToken ct)
    {
        if (_botClient is null || _options.OwnerChatId == 0)
        {
            _logger.LogInformation("Telegram {Kind} #{MsgId} update:\n{Text}", kind, messageId, text);
            return;
        }

        if (text.Length > 4096)
        {
            await SendWithKeyboardAsync(text, keyboard, kind, ct);
            return;
        }

        try
        {
            await _botClient.EditMessageText(
                chatId: _options.OwnerChatId,
                messageId: (int)messageId,
                text: text,
                replyMarkup: keyboard,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not edit Telegram {Kind} message #{MessageId}; sending new message", kind, messageId);
            await SendWithKeyboardAsync(text, keyboard, kind, ct);
        }
    }

    public static IReadOnlyList<string> SplitMessageChunks(string text, int maxChunkLength = 4000)
    {
        if (string.IsNullOrEmpty(text)) return [string.Empty];
        if (text.Length <= maxChunkLength) return [text];

        var chunks = new List<string>();
        var remaining = text.AsSpan();
        while (remaining.Length > maxChunkLength)
        {
            var slice = remaining[..maxChunkLength];
            var splitIdx = slice.LastIndexOf('\n');
            if (splitIdx <= 0)
            {
                splitIdx = maxChunkLength;
            }

            chunks.Add(remaining[..splitIdx].ToString());
            remaining = remaining[splitIdx..].TrimStart('\n');
        }

        if (!remaining.IsEmpty)
        {
            chunks.Add(remaining.ToString());
        }

        return chunks;
    }

    private static string TruncateForTelegramEdit(string text) =>
        text.Length <= 4096 ? text : text[..4090] + "\n...";

    private static InlineKeyboardMarkup BuildHealthKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("Refresh Health", "HEALTH:REFRESH"),
            InlineKeyboardButton.WithCallbackData("Status", "SYSTEM:STATUS")
        ]
    ]);

    private static InlineKeyboardMarkup BuildStatusKeyboard(bool isHalted)
    {
        var row1 = new[]
        {
            InlineKeyboardButton.WithCallbackData("Refresh", "SYSTEM:STATUS"),
            InlineKeyboardButton.WithCallbackData("Positions", "SYSTEM:POSITIONS"),
            InlineKeyboardButton.WithCallbackData("Funds", "SYSTEM:FUNDS")
        };
        var row2 = new[]
        {
            InlineKeyboardButton.WithCallbackData("Signals", "SYSTEM:SIGNALS"),
            InlineKeyboardButton.WithCallbackData("Perf", "SYSTEM:PERFORMANCE"),
            InlineKeyboardButton.WithCallbackData("Scanners", "SYSTEM:SCANNERS")
        };
        var row3 = isHalted
            ? new[]
            {
                InlineKeyboardButton.WithCallbackData("Indices", "SYSTEM:INDICES"),
                InlineKeyboardButton.WithCallbackData("Health", "HEALTH:SHOW"),
                InlineKeyboardButton.WithCallbackData("Proposals", "SYSTEM:PROPOSALS"),
                InlineKeyboardButton.WithCallbackData("Resume", "SYSTEM:RESUME")
            }
            : new[]
            {
                InlineKeyboardButton.WithCallbackData("Indices", "SYSTEM:INDICES"),
                InlineKeyboardButton.WithCallbackData("Health", "HEALTH:SHOW"),
                InlineKeyboardButton.WithCallbackData("Proposals", "SYSTEM:PROPOSALS")
            };
        return new InlineKeyboardMarkup([row1, row2, row3]);
    }

    private static InlineKeyboardMarkup BuildScannersKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("Refresh", "SYSTEM:SCANNERS"),
            InlineKeyboardButton.WithCallbackData("Run LIVE_INTRADAY", "SCAN:RUN:LIVE_INTRADAY")
        ],
        [
            InlineKeyboardButton.WithCallbackData("Run NIFTY_OPTIONS", "SCAN:RUN:NIFTY_OPTIONS"),
            InlineKeyboardButton.WithCallbackData("Run PRE_MARKET", "SCAN:RUN:PRE_MARKET")
        ]
    ]);

    private static InlineKeyboardMarkup BuildPositionsKeyboard(bool hasOpenPositions) =>
        hasOpenPositions
            ? new InlineKeyboardMarkup(
            [
                [
                    InlineKeyboardButton.WithCallbackData("Refresh", "SYSTEM:POSITIONS"),
                    InlineKeyboardButton.WithCallbackData("Square Off All", "SQUAREOFF:PROMPT")
                ]
            ])
            : new InlineKeyboardMarkup([[InlineKeyboardButton.WithCallbackData("Refresh", "SYSTEM:POSITIONS")]]);

    private static InlineKeyboardMarkup BuildSquareOffConfirmKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("Confirm Square Off", "SQUAREOFF:CONFIRM"),
            InlineKeyboardButton.WithCallbackData("Cancel", "SQUAREOFF:CANCEL")
        ]
    ]);

    public async Task UpdateProposalMessageAsync(long messageId, string statusText, CancellationToken ct = default)
    {
        if (_botClient is null || _options.OwnerChatId == 0)
        {
            _logger.LogInformation("Telegram proposal #{MsgId} update: {Status}", messageId, statusText);
            return;
        }

        try
        {
            await _botClient.EditMessageText(
                chatId: _options.OwnerChatId,
                messageId: (int)messageId,
                text: statusText,
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to edit Telegram proposal message #{MessageId}", messageId);
        }
    }

    public static string FormatProposalCard(TradeProposal proposal, decimal availableMargin, decimal dailyPnl, decimal capitalInr = 0m)
    {
        var sideLabel = proposal.Direction == TradeDirection.LongCE ? "BUY CE" : "BUY PE";
        var slPct = proposal.Contract.HardSlPct * 100m;
        var t1Pct = proposal.Contract.HardSlPct * proposal.Contract.TargetOneRrRatio * 100m;
        var riskPct = capitalInr > 0m ? Math.Round(proposal.MaxRiskInr / capitalInr * 100m, 2) : 1.5m;
        var ttlMins = Math.Max(1, (int)Math.Round((proposal.ExpiresAtUtc - proposal.CreatedAtUtc).TotalMinutes));

        var sb = new StringBuilder();
        sb.AppendLine($"[{sideLabel}] {proposal.Contract.TradingSymbol} | V-Squeeze + OI Unwinding");
        sb.AppendLine($"Entry: ₹{proposal.EntryPrice:0.00} | Hard SL: ₹{proposal.HardSlPrice:0.00} (-{slPct:0.##}%) | T1: ₹{proposal.Target1Price:0.00} (+{t1Pct:0.##}%)");
        sb.AppendLine($"Qty: {proposal.Quantity} ({proposal.Lots} Lots) | Max Risk: ₹{proposal.MaxRiskInr:N0} (~{riskPct:0.##}% Capital)");
        sb.AppendLine($"Time Stop: {proposal.Contract.TimeStopMinutes} mins (+{proposal.Contract.TimeStopTargetPct * 100m:0.##}% req.) | Expires in: {ttlMins} mins");
        sb.AppendLine();
        sb.AppendLine("Strike Rationale:");
        sb.AppendLine(proposal.Contract.SelectionReason);
        sb.AppendLine();
        sb.AppendLine($"AI Context (Score: {proposal.AiConfidenceScore}/10):");
        foreach (var bullet in proposal.AiRationale.Take(3))
        {
            sb.AppendLine($"- {bullet}");
        }
        sb.Append($"- Margin available: ₹{availableMargin:N0} | Daily P&L: ₹{dailyPnl:N0}");

        return sb.ToString();
    }

    public static (string Action, Guid ProposalId)? ParseCallbackData(string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        var parts = data.Split(':', 2);
        if (parts.Length != 2) return null;
        if (!Guid.TryParse(parts[1], out var proposalId)) return null;
        return (parts[0].ToUpperInvariant(), proposalId);
    }
}
