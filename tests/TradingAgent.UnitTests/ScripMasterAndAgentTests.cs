using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using TradingAgent.Agent;
using TradingAgent.DhanClient;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Infrastructure.Telegram;
using Xunit;

namespace TradingAgent.UnitTests;

public sealed class ScripMasterAndAgentTests
{
    [Fact]
    public void DhanScripMasterService_ParsesCsvAndResolvesCurrentMonthFuture()
    {
        var csv = """
            SEM_EXM_EXCH_ID,SEM_SEGMENT,SEM_SMST_SECURITY_ID,SEM_INSTRUMENT_NAME,SEM_TRADING_SYMBOL,SEM_CUSTOM_SYMBOL,SEM_LOT_UNITS,SEM_EXPIRY_DATE,SEM_STRIKE_PRICE,SEM_OPTION_TYPE,SEM_TICK_SIZE,SM_SYMBOL_NAME
            NSE,D,35001,FUTIDX,NIFTY-Dec2026-FUT,NIFTY DEC FUT,65,2026-12-31 14:30:00,0,XX,0.05,NIFTY
            NSE,D,35002,FUTIDX,NIFTY-Jan2027-FUT,NIFTY JAN FUT,65,2027-01-28 14:30:00,0,XX,0.05,NIFTY
            NSE,D,42528,OPTIDX,NIFTY-31Dec2026-25800-CE,NIFTY 31 DEC 25800 CALL,65,2026-12-31 14:30:00,25800,CE,0.05,NIFTY
            """;

        var svc = new DhanScripMasterService(new HttpClient(), Options.Create(new DhanOptions()), SystemClock.Instance, NullLogger<DhanScripMasterService>.Instance);
        svc.LoadFromCsv(csv);

        var fut = svc.GetCurrentMonthFuture("NIFTY", new DateOnly(2026, 12, 25));
        Assert.NotNull(fut);
        Assert.Equal("35001", fut!.SecurityId);
        Assert.Equal(65, svc.GetLotSize("NIFTY", 50));

        var opt = svc.GetOptionContract("NIFTY", new DateOnly(2026, 12, 31), 25800m, OptionType.Call);
        Assert.NotNull(opt);
        Assert.Equal("42528", opt!.SecurityId);
    }

    [Fact]
    public void DhanRestClient_ParsesOfficialOptionChainJson()
    {
        var json = """
            {
              "data": {
                "last_price": 25812.4,
                "oc": {
                  "25800.000000": {
                    "ce": {
                      "average_price": 138.6,
                      "greeks": { "delta": 0.52, "theta": -14.8, "gamma": 0.0011, "vega": 12.6 },
                      "implied_volatility": 13.7,
                      "last_price": 140.2,
                      "oi": 6234500,
                      "previous_close_price": 151.3,
                      "previous_oi": 5987000,
                      "security_id": 42528,
                      "top_ask_price": 140.3,
                      "top_ask_quantity": 750,
                      "top_bid_price": 140.1,
                      "top_bid_quantity": 1125,
                      "volume": 112345000
                    }
                  }
                }
              },
              "status": "success"
            }
            """;

        using var doc = JsonDocument.Parse(json);
        var snap = DhanRestClient.ParseOptionChainJson(doc.RootElement, "NIFTY", "13", "IDX_I", new DateOnly(2026, 12, 31), DateTime.UtcNow);

        Assert.Equal(25812.4m, snap.UnderlyingLastPrice);
        var leg = Assert.Single(snap.Strikes);
        Assert.Equal("42528", leg.SecurityId);
        Assert.Equal(0.52m, leg.Greeks!.Delta);
        Assert.True(leg.BidAskSpreadPct < 0.005m);
    }

