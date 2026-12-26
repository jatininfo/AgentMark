using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types.ReplyMarkups;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;

namespace TradingAgent.Infrastructure.Telegram;

public sealed class TelegramHitlService : ITelegramHitlService, ITelegramHealthCheck
{
    private readonly TelegramOptions _options;
    private readonly ITelegramBotClient? _botClient;
    private readonly ILogger<TelegramHitlService> _logger;

    public TelegramHitlService(IOptions<TelegramOptions> options, ILogger<TelegramHitlService> logger)
    {
        _options = options.Value;
        _logger = logger;

        if (!string.IsNullOrWhiteSpace(_options.BotToken))
        {
            _botClient = new TelegramBotClient(_options.BotToken);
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
        var text = FormatProposalCard(proposal, availableMargin, dailyPnl);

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

        var msg = await _botClient.SendMessage(
            chatId: _options.OwnerChatId,
            text: text,
            replyMarkup: keyboard,
            cancellationToken: ct);

        return msg.MessageId;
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
            await _botClient.SendMessage(chatId: _options.OwnerChatId, text: message, cancellationToken: ct);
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
                new global::Telegram.Bot.Types.BotCommand { Command = "health", Description = "Check system & all dependency health" },
                new global::Telegram.Bot.Types.BotCommand { Command = "status", Description = "Show mode, feeds, positions, P&L & VIX" },
                new global::Telegram.Bot.Types.BotCommand { Command = "kill", Description = "Emergency halt, cancel orders & square off" }
            ], cancellationToken: ct);
            _logger.LogInformation("Registered Telegram bot commands: /health, /status, /kill");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to register Telegram bot commands");
        }
    }

    public async Task SendHealthReportAsync(string reportText, CancellationToken ct = default)
    {
        if (_botClient is null || _options.OwnerChatId == 0)
        {
            _logger.LogInformation("Telegram health report (console fallback):\n{Report}", reportText);
            return;
        }

        try
        {
            await _botClient.SendMessage(
                chatId: _options.OwnerChatId,
                text: reportText,
                replyMarkup: BuildHealthKeyboard(),
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send Telegram health report");
        }
    }

    public async Task UpdateHealthReportAsync(long messageId, string reportText, CancellationToken ct = default)
    {
        if (_botClient is null || _options.OwnerChatId == 0)
        {
            _logger.LogInformation("Telegram health report #{MsgId} update:\n{Report}", messageId, reportText);
            return;
        }

        try
        {
            await _botClient.EditMessageText(
                chatId: _options.OwnerChatId,
                messageId: (int)messageId,
                text: reportText,
                replyMarkup: BuildHealthKeyboard(),
                cancellationToken: ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not edit Telegram health message #{MessageId}; sending new message", messageId);
            await SendHealthReportAsync(reportText, ct);
        }
    }

    private static InlineKeyboardMarkup BuildHealthKeyboard() => new(
    [
        [
            InlineKeyboardButton.WithCallbackData("Refresh Health", "HEALTH:REFRESH"),
            InlineKeyboardButton.WithCallbackData("Status", "SYSTEM:STATUS")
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

    public static string FormatProposalCard(TradeProposal proposal, decimal availableMargin, decimal dailyPnl)
    {
        var sideLabel = proposal.Direction == TradeDirection.LongCE ? "BUY CE" : "BUY PE";
        var slPct = proposal.Contract.HardSlPct * 100m;
        var t1Pct = proposal.Contract.HardSlPct * proposal.Contract.TargetOneRrRatio * 100m;
        var riskPct = 1.5m;
        var ttlMins = Math.Max(1, (int)Math.Round((proposal.ExpiresAtUtc - proposal.CreatedAtUtc).TotalMinutes));

        var sb = new StringBuilder();
        sb.AppendLine($"[{sideLabel}] {proposal.Contract.TradingSymbol} | V-Squeeze + OI Unwinding");
        sb.AppendLine($"Entry: ₹{proposal.EntryPrice:0.00} | Hard SL: ₹{proposal.HardSlPrice:0.00} (-{slPct:0.##}%) | T1: ₹{proposal.Target1Price:0.00} (+{t1Pct:0.##}%)");
        sb.AppendLine($"Qty: {proposal.Quantity} ({proposal.Lots} Lots) | Max Risk: ₹{proposal.MaxRiskInr:N0} (~{riskPct:0.#}% Capital)");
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
