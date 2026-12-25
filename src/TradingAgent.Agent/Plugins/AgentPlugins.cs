using System.ComponentModel;
using System.Text.Json;
using Microsoft.SemanticKernel;
using TradingAgent.Domain.Interfaces;

namespace TradingAgent.Agent.Plugins;

public sealed class DhanPortfolioPlugin
{
    private readonly IPortfolioContextProvider _portfolioProvider;

    public DhanPortfolioPlugin(IPortfolioContextProvider portfolioProvider)
    {
        _portfolioProvider = portfolioProvider;
    }

    [KernelFunction("get_portfolio_summary")]
    [Description("Returns available DhanHQ margin, open intraday positions, and today's realized/unrealized P&L.")]
    public async Task<string> GetPortfolioSummaryAsync(CancellationToken ct = default)
    {
        var funds = await _portfolioProvider.GetFundLimitAsync(ct);
        var positions = await _portfolioProvider.GetOpenPositionsAsync(ct);
        var risk = await _portfolioProvider.GetDailyRiskStateAsync(ct);

        return JsonSerializer.Serialize(new
        {
            availableMarginInr = funds.AvailableBalance,
            utilizedMarginInr = funds.UtilizedMargin,
            openPositionCount = positions.Count,
            openPositions = positions.Select(p => new { p.TradingSymbol, p.NetQuantity, p.UnrealizedProfit }),
            dailyRealizedPnlInr = risk.RealizedPnlInr,
            dailyUnrealizedPnlInr = risk.UnrealizedPnlInr,
            consecutiveLosses = risk.ConsecutiveLosses,
            isSystemHalted = risk.IsSystemHalted
        });
    }
}

public sealed class MarketContextPlugin
{
    private readonly IMarketContextProvider _marketContextProvider;

    public MarketContextPlugin(IMarketContextProvider marketContextProvider)
    {
        _marketContextProvider = marketContextProvider;
    }

    [KernelFunction("get_market_context")]
    [Description("Returns Nifty 50 / Bank Nifty intraday % change, Futures VWAP position, and India VIX 5-day slope.")]
    public async Task<string> GetMarketContextAsync(
        [Description("Underlying symbol, e.g. NIFTY")] string underlying = "NIFTY",
        CancellationToken ct = default)
    {
        var ctx = await _marketContextProvider.GetMarketContextAsync(underlying, ct);
        return JsonSerializer.Serialize(new
        {
            underlying,
            niftySpotChangePct = ctx.NiftySpotChangePct,
            bankNiftySpotChangePct = ctx.BankNiftySpotChangePct,
            futuresPrice = ctx.FuturesPrice,
            sessionVwap = ctx.SessionVwap,
            indiaVix = ctx.IndiaVix,
            vix5DaySlope = ctx.Vix5DaySlope
        });
    }
}

public sealed class NewsPlugin
{
    private readonly INewsContextProvider _newsProvider;

    public NewsPlugin(INewsContextProvider newsProvider)
    {
        _newsProvider = newsProvider;
    }

    [KernelFunction("get_recent_news")]
    [Description("Returns recent breaking headlines or NSE corporate announcements relevant to the underlying symbol.")]
    public async Task<string> GetRecentNewsAsync(
        [Description("Underlying symbol, e.g. NIFTY or RELIANCE")] string underlying = "NIFTY",
        CancellationToken ct = default)
    {
        var headlines = await _newsProvider.GetRecentHeadlinesAsync(underlying, ct);
        return JsonSerializer.Serialize(headlines.Take(5));
    }
}
