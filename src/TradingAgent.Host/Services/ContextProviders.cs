using TradingAgent.DhanClient;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.MarketData;

namespace TradingAgent.Host.Services;

public sealed class MarketFeedStatusAdapter : IMarketFeedStatus
{
    private readonly DhanMarketFeedWorker _marketWorker;
    private readonly DhanOrderUpdateWorker _orderWorker;

    public MarketFeedStatusAdapter(DhanMarketFeedWorker marketWorker, DhanOrderUpdateWorker orderWorker)
    {
        _marketWorker = marketWorker;
        _orderWorker = orderWorker;
    }

    public bool IsMarketFeedConnected => _marketWorker.IsConnected;
    public bool IsOrderFeedConnected => _orderWorker.IsConnected;
    public DateTime? LastMarketTickAtUtc => _marketWorker.LastTickAtUtc;
    public short? LastMarketDisconnectCode => _marketWorker.LastDisconnectCode;
}

public sealed class PortfolioContextProvider : IPortfolioContextProvider
{
    private readonly IDhanRestClient _dhanRestClient;
    private readonly IRedisStateService _redis;
    private readonly IClock _clock;

    public PortfolioContextProvider(IDhanRestClient dhanRestClient, IRedisStateService redis, IClock clock)
    {
        _dhanRestClient = dhanRestClient;
        _redis = redis;
        _clock = clock;
    }

    public Task<FundLimitSnapshot> GetFundLimitAsync(CancellationToken ct = default) =>
        _dhanRestClient.GetFundLimitAsync(ct);

    public Task<IReadOnlyList<BrokerPosition>> GetOpenPositionsAsync(CancellationToken ct = default) =>
        _dhanRestClient.GetPositionsAsync(ct);

    public async Task<DailyRiskState> GetDailyRiskStateAsync(CancellationToken ct = default)
    {
        var today = IstTime.TodayIst(_clock.UtcNow);
        var pnl = await _redis.GetDailyPnlAsync(today, ct);
        var losses = await _redis.GetConsecutiveLossesAsync(today, ct);
        var (halted, reason) = await _redis.GetSystemHaltedAsync(ct);
        return new DailyRiskState(today, pnl, 0m, losses, halted, reason);
    }
}

public sealed class MarketContextProvider : IMarketContextProvider
{
    private readonly ICandleFeed _candleFeed;
    private readonly IVixProvider _vixProvider;
    private readonly IDhanScripMasterService _scripMaster;
    private readonly IClock _clock;

    public MarketContextProvider(ICandleFeed candleFeed, IVixProvider vixProvider, IDhanScripMasterService scripMaster, IClock clock)
    {
        _candleFeed = candleFeed;
        _vixProvider = vixProvider;
        _scripMaster = scripMaster;
        _clock = clock;
    }

    public Task<MarketContextSnapshot> GetMarketContextAsync(string underlying, CancellationToken ct = default)
    {
        var fut = _scripMaster.GetCurrentMonthFuture(underlying, IstTime.TodayIst(_clock.UtcNow));
        var futSecId = fut?.SecurityId ?? string.Empty;
        var history = _candleFeed.GetHistory(futSecId, Domain.Enums.CandleTimeframe.FiveMinutes);
        var price = history.Count > 0 ? history[^1].Close : 0m;
        var vwap = _candleFeed.GetSessionVwap(futSecId);
        var pctChange = history.Count >= 2 && history[0].Open > 0m
            ? Math.Round((price - history[0].Open) * 100m / history[0].Open, 2)
            : 0m;

        var snapshot = new MarketContextSnapshot(
            pctChange,
            0m,
            price,
            vwap,
            _vixProvider.CurrentVix,
            _vixProvider.Vix5DaySlope,
            _clock.UtcNow);

        return Task.FromResult(snapshot);
    }
}

public sealed class NullNewsContextProvider : INewsContextProvider
{
    public Task<IReadOnlyList<NewsHeadline>> GetRecentHeadlinesAsync(string underlying, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<NewsHeadline>>([]);
}