    [Fact]
    public void DhanRestClient_ParsesChartTimestampsAsEpochSecondsMillisecondsAndIst()
    {
        var json = """
            {
              "timestamp": [1735689600, "1735689660", 1735689720000, "2025-01-01T05:33:00+05:30", "2025-01-01 05:34:00", "invalid"],
              "open": [1, 2, 3, 4, 5, 6],
              "high": [2, 3, 4, 5, 6, 7],
              "low": [0, 1, 2, 3, 4, 5],
              "close": [1, 2, 3, 4, 5, 6],
              "volume": [10, 20, 30, 40, 50, 60]
            }
            """;

        using var doc = JsonDocument.Parse(json);
        var candles = DhanRestClient.ParseChartArrays(doc.RootElement, "13", CandleTimeframe.OneMinute);

        Assert.Equal(5, candles.Count);
        Assert.Equal(DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 0, 0), DateTimeKind.Utc), candles[0].OpenTimeUtc);
        Assert.Equal(DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 1, 0), DateTimeKind.Utc), candles[1].OpenTimeUtc);
        Assert.Equal(DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 2, 0), DateTimeKind.Utc), candles[2].OpenTimeUtc);
        Assert.Equal(DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 3, 0), DateTimeKind.Utc), candles[3].OpenTimeUtc);
        Assert.Equal(DateTime.SpecifyKind(new DateTime(2025, 1, 1, 0, 4, 0), DateTimeKind.Utc), candles[4].OpenTimeUtc);
    }

    [Fact]
    public void DhanOrderUpdateWorker_ParsesFillNotification()
    {
        var json = """
            {
              "Data": {
                "orderNo": "11223344",
                "correlationId": "abc123",
                "securityId": "42528",
                "txnType": "B",
                "status": "TRADED",
                "avgTradedPrice": 182.5,
                "filledQty": 130,
                "remainingQuantity": 0
              }
            }
            """;

        var evt = DhanOrderUpdateWorker.ParseOrderUpdateJson(json, DateTime.UtcNow);
        Assert.NotNull(evt);
        Assert.Equal("11223344", evt!.BrokerOrderId);
        Assert.Equal(BrokerOrderStatus.Traded, evt.Status);
        Assert.Equal(182.5m, evt.AverageTradedPrice);
        Assert.Equal(130, evt.FilledQuantity);
    }

    [Fact]
    public void DhanOrderUpdateWorker_DecodesBinaryDisconnectPackets_AndTrimsNullTerminators()
    {
        // 5-byte binary disconnect packet from wss://api-order-update.dhan.co: [50, 10, 0, 0x28, 0x03] => code 808
        byte[] orderUpdateDisconnect = [0x32, 0x0A, 0x00, 0x28, 0x03];
        Assert.True(DhanOrderUpdateWorker.TryParseBinaryDisconnectCode(orderUpdateDisconnect, out var code808));
        Assert.Equal((short)808, code808);

        // 10-byte binary disconnect packet: code 807 at offset 8..9
        byte[] marketDisconnect = [0x32, 0x0A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x27, 0x03];
        Assert.True(DhanOrderUpdateWorker.TryParseBinaryDisconnectCode(marketDisconnect, out var code807));
        Assert.Equal((short)807, code807);

        Assert.False(DhanOrderUpdateWorker.TryParseBinaryDisconnectCode([0x7B, 0x22, 0x44, 0x61, 0x74], out _));

        var nullPadded = "{\"Data\":{\"orderNo\":\"9988\",\"securityId\":\"42528\",\"txnType\":\"S\",\"status\":\"TRADED\",\"avgTradedPrice\":100.0,\"filledQty\":65,\"remainingQuantity\":0}}\0";
        var evt = DhanOrderUpdateWorker.ParseOrderUpdateJson(nullPadded, DateTime.UtcNow);
        Assert.NotNull(evt);
        Assert.Equal("9988", evt!.BrokerOrderId);
    }

    [Fact]
    public void SemanticKernelAgent_ParsesMarkdownFencedJson_AndFallsBackWhenNoKey()
    {
        var fenced = """
            ```json
            {
              "approvedForNotification": true,
              "confidenceScore": 9,
              "summaryRationale": ["Bullet 1", "Bullet 2", "Bullet 3"]
            }
            ```
            """;

        var parsed = SemanticKernelEnrichmentAgent.ParseStructuredResponse(fenced);
        Assert.NotNull(parsed);
        Assert.Equal(9, parsed!.ConfidenceScore);
        Assert.Equal(3, parsed.SummaryRationale.Count);
        Assert.False(parsed.UsedFallback);
    }

    [Fact]
    public async Task SemanticKernelAgent_UsesDeterministicFallback_WhenApiKeyMissing()
    {
        var agent = new SemanticKernelEnrichmentAgent(
            Options.Create(new AiOptions { Enabled = true, ApiKey = "" }),
            Substitute.For<IPortfolioContextProvider>(),
            Substitute.For<IMarketContextProvider>(),
            Substitute.For<INewsContextProvider>(),
            NullLogger<SemanticKernelEnrichmentAgent>.Instance);

        var signal = new SignalEvent(Guid.NewGuid(), "VSqueeze", "NIFTY", "FUT", TradeDirection.LongCE, 25800m, 25750m, 25760m, 25770m, 25780m, 25790m, 4, 0.85m, 2.2m, 25m, 14m, -1.2m, "Call OI unwound", DateTime.UtcNow);
        var contract = new SelectedContract("42528", "NIFTY 25800 CE", "NIFTY", new DateOnly(2026, 12, 31), 5, 25800m, TradeDirection.LongCE, false, StrikeRegime.VixDecay, 180m, 0.64m, 0.0011m, -12m, 10m, 14m, 200_000, 0.002m, 65, 1.5m, 2, 15, 0.07m, 0.15m, 1.25m, "ITM-1/2");

        var res = await agent.EnrichAsync(signal, contract);
        Assert.True(res.UsedFallback);
        Assert.True(res.ApprovedForNotification);
        Assert.Equal(3, res.SummaryRationale.Count);
    }

    [Fact]
    public void TelegramHitlService_FormatsCardAndParsesCallback()
    {
        var id = Guid.NewGuid();
        var parsed = TelegramHitlService.ParseCallbackData($"HALF:{id}");
        Assert.NotNull(parsed);
        Assert.Equal("HALF", parsed!.Value.Action);
        Assert.Equal(id, parsed.Value.ProposalId);

        var contract = new SelectedContract("42528", "NIFTY 25750 PE (ITM-1)", "NIFTY", new DateOnly(2026, 12, 31), 5, 25750m, TradeDirection.ShortPE, false, StrikeRegime.VixDecay, 182.5m, -0.64m, 0.0011m, -12m, 10m, 14m, 200_000, 0.002m, 65, 1.5m, 2, 15, 0.07m, 0.15m, 1.25m, "ITM-1/2 (VIX-Decay Protection)");
        var proposal = new TradeProposal(id, Guid.NewGuid(), "NIFTY", TradeDirection.ShortPE, contract, 130, 2, 182.5m, 155.1m, 216.7m, 25820m, 3562m, 8, ["4-bar breakdown", "Put OI unwinding"], ProposalStatus.Notified, DateTime.UtcNow, DateTime.UtcNow.AddMinutes(3));
        var card = TelegramHitlService.FormatProposalCard(proposal, 245_000m, 0m);

        Assert.Contains("[BUY PE]", card);
        Assert.Contains("NIFTY 25750 PE", card);
        Assert.Contains("Score: 8/10", card);
    }
}
