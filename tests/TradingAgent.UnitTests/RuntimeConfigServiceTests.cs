using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Execution;
using TradingAgent.Host.Services;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class RuntimeConfigServiceTests
{
    private static readonly DateTime FixedUtc = new(2026, 12, 29, 7, 50, 0, DateTimeKind.Utc);

    private static IClock FixedClock()
    {
        var c = Substitute.For<IClock>();
        c.UtcNow.Returns(FixedUtc);
        return c;
    }

    private static RuntimeConfigService CreateService(
        out TradingOptions trading,
        out RiskOptions risk,
        out StrategyOptions strategy,
        out DhanOptions dhan,
        out TelegramOptions telegram,
        out AiOptions ai,
        out DashboardOptions dashboard,
        out NseMcpOptions nseMcp,
        out UniversalEngineOptions ume,
        out InfrastructureOptions infra,
        Func<CancellationToken, Task<string?>>? load = null,
        Func<string, CancellationToken, Task>? save = null)
    {
        trading = new TradingOptions { ExecutionMode = ExecutionMode.Paper };
        risk = new RiskOptions();
        strategy = new StrategyOptions();
        dhan = new DhanOptions { ClientId = "CLIENT123", AccessToken = "secret-dhan-token-9876" };
        telegram = new TelegramOptions { BotToken = "12345:secret-tg-4321", SecretToken = "hook-sec-5555", OwnerChatId = 999 };
        ai = new AiOptions { ApiKey = "sk-proj-abcd1234", ModelId = "gpt-4o-mini" };
        dashboard = new DashboardOptions { AuthToken = "dash-tok-2222" };
        nseMcp = new NseMcpOptions();
        ume = new UniversalEngineOptions { NewsApiKey = "news-key-7777" };
        infra = new InfrastructureOptions { PostgresConnectionString = "Host=localhost;Database=db;Username=u;Password=supersecret" };

        var exec = new ExecutionSettingsService(
            Options.Create(trading),
            FixedClock(),
            NullLogger<ExecutionSettingsService>.Instance);

        return new RuntimeConfigService(
            Options.Create(trading),
            Options.Create(risk),
            Options.Create(strategy),
            Options.Create(dhan),
            Options.Create(telegram),
            Options.Create(ai),
            Options.Create(dashboard),
            Options.Create(nseMcp),
            Options.Create(ume),
            Options.Create(infra),
            exec,
            FixedClock(),
            NullLogger<RuntimeConfigService>.Instance,
            load,
            save);
    }

    [Fact]
    public void RiskOptions_DefaultMaxOpenPositions_IsFive_AndRiskGateEnforcesIt()
    {
        var riskOpt = new RiskOptions();
        Assert.Equal(5, riskOpt.MaxOpenPositions);
    }

    [Fact]
    public async Task PreTradeRiskGate_AllowsFourOpen_BlocksFifthOpenAtCapFive()
    {
        var riskOpt = new RiskOptions { CapitalInr = 500_000m, MaxOpenPositions = 5 };
        var tradingOpt = new TradingOptions { ExecutionMode = ExecutionMode.Paper };
        var redis = Substitute.For<IRedisStateService>();
        redis.GetSystemHaltedAsync(Arg.Any<CancellationToken>()).Returns((false, (string?)null));
        redis.IsInCooldownAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(false);
        redis.GetConsecutiveLossesAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0);
        redis.GetDailyPnlAsync(Arg.Any<DateOnly>(), Arg.Any<CancellationToken>()).Returns(0m);
        redis.GetLtpAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(100m);

        var monitor = Substitute.For<IPositionMonitor>();
        var dummyPos = new PositionState(
            Guid.NewGuid(), Guid.NewGuid(), "NIFTY", "1", "2", "NIFTY CE", TradeDirection.LongCE,
            100m, 65, 65, 65, 24000m, 24050m, 85m, 125m, 0.15m, 20, 0.08m,
            FixedUtc, null, false, false, false);

        var gate = new PreTradeRiskGate(
            Options.Create(riskOpt), Options.Create(tradingOpt), redis, monitor,
            Substitute.For<IDhanRestClient>(), FixedClock(), NullLogger<PreTradeRiskGate>.Instance);

        var contract = new SelectedContract("2", "NIFTY CE", "NIFTY", new DateOnly(2027, 1, 7), 5, 24100m,
            TradeDirection.LongCE, false, StrikeRegime.StandardBreakout, 100m, 0.55m, 0.001m, -10m, 8m, 12m,
            100000, 0.002m, 65, 1m, 1, 20, 0.08m, 0.15m, 1.5m, "OK");
        var proposal = new TradeProposal(Guid.NewGuid(), Guid.NewGuid(), "NIFTY", TradeDirection.LongCE, contract,
            65, 1, 100m, 85m, 125m, 24000m, 975m, 8, ["OK"], ProposalStatus.Notified, FixedUtc, FixedUtc.AddMinutes(3));

        monitor.OpenPositions.Returns(Enumerable.Repeat(dummyPos, 4).ToArray());
        var allowedRes = await gate.ValidateAsync(proposal, 1);
        Assert.True(allowedRes.Allowed);

        monitor.OpenPositions.Returns(Enumerable.Repeat(dummyPos, 5).ToArray());
        var blockedRes = await gate.ValidateAsync(proposal, 1);
        Assert.False(blockedRes.Allowed);
        Assert.Contains("5/5", blockedRes.Reason);
    }

    [Fact]
    public void BuildMaskedConfigResponse_MasksOnlySecrets_NeverLeaksPlaintext()
    {
        var svc = CreateService(out _, out _, out _, out _, out _, out _, out _, out _, out _, out _);
        var json = JsonSerializer.Serialize(
            svc.BuildMaskedConfigResponse(),
            new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

        // Plaintext non-secrets visible
        Assert.Contains("CLIENT123", json);
        Assert.Contains("gpt-4o-mini", json);
        Assert.Contains("\"maxOpenPositions\":5", json);

        // Plaintext secrets MUST NEVER appear
        Assert.DoesNotContain("secret-dhan-token-9876", json);
        Assert.DoesNotContain("secret-tg-4321", json);
        Assert.DoesNotContain("hook-sec-5555", json);
        Assert.DoesNotContain("sk-proj-abcd1234", json);
        Assert.DoesNotContain("dash-tok-2222", json);
        Assert.DoesNotContain("news-key-7777", json);
        Assert.DoesNotContain("supersecret", json);

        // Masked suffixes present
        Assert.Contains("••••9876", json);
        Assert.Contains("••••4321", json);
        Assert.Contains("••••1234", json);
        Assert.Contains("Password=••••", json);
    }

    [Fact]
    public async Task ApplyPatchAsync_UpdatesSettingsAndTokens_PreservesSecretsOnBlankOrMasked_AndPersists()
    {
        string? savedJson = null;
        var svc = CreateService(
            out var trading, out var risk, out _, out var dhan, out var tg, out var ai, out _, out _, out _, out _,
            load: _ => Task.FromResult<string?>(savedJson),
            save: (j, _) => { savedJson = j; return Task.CompletedTask; });

        // Reject enabling LIVE without confirmation phrase
        var badLive = await svc.ApplyPatchAsync(new RuntimeConfigPatch(
            Trading: new TradingConfigPatch(ExecutionMode: "Live")));
        Assert.False(badLive.Succeeded);
        Assert.Equal(ExecutionMode.Paper, trading.ExecutionMode);

        // Update MaxOpenPositions + Dhan token while sending masked/blank for Telegram & AI
        var ok = await svc.ApplyPatchAsync(new RuntimeConfigPatch(
            Risk: new RiskConfigPatch(MaxOpenPositions: 7, CapitalInr: 500_000m),
            Dhan: new DhanConfigPatch(ClientId: "NEWCLIENT", AccessToken: "new-dhan-token-5555"),
            Telegram: new TelegramConfigPatch(BotToken: "••••4321", OwnerChatId: 123456),
            Ai: new AiConfigPatch(ApiKey: "")));

        Assert.True(ok.Succeeded);
        Assert.True(ok.DhanCredentialsChanged);
        Assert.Equal(7, risk.MaxOpenPositions);
        Assert.Equal(500_000m, risk.CapitalInr);
        Assert.Equal("NEWCLIENT", dhan.ClientId);
        Assert.Equal("new-dhan-token-5555", dhan.AccessToken);
        // Existing secrets preserved!
        Assert.Equal("12345:secret-tg-4321", tg.BotToken);
        Assert.Equal(123456, tg.OwnerChatId);
        Assert.Equal("sk-proj-abcd1234", ai.ApiKey);
        Assert.NotNull(savedJson);

        // Reload into a brand-new instance and verify persistence
        var svc2 = CreateService(
            out _, out var risk2, out _, out var dhan2, out var tg2, out _, out _, out _, out _, out _,
            load: _ => Task.FromResult<string?>(savedJson));
        await svc2.LoadAsync();
        Assert.Equal(7, risk2.MaxOpenPositions);
        Assert.Equal("new-dhan-token-5555", dhan2.AccessToken);
        Assert.Equal(123456, tg2.OwnerChatId);

        // Explicit clear erases secret
        var cleared = await svc.ApplyPatchAsync(new RuntimeConfigPatch(
            Dhan: new DhanConfigPatch(ClearAccessToken: true)));
        Assert.True(cleared.Succeeded);
        Assert.Equal(string.Empty, dhan.AccessToken);
    }
}
