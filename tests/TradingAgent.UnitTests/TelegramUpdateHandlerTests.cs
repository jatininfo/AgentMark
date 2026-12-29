using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using Telegram.Bot.Types;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Host.Services;
using TradingAgent.Host.Workers;
using TradingAgent.Infrastructure.Telegram;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class TelegramUpdateHandlerTests
{
    private const long OwnerId = 791779479L;

    [Fact]
    public async Task HandleUpdateAsync_DropsUnauthorizedMessagesAndCallbacksSilently()
    {
        var h = CreateHarness();

        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(999999L, "/kill"));
        await h.Handler.HandleUpdateAsync(CreateCallbackUpdate(999999L, $"APPROVE:{Guid.NewGuid()}"));

        await h.KillSwitch.DidNotReceive().ExecuteKillSwitchAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await h.Orchestrator.DidNotReceive().HandleUserDecisionAsync(Arg.Any<Guid>(), Arg.Any<bool>(), Arg.Any<bool>(), Arg.Any<long>(), Arg.Any<CancellationToken>());
        await h.Telegram.DidNotReceive().SendAlertAsync(Arg.Any<string>(), Arg.Any<CancellationToken>());
        await h.Telegram.DidNotReceive().AnswerCallbackAsync(Arg.Any<string>(), Arg.Any<string?>(), Arg.Any<bool>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleUpdateAsync_CommandsCoverHelpStatusPositionsFundsProposalsOrdersSyncKillResume()
    {
        var now = new DateTime(2026, 12, 29, 4, 30, 0, DateTimeKind.Utc);
        var h = CreateHarness(now);

        var pos = new PositionState(
            Guid.NewGuid(), Guid.NewGuid(), "NIFTY", "58875", "42528", "NIFTY 25800 CE",
            TradeDirection.LongCE, 100m, 130, 130, 65, 25700m, 25720m, 85m, 122.5m,
            0.15m, 15, 0.07m, now.AddMinutes(-10), "SL1", false, false, false);
        h.Monitor.OpenPositions.Returns([pos]);
        h.Redis.GetLtpAsync("42528", Arg.Any<CancellationToken>()).Returns(120m);
        h.Redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(500m);
        h.DhanRest.GetFundLimitAsync(Arg.Any<CancellationToken>())
            .Returns(new FundLimitSnapshot(245_000m, 15_000m, 0m, 230_000m, now));

        var contract = new SelectedContract("42528", "NIFTY 25800 CE", "NIFTY", new DateOnly(2026, 12, 31), 5, 25800m, TradeDirection.LongCE, false, StrikeRegime.StandardBreakout, 100m, 0.58m, 0.001m, -12m, 10m, 14m, 200_000, 0.002m, 65, 1.5m, 2, 20, 0.08m, 0.16m, 1.5m, "Test");
        h.ProposalRepo.GetRecentAsync(5, Arg.Any<CancellationToken>())
            .Returns([new TradeProposal(Guid.NewGuid(), Guid.NewGuid(), "NIFTY", TradeDirection.LongCE, contract, 130, 2, 100m, 84m, 124m, 25700m, 2080m, 8, ["b1"], ProposalStatus.Filled, now.AddMinutes(-15), now.AddMinutes(-12), now.AddMinutes(-14), "Filled")]);
        h.AuditRepo.GetRecentAsync(8, Arg.Any<CancellationToken>())
            .Returns([new OrderAuditRecord(Guid.NewGuid(), Guid.NewGuid(), "CORR1", "BRK1", "42528", "NIFTY 25800 CE", OrderSide.Buy, OrderType.Market, 130, 100m, 0m, 100.5m, BrokerOrderStatus.Traded, "PAPER", null, now.AddMinutes(-14))]);
        h.MarketSync.RunScripMasterAndWarmupAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(true);

        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/start"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/status"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/positions"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/funds"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/proposals"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/orders"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/sync"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/squareoff"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/kill"));
        await h.Handler.HandleUpdateAsync(CreateMessageUpdate(OwnerId, "/resume"));

        // Unrealized P&L = (120 - 100) * 130 = +2600.00
        await h.Telegram.Received().SendStatusMessageAsync(
            Arg.Is<string>(s => s.Contains("Unrealized: ₹+2600.00")),
            false, null, Arg.Any<CancellationToken>());
        await h.Telegram.Received().SendPositionsMessageAsync(
            Arg.Is<string>(s => s.Contains("NIFTY 25800 CE") && s.Contains("+2600.00")),
            true, null, Arg.Any<CancellationToken>());
        await h.Telegram.Received().SendAlertAsync(
            Arg.Is<string>(s => s.Contains("Available Balance") && (s.Contains("2,45,000") || s.Contains("245,000"))),
            Arg.Any<CancellationToken>());
        await h.Telegram.Received().SendAlertAsync(
            Arg.Is<string>(s => s.Contains("RECENT PROPOSALS")),
            Arg.Any<CancellationToken>());
        await h.Telegram.Received().SendAlertAsync(
            Arg.Is<string>(s => s.Contains("RECENT ORDER AUDIT LOG")),
            Arg.Any<CancellationToken>());
        await h.MarketSync.Received(1).RunScripMasterAndWarmupAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>());
        await h.Telegram.Received(1).SendSquareOffPromptAsync(Arg.Is<string>(s => s.Contains("Confirm manual square-off")), Arg.Any<CancellationToken>());
        await h.KillSwitch.Received(1).ExecuteKillSwitchAsync("Telegram /kill command", Arg.Any<CancellationToken>());
        await h.KillSwitch.Received(1).ResumeAsync(Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task HandleUpdateAsync_CallbacksAnswerQueryAndDispatchActions()
    {
        var now = new DateTime(2026, 12, 29, 4, 30, 0, DateTimeKind.Utc);
        var h = CreateHarness(now);
        var proposalId = Guid.NewGuid();
        h.Monitor.OpenPositions.Returns([
            new PositionState(Guid.NewGuid(), proposalId, "NIFTY", "58875", "42528", "NIFTY 25800 CE",
                TradeDirection.LongCE, 100m, 65, 65, 65, 25700m, 25720m, 85m, 122.5m, 0.15m, 15, 0.07m, now, null, false, false, false)
        ]);
        h.HealthService.CheckAllAsync(true, Arg.Any<CancellationToken>())
            .Returns(new HealthReport(DependencyHealthService.Healthy, now, "PAPER", new Dictionary<string, DependencyCheckResult>()));

        await h.Handler.HandleUpdateAsync(CreateCallbackUpdate(OwnerId, $"HALF:{proposalId}", messageId: 101));
        await h.Handler.HandleUpdateAsync(CreateCallbackUpdate(OwnerId, "HEALTH:REFRESH", messageId: 102));
        await h.Handler.HandleUpdateAsync(CreateCallbackUpdate(OwnerId, "SQUAREOFF:CONFIRM", messageId: 103));
        await h.Handler.HandleUpdateAsync(CreateCallbackUpdate(OwnerId, "SYSTEM:RESUME", messageId: 104));

        await h.Telegram.Received(4).AnswerCallbackAsync(Arg.Any<string>(), Arg.Any<string?>(), false, Arg.Any<CancellationToken>());
        await h.Orchestrator.Received(1).HandleUserDecisionAsync(proposalId, true, true, OwnerId, Arg.Any<CancellationToken>());
        await h.Telegram.Received(1).UpdateHealthReportAsync(102, Arg.Any<string>(), Arg.Any<CancellationToken>());
        await h.Monitor.Received(1).SquareOffAllAsync(ExitReason.ManualKillSwitch, Arg.Any<CancellationToken>());
        await h.KillSwitch.Received(1).ResumeAsync(Arg.Any<CancellationToken>());
    }

    private static Update CreateMessageUpdate(long chatId, string text) => new()
    {
        Id = 1,
        Message = new Message
        {
            Chat = new Chat { Id = chatId },
            From = new User { Id = chatId, Username = "owner" },
            Text = text
        }
    };

    private static Update CreateCallbackUpdate(long userId, string data, int messageId = 1) => new()
    {
        Id = 2,
        CallbackQuery = new CallbackQuery
        {
            Id = $"cb-{messageId}",
            From = new User { Id = userId, Username = "owner" },
            Data = data,
            Message = new Message
            {
                Id = messageId,
                Chat = new Chat { Id = userId }
            }
        }
    };

    private static TestHarness CreateHarness(DateTime? utcNow = null)
    {
        var clock = Substitute.For<IClock>();
        clock.UtcNow.Returns(utcNow ?? new DateTime(2026, 12, 29, 4, 30, 0, DateTimeKind.Utc));

        var telegram = Substitute.For<ITelegramBotMessenger>();
        var orchestrator = Substitute.For<IProposalOrchestrator>();
        var killSwitch = Substitute.For<IKillSwitchService>();
        var health = Substitute.For<IDependencyHealthService>();
        var feedStatus = Substitute.For<IMarketFeedStatus>();
        var monitor = Substitute.For<IPositionMonitor>();
        monitor.OpenPositions.Returns(Array.Empty<PositionState>());
        var redis = Substitute.For<IRedisStateService>();
        var vix = Substitute.For<IVixProvider>();
        vix.CurrentVix.Returns(12.66m);
        vix.Vix5DaySlope.Returns(-1.50m);
        vix.RegimeLabel.Returns("VIX_DECAY");
        var dhanRest = Substitute.For<IDhanRestClient>();
        var scripMaster = Substitute.For<IDhanScripMasterService>();
        scripMaster.AllInstruments.Returns(Array.Empty<ScripInstrument>());
        var proposalRepo = Substitute.For<ITradeProposalRepository>();
        var auditRepo = Substitute.For<IOrderAuditRepository>();
        var marketSync = Substitute.For<IMarketSyncTrigger>();

        var handler = new TelegramUpdateHandler(
            telegram,
            orchestrator,
            killSwitch,
            health,
            feedStatus,
            monitor,
            redis,
            vix,
            dhanRest,
            scripMaster,
            proposalRepo,
            auditRepo,
            marketSync,
            Options.Create(new TradingOptions { ExecutionMode = ExecutionMode.Paper }),
            Options.Create(new TelegramOptions { OwnerChatId = OwnerId }),
            clock,
            NullLogger<TelegramUpdateHandler>.Instance);

        return new TestHarness(handler, telegram, orchestrator, killSwitch, health, monitor, redis, dhanRest, proposalRepo, auditRepo, marketSync);
    }

    private sealed record TestHarness(
        TelegramUpdateHandler Handler,
        ITelegramBotMessenger Telegram,
        IProposalOrchestrator Orchestrator,
        IKillSwitchService KillSwitch,
        IDependencyHealthService HealthService,
        IPositionMonitor Monitor,
        IRedisStateService Redis,
        IDhanRestClient DhanRest,
        ITradeProposalRepository ProposalRepo,
        IOrderAuditRepository AuditRepo,
        IMarketSyncTrigger MarketSync);
}

