using System.Text;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Host.Workers;
using TradingAgent.Infrastructure.Telegram;

namespace TradingAgent.Host.Services;

/// <summary>
/// Unified handler for all incoming Telegram updates (both webhook POSTs and long-polling updates).
/// Strictly enforces OwnerChatId authorization and routes commands and inline callback buttons.
/// </summary>
public sealed class TelegramUpdateHandler
{
    private readonly ITelegramBotMessenger _telegram;
    private readonly IProposalOrchestrator _orchestrator;
    private readonly IKillSwitchService _killSwitch;
    private readonly IDependencyHealthService _healthService;
    private readonly IMarketFeedStatus _feedStatus;
    private readonly IPositionMonitor _positionMonitor;
    private readonly IRedisStateService _redis;
    private readonly IVixProvider _vix;
    private readonly IDhanRestClient _dhanRest;
    private readonly IDhanScripMasterService _scripMaster;
    private readonly ITradeProposalRepository _proposalRepo;
    private readonly IOrderAuditRepository _auditRepo;
    private readonly IMarketSyncTrigger _marketSync;
    private readonly TradingOptions _tradingOptions;
    private readonly TelegramOptions _telegramOptions;
    private readonly IClock _clock;
    private readonly ILogger<TelegramUpdateHandler> _logger;

    public TelegramUpdateHandler(
        ITelegramBotMessenger telegram,
        IProposalOrchestrator orchestrator,
        IKillSwitchService killSwitch,
        IDependencyHealthService healthService,
        IMarketFeedStatus feedStatus,
        IPositionMonitor positionMonitor,
        IRedisStateService redis,
        IVixProvider vix,
        IDhanRestClient dhanRest,
        IDhanScripMasterService scripMaster,
        ITradeProposalRepository proposalRepo,
        IOrderAuditRepository auditRepo,
        IMarketSyncTrigger marketSync,
        IOptions<TradingOptions> tradingOptions,
        IOptions<TelegramOptions> telegramOptions,
        IClock clock,
        ILogger<TelegramUpdateHandler> logger)
    {
        _telegram = telegram;
        _orchestrator = orchestrator;
        _killSwitch = killSwitch;
        _healthService = healthService;
        _feedStatus = feedStatus;
        _positionMonitor = positionMonitor;
        _redis = redis;
        _vix = vix;
        _dhanRest = dhanRest;
        _scripMaster = scripMaster;
        _proposalRepo = proposalRepo;
        _auditRepo = auditRepo;
        _marketSync = marketSync;
        _tradingOptions = tradingOptions.Value;
        _telegramOptions = telegramOptions.Value;
        _clock = clock;
        _logger = logger;
    }

    public async Task HandleUpdateAsync(Update update, CancellationToken ct = default)
    {
        if (update.CallbackQuery is { } callback)
        {
            await HandleCallbackQueryAsync(callback, ct);
            return;
        }

        if (update.Message is { Text: not null } msg)
        {
            await HandleMessageAsync(msg, ct);
        }
    }

