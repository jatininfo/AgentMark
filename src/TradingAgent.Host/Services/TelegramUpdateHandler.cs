using System.Text;
using Microsoft.Extensions.Options;
using Telegram.Bot.Types;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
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
    private readonly IPositionRepository _positionRepo;
    private readonly IStrategySignalLogRepository _signalLogRepo;
    private readonly IScannerOrchestrator _scannerOrchestrator;
    private readonly IUniversalRepository _universalRepo;
    private readonly ICandleFeed _candleFeed;
    private readonly ITradingCalendar _calendar;
    private readonly IMarketSyncTrigger _marketSync;
    private readonly TradingOptions _tradingOptions;
    private readonly RiskOptions _riskOptions;
    private readonly TelegramOptions _telegramOptions;
    private readonly IExecutionSettingsService? _executionSettings;
    private readonly IClock _clock;
    private readonly ILogger<TelegramUpdateHandler> _logger;

    private ExecutionMode ActiveMode => _executionSettings?.Current.ExecutionMode ?? _tradingOptions.ExecutionMode;
    private bool AutoPaperEnabled => _executionSettings?.Current.AutoExecuteInPaperMode ?? _tradingOptions.AutoExecuteInPaperMode;
    private bool AutoLiveEnabled => _executionSettings?.Current.AutoExecuteInLiveMode ?? _tradingOptions.AutoExecuteInLiveMode;
    private bool NotifyAllEnabled => _executionSettings?.Current.NotifyTelegramOnAllSignals ?? _tradingOptions.NotifyTelegramOnAllSignals;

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
        IPositionRepository positionRepo,
        IStrategySignalLogRepository signalLogRepo,
        IScannerOrchestrator scannerOrchestrator,
        IUniversalRepository universalRepo,
        ICandleFeed candleFeed,
        ITradingCalendar calendar,
        IMarketSyncTrigger marketSync,
        IOptions<TradingOptions> tradingOptions,
        IOptions<RiskOptions> riskOptions,
        IOptions<TelegramOptions> telegramOptions,
        IClock clock,
        ILogger<TelegramUpdateHandler> logger,
        IExecutionSettingsService? executionSettings = null)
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
        _positionRepo = positionRepo;
        _signalLogRepo = signalLogRepo;
        _scannerOrchestrator = scannerOrchestrator;
        _universalRepo = universalRepo;
        _candleFeed = candleFeed;
        _calendar = calendar;
        _marketSync = marketSync;
        _tradingOptions = tradingOptions.Value;
        _riskOptions = riskOptions.Value;
        _telegramOptions = telegramOptions.Value;
        _executionSettings = executionSettings;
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

        if (data.StartsWith("SCAN:RUN:", StringComparison.OrdinalIgnoreCase))
        {
            var scannerId = data["SCAN:RUN:".Length..].Trim();
            await _telegram.AnswerCallbackAsync(callback.Id, $"Running {scannerId}...", ct: ct);
            await RunScannerCommandAsync(scannerId, ct);
            return;
        }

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
            case "SYSTEM:SIGNALS":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Loading signal diagnostics...", ct: ct);
                await SendSignalsAsync(ct);
                return;
            }
            case "SYSTEM:PERFORMANCE":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Evaluating performance...", ct: ct);
                await SendPerformanceAsync(ct);
                return;
            }
            case "SYSTEM:SCANNERS":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Refreshing scanners...", ct: ct);
                await SendScannersAsync(editMessageId: msgId, ct);
                return;
            }
            case "SYSTEM:INDICES":
            {
                await _telegram.AnswerCallbackAsync(callback.Id, "Fetching indices...", ct: ct);
                await SendIndicesAsync(ct);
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

        var tokens = rawText.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var cmd = tokens[0].Split('@', 2)[0].ToLowerInvariant();
        var arg = tokens.Length > 1 ? tokens[1].Trim() : string.Empty;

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
            case "/indices":
            case "/market":
                await SendIndicesAsync(ct);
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
            case "/signals":
                await SendSignalsAsync(ct);
                break;
            case "/performance":
            case "/pnl":
                await SendPerformanceAsync(ct);
                break;
            case "/scanners":
                await SendScannersAsync(editMessageId: null, ct);
                break;
            case "/scan":
                await RunScannerCommandAsync(arg, ct);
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
            $"🤖 AgentMark Trading Bot ({ActiveMode})\n\n" +
            "Monitoring:\n" +
            "• /status — Mode, feeds, positions, P&L & VIX\n" +
            "• /health — Check all 8 dependency connections\n" +
            "• /indices — NIFTY, BANKNIFTY, Futures & VIX\n" +
            "• /positions — Open positions & live unrealized P&L\n" +
            "• /funds — DhanHQ available margin & balances\n" +
            "• /proposals — Recent 5 trade proposals\n" +
            "• /orders — Today's broker orders / audit log\n\n" +
            "Analytics & Scanners:\n" +
            "• /signals — Signal evaluations & gate breakdown\n" +
            "• /performance — Win rate, profit factor, net P&L & drawdown\n" +
            "• /scanners — Registered scanners & last run status\n" +
            "• /scan <id> — Run a scanner on demand\n\n" +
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

        var activeFut = _scripMaster.GetCurrentMonthFuture(_tradingOptions.PrimaryUnderlying, today);
        var warmupBars = activeFut is not null
            ? _candleFeed.GetHistory(activeFut.SecurityId, CandleTimeframe.FiveMinutes).Count
            : 0;

        var text =
            $"📊 STATUS ({ActiveMode})\n" +
            $"Halted: {(halted ? "YES" : "NO")}{(haltReason is null ? "" : $" ({haltReason})")}\n" +
            $"AutoPaper: {(AutoPaperEnabled ? "ON" : "OFF")} | AutoLive: {(AutoLiveEnabled ? "ON" : "OFF")} | Alerts: {(NotifyAllEnabled ? "ON" : "OFF")}\n" +
            $"Feed: Market={(_feedStatus.IsMarketFeedConnected ? "UP" : "DOWN")} (last tick: {lastTickIst}) | Orders={(_feedStatus.IsOrderFeedConnected ? "UP" : "DOWN")}\n" +
            $"Scrip Master: {scripSync} | 5m Bars: {warmupBars}/26\n" +
            $"Open Positions: {_positionMonitor.OpenPositions.Count}\n" +
            $"Realized P&L: ₹{realizedPnl:+0.00;-0.00;0.00} | Unrealized: ₹{unrealizedPnl:+0.00;-0.00;0.00}\n" +
            $"Consecutive Losses: {losses}\n" +
            $"VIX: {_vix.CurrentVix:0.00} (5D: {_vix.Vix5DaySlope:+0.00;-0.00;0.00}, {_vix.RegimeLabel})\n" +
            $"Updated: {IstTime.ToIst(_clock.UtcNow):HH:mm:ss} IST";

        await _telegram.SendStatusMessageAsync(text, halted, editMessageId, ct);
    }

    private async Task SendIndicesAsync(CancellationToken ct)
    {
        var nowUtc = _clock.UtcNow;
        var nowOffset = new DateTimeOffset(nowUtc, TimeSpan.Zero);
        var todayIst = IstTime.TodayIst(nowUtc);
        var isOpen = _calendar.IsMarketOpen(nowOffset);
        var spotLtp = await _redis.GetLtpAsync(_tradingOptions.PrimarySpotSecurityId, ct);
        var bnfLtp = await _redis.GetLtpAsync(_tradingOptions.BankNiftySecurityId, ct);

        var fut = _scripMaster.GetCurrentMonthFuture(_tradingOptions.PrimaryUnderlying, todayIst);
        decimal? futLtp = null;
        decimal futVwap = 0m;
        if (fut is not null)
        {
            futLtp = await _redis.GetLtpAsync(fut.SecurityId, ct);
            if (!futLtp.HasValue)
            {
                var hist = _candleFeed.GetHistory(fut.SecurityId, CandleTimeframe.FiveMinutes);
                if (hist.Count > 0) futLtp = hist[^1].Close;
            }
            futVwap = _candleFeed.GetSessionVwap(fut.SecurityId);
        }

        var text =
            $"📈 MARKET SNAPSHOT — {(isOpen ? "🟢 MARKET OPEN" : "🔴 MARKET CLOSED")}\n" +
            $"NIFTY 50 Spot: {(spotLtp.HasValue ? $"₹{spotLtp.Value:N2}" : "N/A")}\n" +
            $"BANK NIFTY: {(bnfLtp.HasValue ? $"₹{bnfLtp.Value:N2}" : "N/A")}\n" +
            $"{fut?.TradingSymbol ?? "NIFTY FUT"}: {(futLtp.HasValue ? $"₹{futLtp.Value:N2}" : "N/A")}" +
            $"{(futVwap > 0m ? $" (VWAP: ₹{futVwap:N2})" : "")}\n" +
            $"India VIX: {_vix.CurrentVix:0.00} (5D: {_vix.Vix5DaySlope:+0.00;-0.00;0.00}, {_vix.RegimeLabel})\n" +
            $"Time: {IstTime.ToIst(nowUtc):yyyy-MM-dd HH:mm:ss} IST";

        await _telegram.SendAlertAsync(text, ct);
    }

    private async Task SendPositionsAsync(long? editMessageId, CancellationToken ct)
    {
        var open = _positionMonitor.OpenPositions;
        if (open.Count == 0)
        {
            await _telegram.SendPositionsMessageAsync(
                $"📭 No open positions ({ActiveMode} mode).\nChecked: {IstTime.ToIst(_clock.UtcNow):HH:mm:ss} IST",
                hasOpenPositions: false,
                editMessageId,
                ct);
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"📈 OPEN POSITIONS ({open.Count}) — {ActiveMode}");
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
            if (p.MaxFavorableExcursionPct != 0m || p.MaxAdverseExcursionPct != 0m)
            {
                sb.AppendLine($"  MFE: {p.MaxFavorableExcursionPct:+0.0;-0.0;0.0}% | MAE: {p.MaxAdverseExcursionPct:+0.0;-0.0;0.0}%");
            }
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
                $"💰 DHANHQ FUNDS ({ActiveMode})\n" +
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
        if (ActiveMode == ExecutionMode.Live)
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
            await _telegram.SendAlertAsync($"🧾 No orders logged yet ({ActiveMode} mode).", ct);
            return;
        }

        var auditSb = new StringBuilder();
        auditSb.AppendLine($"🧾 RECENT ORDER AUDIT LOG (Last {audits.Count}, {ActiveMode})");
        foreach (var a in audits)
        {
            var ist = IstTime.ToIst(a.CreatedAtUtc);
            var px = a.FillPrice ?? a.RequestedPrice;
            auditSb.AppendLine($"• [{a.ExecutionMode}] {a.Side} {a.TradingSymbol} x{a.Quantity} @ ₹{px:0.00} → {a.Status} ({ist:MM-dd HH:mm} IST)");
        }
        await _telegram.SendAlertAsync(auditSb.ToString(), ct);
    }

    private async Task SendSignalsAsync(CancellationToken ct)
    {
        var signals = await _signalLogRepo.GetRecentAsync(100, ct);
        if (signals.Count == 0)
        {
            await _telegram.SendAlertAsync("📡 No strategy signal evaluations logged yet.", ct);
            return;
        }

        var passed = signals.Count(s => s.PassedFilters);
        var blocked = signals.Count - passed;
        var passRate = Math.Round(passed * 100m / signals.Count, 1);

        var gateSummary = signals
            .GroupBy(s => string.IsNullOrWhiteSpace(s.GateStage) ? (s.PassedFilters ? "PASSED" : "BLOCKED") : s.GateStage.ToUpperInvariant())
            .OrderByDescending(g => g.Count())
            .Take(5)
            .Select(g => $"{g.Key}:{g.Count()}");

        var sb = new StringBuilder();
        sb.AppendLine($"📡 SIGNAL DIAGNOSTICS (Last {signals.Count})");
        sb.AppendLine($"Passed: {passed} | Blocked: {blocked} | Pass Rate: {passRate:0.#}%");
        sb.AppendLine($"Gates: {string.Join(" | ", gateSummary)}");

        foreach (var s in signals.Take(6))
        {
            var icon = s.PassedFilters ? "✅" : "🚫";
            var ist = IstTime.ToIst(s.RecordedAtUtc);
            var gate = string.IsNullOrWhiteSpace(s.GateStage) ? "-" : s.GateStage;
            sb.AppendLine();
            sb.AppendLine($"{icon} [{s.StrategyName}] {s.Underlying} {s.Direction} @ ₹{s.FuturesPrice:0.00}");
            sb.AppendLine($"   Gate: {gate} | RVOL: {s.Rvol:0.00}x | VIX: {s.Vix:0.00} | {ist:MM-dd HH:mm} IST");
            if (!string.IsNullOrWhiteSpace(s.OutcomeReason))
            {
                sb.AppendLine($"   {Truncate(s.OutcomeReason, 95)}");
            }
        }

        await _telegram.SendAlertAsync(sb.ToString(), ct);
    }

    private async Task SendPerformanceAsync(CancellationToken ct)
    {
        var nowUtc = _clock.UtcNow;
        var positions = await _positionRepo.GetRecentAsync(500, ct);
        var proposals = await _proposalRepo.GetRecentAsync(500, ct);
        var signals = await _signalLogRepo.GetRecentAsync(1000, ct);

        var posById = positions.ToDictionary(p => p.PositionId);
        foreach (var live in _positionMonitor.OpenPositions)
        {
            posById[live.PositionId] = live;
        }
        var mergedPositions = posById.Values.ToList();

        var liveLtps = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var open in mergedPositions.Where(p => !p.IsClosed))
        {
            var ltp = await _redis.GetLtpAsync(open.OptionSecurityId, ct);
            if (ltp.HasValue && ltp.Value > 0m)
            {
                liveLtps[open.OptionSecurityId] = ltp.Value;
            }
        }

        var report = PerformanceEvaluator.Evaluate(
            mergedPositions,
            proposals,
            signals,
            liveLtps,
            _riskOptions.CapitalInr,
            _riskOptions.BacktestCostPerLotRoundTripInr,
            nowUtc);

        var o = report.Overall;
        var pfStr = o.ProfitFactor >= 999m ? "∞" : $"{o.ProfitFactor:0.00}";
        var sb = new StringBuilder();
        sb.AppendLine($"📊 PERFORMANCE REPORT ({ActiveMode})");
        sb.AppendLine($"Trades: {o.TotalTrades} (Closed: {o.ClosedTrades}, Open: {o.OpenTrades})");
        sb.AppendLine($"W/L/BE: {o.Wins}/{o.Losses}/{o.Breakeven} | Win Rate: {o.WinRatePct:0.0}% | PF: {pfStr}");
        sb.AppendLine($"Net P&L: ₹{o.TotalNetPnlInr:+0.00;-0.00;0.00} | Unrealized: ₹{o.UnrealizedNetPnlInr:+0.00;-0.00;0.00}");
        sb.AppendLine($"Expectancy: ₹{o.ExpectancyInr:+0.00;-0.00;0.00} ({o.ExpectancyR:+0.00;-0.00;0.00}R)");
        sb.AppendLine($"Max Drawdown: ₹{o.MaxDrawdownInr:N0} ({o.MaxDrawdownPct:0.00}%)");
        sb.AppendLine($"Signals: {o.SignalsPassed}/{o.TotalEvaluations} passed ({o.SignalPassRatePct:0.0}%) | Proposals Filled: {o.ProposalsFilled}/{o.ProposalsTotal}");

        if (report.ByStrategy.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("By Strategy:");
            foreach (var s in report.ByStrategy.Take(4))
            {
                sb.AppendLine($"• {s.StrategyName}: {s.TotalTrades}T | WR {s.WinRatePct:0.#}% | Net ₹{s.TotalNetPnlInr:+0.00;-0.00;0.00}");
            }
        }

        await _telegram.SendAlertAsync(sb.ToString(), ct);
    }

    private async Task SendScannersAsync(long? editMessageId, CancellationToken ct)
    {
        var scanners = _scannerOrchestrator.GetScanners();
        if (scanners.Count == 0)
        {
            await _telegram.SendAlertAsync("🔎 No market scanners registered.", ct);
            return;
        }

        IReadOnlyList<ScannerRunRecord> recentRuns = [];
        try
        {
            recentRuns = await _universalRepo.GetScannerRunsAsync(limit: 40, ct: ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not load scanner runs from DB for Telegram /scanners");
        }

        var sb = new StringBuilder();
        sb.AppendLine($"🔎 MARKET SCANNERS ({scanners.Count})");
        foreach (var def in scanners)
        {
            var lastRun = recentRuns.FirstOrDefault(r => r.ScannerId.Equals(def.ScannerId, StringComparison.OrdinalIgnoreCase));
            var runInfo = lastRun is null
                ? "no runs yet"
                : $"{lastRun.Status} ({lastRun.CandidatesFound} found, {IstTime.ToIst(lastRun.CompletedAtUtc.UtcDateTime):MM-dd HH:mm} IST)";
            sb.AppendLine($"• {(def.Enabled ? "✅" : "⏸️")} {def.ScannerId} [{def.Category}] — {runInfo}");
        }
        sb.AppendLine();
        sb.Append("Tip: /scan <SCANNER_ID> (e.g. /scan LIVE_INTRADAY)");

        await _telegram.SendScannersMessageAsync(sb.ToString(), editMessageId, ct);
    }

    private async Task RunScannerCommandAsync(string scannerId, CancellationToken ct)
    {
        var scanners = _scannerOrchestrator.GetScanners();
        if (string.IsNullOrWhiteSpace(scannerId))
        {
            var ids = string.Join(", ", scanners.Select(s => s.ScannerId));
            await _telegram.SendAlertAsync($"Usage: /scan <SCANNER_ID>\nAvailable: {ids}", ct);
            return;
        }

        var match = scanners.FirstOrDefault(s => s.ScannerId.Equals(scannerId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (match is null)
        {
            var ids = string.Join(", ", scanners.Select(s => s.ScannerId));
            await _telegram.SendAlertAsync($"❓ Unknown scanner '{scannerId}'.\nAvailable: {ids}", ct);
            return;
        }

        await _telegram.SendAlertAsync($"🔎 Running scanner {match.ScannerId}...", ct);
        try
        {
            var run = await _scannerOrchestrator.RunScannerAsync(match.ScannerId, triggerSource: "telegram", ct: ct);
            var sb = new StringBuilder();
            sb.AppendLine($"✅ SCANNER COMPLETE — {run.DisplayName}");
            sb.AppendLine($"Status: {run.Status} | Found: {run.CandidatesFound} | Rejected: {run.CandidatesRejected}");
            foreach (var c in run.Candidates.Take(5))
            {
                var px = c.ReferencePrice.HasValue ? $" @ ₹{c.ReferencePrice.Value:0.00}" : "";
                var slT1 = c.StopLoss.HasValue && c.Target1.HasValue ? $" | SL ₹{c.StopLoss.Value:0.00} / T1 ₹{c.Target1.Value:0.00}" : "";
                sb.AppendLine($"• {c.Symbol} ({c.Direction}){px}{slT1}");
                sb.AppendLine($"  Score: {c.Score.CombinedScore:0.0} | {c.TradeDecision}");
            }
            if (run.Candidates.Count == 0 && run.DataQualityIssues.Count > 0)
            {
                sb.AppendLine($"Note: {Truncate(run.DataQualityIssues[0].Reason, 140)}");
            }
            await _telegram.SendAlertAsync(sb.ToString(), ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Telegram /scan failed for {ScannerId}", match.ScannerId);
            await _telegram.SendAlertAsync($"⚠️ Scanner {match.ScannerId} failed: {Truncate(ex.Message)}", ct);
        }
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