    private async Task HandleCallbackQueryAsync(CallbackQuery callback, CancellationToken ct)
    {
        if (_telegramOptions.OwnerChatId == 0 || callback.From.Id != _telegramOptions.OwnerChatId)
        {
            _logger.LogWarning("Dropped unauthorized Telegram callback from userId={UserId} (configured OwnerChatId={OwnerChatId})",
                callback.From.Id, _telegramOptions.OwnerChatId);
            return;
        }

        var data = callback.Data ?? string.Empty;
        var msgId = callback.Message?.MessageId;

        switch (data.ToUpperInvariant())
        {
            case "HEALTH:REFRESH":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Checking dependencies...", ct: ct);
                var report = await _healthService.CheckAllAsync(bypassCache: true, ct);
                var text = DependencyHealthService.FormatTelegramReport(report, isStartup: false);
                if (msgId.HasValue)
                    await _telegram.UpdateHealthReportAsync(msgId.Value, text, ct);
                else
                    await _telegram.SendHealthReportAsync(text, ct);
                return;
            }
            case "HEALTH:SHOW":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Loading health report...", ct: ct);
                var report = await _healthService.CheckAllAsync(bypassCache: false, ct);
                await _telegram.SendHealthReportAsync(DependencyHealthService.FormatTelegramReport(report, isStartup: false), ct);
                return;
            }
            case "SYSTEM:STATUS":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Refreshing status...", ct: ct);
                await SendStatusAsync(editMessageId: msgId, ct);
                return;
            }
            case "SYSTEM:POSITIONS":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Refreshing positions...", ct: ct);
                await SendPositionsAsync(editMessageId: msgId, ct);
                return;
            }
            case "SYSTEM:FUNDS":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Fetching Dhan funds...", ct: ct);
                await SendFundsAsync(ct);
                return;
            }
            case "SYSTEM:PROPOSALS":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Loading recent proposals...", ct: ct);
                await SendProposalsAsync(ct);
                return;
            }
            case "SYSTEM:RESUME":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Resuming trading...", ct: ct);
                await _killSwitch.ResumeAsync(ct);
                return;
            }
            case "SQUAREOFF:PROMPT":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, ct: ct);
                await PromptSquareOffAsync(ct);
                return;
            }
            case "SQUAREOFF:CONFIRM":
            {
                var openCount = _positionMonitor.OpenPositions.Count;
                await _telegram.AnswerCallbackAsync(callback.Id, openCount > 0 ? "Squaring off..." : "No open positions", ct: ct);
                if (openCount == 0)
                {
                    if (msgId.HasValue) await _telegram.EditPlainMessageAsync(msgId.Value, "ℹ️ No open positions to square off.", ct);
                    return;
                }

                await _positionMonitor.SquareOffAllAsync(ExitReason.ManualKillSwitch, ct);
                var doneText = $"✅ Manual square-off completed for {openCount} open position(s) (system remains active — use /kill to halt).";
                if (msgId.HasValue)
                    await _telegram.EditPlainMessageAsync(msgId.Value, doneText, ct);
                else
                    await _telegram.SendAlertAsync(doneText, ct);
                return;
            }
            case "SQUAREOFF:CANCEL":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Cancelled", ct: ct);
                if (msgId.HasValue)
                {
                    await _telegram.EditPlainMessageAsync(msgId.Value, "❎ Square-off cancelled.", ct);
                }
                return;
            }
        }

        var parsed = TelegramHitlService.ParseCallbackData(data);
        if (parsed is null)
        {
            await _telegram.AnswerCallbackAsync(callback.Id, "Unrecognized action", ct: ct);
            return;
        }

        var (action, proposalId) = parsed.Value;
        switch (action)
        {
            case "APPROVE":
                await _telegram.AnswerCallbackAsync(callback.Id, "Approving full quantity...", ct: ct);
                await _orchestrator.HandleUserDecisionAsync(proposalId, approved: true, halfQuantity: false, callback.From.Id, ct);
                break;
            case "HALF":
                await _telegram.AnswerCallbackAsync(callback.Id, "Approving half quantity...", ct: ct);
                await _orchestrator.HandleUserDecisionAsync(proposalId, approved: true, halfQuantity: true, callback.From.Id, ct);
                break;
            case "REJECT":
                await _telegram.AnswerCallbackAsync(callback.Id, "Rejecting proposal...", ct: ct);
                await _orchestrator.HandleUserDecisionAsync(proposalId, approved: false, halfQuantity: false, callback.From.Id, ct);
                break;
            default:
                await _telegram.AnswerCallbackAsync(callback.Id, "Unsupported action", ct: ct);
                break;
        }
    }

    private async Task HandleMessageAsync(Message msg, CancellationToken ct)
    {
        if (_telegramOptions.OwnerChatId == 0 || msg.Chat.Id != _telegramOptions.OwnerChatId)
        {
            _logger.LogWarning("Dropped unauthorized Telegram message from chatId={ChatId} username={Username} (configured OwnerChatId={OwnerChatId})",
                msg.Chat.Id, msg.From?.Username ?? "unknown", _telegramOptions.OwnerChatId);
            return;
        }

        var rawText = msg.Text?.Trim() ?? string.Empty;
        if (!rawText.StartsWith('/')) return;

        var cmd = rawText.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[0]
            .Split('@', 2)[0]
            .ToLowerInvariant();

        switch (cmd)
        {
            case "/start":
            case "/help":
                await SendHelpAsync(ct);
                break;
            case "/health":
            {
                var report = await _healthService.CheckAllAsync(bypassCache: true, ct);
                await _telegram.SendHealthReportAsync(DependencyHealthService.FormatTelegramReport(report, isStartup: false), ct);
                break;
            }
            case "/status":
                await SendStatusAsync(editMessageId: null, ct);
                break;
            case "/positions":
                await SendPositionsAsync(editMessageId: null, ct);
                break;
            case "/funds":
            case "/balance":
                await SendFundsAsync(ct);
                break;
            case "/proposals":
                await SendProposalsAsync(ct);
                break;
            case "/orders":
                await SendOrdersAsync(ct);
                break;
            case "/sync":
            case "/warmup":
                await TriggerSyncAsync(ct);
                break;
            case "/squareoff":
                await PromptSquareOffAsync(ct);
                break;
            case "/kill":
                await _killSwitch.ExecuteKillSwitchAsync("Telegram /kill command", ct);
                break;
            case "/resume":
                await _killSwitch.ResumeAsync(ct);
                break;
            default:
                await _telegram.SendAlertAsync($"❓ Unknown command '{cmd}'. Send /help to see all commands.", ct);
                break;
        }
    }

    private async Task SendHelpAsync(CancellationToken ct)
    {
        var (halted, _) = await _redis.GetSystemHaltedAsync(ct);
        var text =
            $"🤖 AgentMark Trading Bot ({_tradingOptions.ExecutionMode})\n\n" +
            "Monitoring:\n" +
            "• /status — Mode, feeds, positions, P&L & VIX\n" +
            "• /health — Check all 8 dependency connections\n" +
            "• /positions — Open positions & live unrealized P&L\n" +
            "• /funds — DhanHQ available margin & balances\n" +
            "• /proposals — Recent 5 trade proposals\n" +
            "• /orders — Today's broker orders / audit log\n\n" +
            "Operations & Risk Controls:\n" +
            "• /sync — Refresh Scrip Master, VIX & 5m warm-up\n" +
            "• /squareoff — Close all open positions (with confirm)\n" +
            "• /kill — EMERGENCY halt + cancel orders + square off\n" +
            "• /resume — Clear halt flag & resume trading\n" +
            "• /help — Show this command reference";

        await _telegram.SendStatusMessageAsync(text, halted, editMessageId: null, ct);
    }

    private async Task SendStatusAsync(long? editMessageId, CancellationToken ct)
    {
        var today = IstTime.TodayIst(_clock.UtcNow);
        var (halted, haltReason) = await _redis.GetSystemHaltedAsync(ct);
        var realizedPnl = await _redis.GetDailyPnlAsync(today, ct);
        var losses = await _redis.GetConsecutiveLossesAsync(today, ct);
        var unrealizedPnl = await ComputeUnrealizedPnlAsync(ct);

        var lastTickIst = _feedStatus.LastMarketTickAtUtc.HasValue
            ? $"{IstTime.ToIst(_feedStatus.LastMarketTickAtUtc.Value):HH:mm:ss} IST"
            : "none";
        var scripSync = _scripMaster.LastSyncedAtUtc.HasValue
            ? $"{_scripMaster.AllInstruments.Count:N0} ({IstTime.ToIst(_scripMaster.LastSyncedAtUtc.Value):HH:mm} IST)"
            : "not synced";

        var text =
            $"📊 STATUS ({_tradingOptions.ExecutionMode})\n" +
            $"Halted: {(halted ? "YES" : "NO")}{(haltReason is null ? "" : $" ({haltReason})")}\n" +
            $"Feed: Market={(_feedStatus.IsMarketFeedConnected ? "UP" : "DOWN")} (last tick: {lastTickIst}) | Orders={(_feedStatus.IsOrderFeedConnected ? "UP" : "DOWN")}\n" +
            $"Scrip Master: {scripSync}\n" +
            $"Open Positions: {_positionMonitor.OpenPositions.Count}\n" +
            $"Realized P&L: ₹{realizedPnl:+0.00;-0.00;0.00} | Unrealized: ₹{unrealizedPnl:+0.00;-0.00;0.00}\n" +
            $"Consecutive Losses: {losses}\n" +
            $"VIX: {_vix.CurrentVix:0.00} (5D: {_vix.Vix5DaySlope:+0.00;-0.00;0.00}, {_vix.RegimeLabel})\n" +
            $"Updated: {IstTime.ToIst(_clock.UtcNow):HH:mm:ss} IST";

        await _telegram.SendStatusMessageAsync(text, halted, editMessageId, ct);
    }

    private async Task SendPositionsAsync(long? editMessageId, CancellationToken ct)
    {
        var open = _positionMonitor.OpenPositions;
        if (open.Count == 0)
        {
            await _telegram.SendPositionsMessageAsync(
                $"📭 No open positions ({_tradingOptions.ExecutionMode} mode).\nChecked: {IstTime.ToIst(_clock.UtcNow):HH:mm:ss} IST",
                hasOpenPositions: false,
                editMessageId,
                ct);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"📈 OPEN POSITIONS ({open.Count}) — {_tradingOptions.ExecutionMode}");
        decimal totalUnrealized = 0m;

        foreach (var p in open)
        {
            var ltp = await _redis.GetLtpAsync(p.OptionSecurityId, ct) ?? p.EntryPrice;
            var uPnl = (ltp - p.EntryPrice) * p.RemainingQuantity;
            var retPct = p.EntryPrice > 0m ? (ltp - p.EntryPrice) / p.EntryPrice * 100m : 0m;
            var elapsedMins = Math.Max(0, (_clock.UtcNow - p.OpenedAtUtc).TotalMinutes);
            var lots = p.RemainingQuantity / Math.Max(1, p.LotSize);
            totalUnrealized += uPnl;

            sb.AppendLine();
            sb.AppendLine($"• {p.TradingSymbol} ({p.Direction})");
            sb.AppendLine($"  Qty: {p.RemainingQuantity} ({lots} lots) | Entry: ₹{p.EntryPrice:0.00} | LTP: ₹{ltp:0.00}");
            sb.AppendLine($"  Unrealized: ₹{uPnl:+0.00;-0.00;0.00} ({retPct:+0.0;-0.0;0.0}%)");
            sb.AppendLine($"  Hard SL: ₹{p.HardSlPrice:0.00}{(p.IsBreakevenMoved ? " [BE]" : "")} | T1: ₹{p.Target1Price:0.00}{(p.IsTarget1Hit ? " [HIT]" : "")}");
            sb.AppendLine($"  Fut SL: {p.StructuralSlFutures:0.00} | Elapsed: {elapsedMins:0.0}/{p.TimeStopMinutes}m");
        }

        sb.AppendLine();
        sb.Append($"Total Unrealized: ₹{totalUnrealized:+0.00;-0.00;0.00} | {IstTime.ToIst(_clock.UtcNow):HH:mm:ss} IST");

        await _telegram.SendPositionsMessageAsync(sb.ToString(), hasOpenPositions: true, editMessageId, ct);
    }

    private async Task SendFundsAsync(CancellationToken ct)
    {
        try
        {
            var f = await _dhanRest.GetFundLimitAsync(ct);
            await _telegram.SendAlertAsync(
                $"💰 DHANHQ FUNDS ({_tradingOptions.ExecutionMode})\n" +
                $"Available Balance: ₹{f.AvailableBalance:N2}\n" +
                $"Utilized Margin: ₹{f.UtilizedMargin:N2}\n" +
                $"Collateral: ₹{f.CollateralAmount:N2}\n" +
                $"Withdrawable: ₹{f.WithdrawableBalance:N2}\n" +
                $"Checked: {IstTime.ToIst(f.CapturedAtUtc):HH:mm:ss} IST",
                ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Telegram /funds fetch failed");
            await _telegram.SendAlertAsync($"⚠️ Could not fetch DhanHQ funds: {Truncate(ex.Message)}", ct);
        }
    }

    private async Task SendProposalsAsync(CancellationToken ct)
    {
        var recent = await _proposalRepo.GetRecentAsync(5, ct);
        if (recent.Count == 0)
        {
            await _telegram.SendAlertAsync("📋 No trade proposals recorded yet.", ct);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"📋 RECENT PROPOSALS (Last {recent.Count})");
        foreach (var p in recent)
        {
            var icon = p.Status switch
            {
                ProposalStatus.Filled => "✅",
                ProposalStatus.Rejected => "❌",
                ProposalStatus.Expired => "⌛",
                ProposalStatus.AbortedByRiskGate or ProposalStatus.Failed => "⛔",
                ProposalStatus.Notified or ProposalStatus.Approved or ProposalStatus.Executing => "⏳",
                _ => "•"
            };
            var ist = IstTime.ToIst(p.CreatedAtUtc);
            var side = p.Direction == TradeDirection.LongCE ? "CE" : "PE";
            sb.AppendLine();
            sb.AppendLine($"{icon} {p.Contract.TradingSymbol} ({side}, {p.Lots}L @ ₹{p.EntryPrice:0.00})");
            sb.AppendLine($"   Status: {p.Status} | AI: {p.AiConfidenceScore}/10 | {ist:MM-dd HH:mm} IST");
            if (!string.IsNullOrWhiteSpace(p.DecisionNotes))
            {
                sb.AppendLine($"   Note: {Truncate(p.DecisionNotes, 100)}");
            }
        }

        await _telegram.SendAlertAsync(sb.ToString(), ct);
    }

    private async Task SendOrdersAsync(CancellationToken ct)
    {
        if (_tradingOptions.ExecutionMode == ExecutionMode.Live)
        {
            try
            {
                var brokerOrders = await _dhanRest.GetOrderBookAsync(ct);
                if (brokerOrders.Count > 0)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine($"🧾 DHANHQ ORDER BOOK ({Math.Min(brokerOrders.Count, 10)} of {brokerOrders.Count})");
                    foreach (var o in brokerOrders.Take(10))
                    {
                        sb.AppendLine($"• {o.Side} {o.SecurityId} | {o.Status} | Filled: {o.FilledQuantity} @ ₹{o.AverageTradedPrice:0.00} | Id: {o.BrokerOrderId}");
                    }
                    await _telegram.SendAlertAsync(sb.ToString(), ct);
                    return;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Live order book fetch failed during /orders; falling back to local audit log");
            }
        }

        var audits = await _auditRepo.GetRecentAsync(8, ct);
        if (audits.Count == 0)
        {
            await _telegram.SendAlertAsync($"🧾 No orders logged yet ({_tradingOptions.ExecutionMode} mode).", ct);
            return;
        }

        var auditSb = new StringBuilder();
        auditSb.AppendLine($"🧾 RECENT ORDER AUDIT LOG (Last {audits.Count}, {_tradingOptions.ExecutionMode})");
        foreach (var a in audits)
        {
            var ist = IstTime.ToIst(a.CreatedAtUtc);
            var px = a.FillPrice ?? a.RequestedPrice;
            auditSb.AppendLine($"• [{a.ExecutionMode}] {a.Side} {a.TradingSymbol} x{a.Quantity} @ ₹{px:0.00} → {a.Status} ({ist:MM-dd HH:mm} IST)");
        }
        await _telegram.SendAlertAsync(auditSb.ToString(), ct);
    }

    private async Task TriggerSyncAsync(CancellationToken ct)
    {
        await _telegram.SendAlertAsync("🔄 Syncing Scrip Master, VIX & 5m Futures warm-up...", ct);
        var todayIst = IstTime.TodayIst(_clock.UtcNow);
        var ok = await _marketSync.RunScripMasterAndWarmupAsync(todayIst, ct);
        if (ok)
        {
            await _telegram.SendAlertAsync(
                $"✅ Sync complete: {_scripMaster.AllInstruments.Count:N0} instruments indexed | VIX: {_vix.CurrentVix:0.00} ({_vix.RegimeLabel})",
                ct);
        }
        else
        {
            await _telegram.SendAlertAsync("❌ Sync failed (check DhanHQ credentials/TLS/network in logs).", ct);
        }
    }

    private async Task PromptSquareOffAsync(CancellationToken ct)
    {
        var open = _positionMonitor.OpenPositions;
        if (open.Count == 0)
        {
            await _telegram.SendAlertAsync("ℹ️ No open positions to square off.", ct);
            return;
        }

        var symbols = string.Join(", ", open.Select(p => $"{p.TradingSymbol} x{p.RemainingQuantity}"));
        await _telegram.SendSquareOffPromptAsync(
            $"⚠️ Confirm manual square-off of {open.Count} open position(s)?\n{symbols}\n\n(System stays active; use /kill to halt.)",
            ct);
    }

    private async Task<decimal> ComputeUnrealizedPnlAsync(CancellationToken ct)
    {
        decimal total = 0m;
        foreach (var p in _positionMonitor.OpenPositions)
        {
            var ltp = await _redis.GetLtpAsync(p.OptionSecurityId, ct);
            if (ltp.HasValue)
            {
                total += (ltp.Value - p.EntryPrice) * p.RemainingQuantity;
            }
        }
        return total;
    }

    private static string Truncate(string msg, int maxLen = 200)
    {
        if (string.IsNullOrWhiteSpace(msg)) return "unknown error";
        msg = msg.ReplaceLineEndings(" ").Trim();
        return msg.Length > maxLen ? msg[..maxLen] + "..." : msg;
    }
}

