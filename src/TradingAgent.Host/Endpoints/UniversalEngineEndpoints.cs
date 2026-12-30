using Microsoft.Extensions.Options;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;
using TradingAgent.Host.Services;
using TradingAgent.Scanners;

using System.Collections.Concurrent;

namespace TradingAgent.Host.Endpoints;

public sealed record CreateWatchlistRequest(string Name, string? Description = null);
public sealed record AddWatchlistItemRequest(string Symbol, string? ScannerId, string? Direction, decimal ReferencePrice, decimal? StopLoss, decimal? Target1, decimal? Score, string? Provider);
public sealed record RunScannerRequest(string? SessionDateIst = null);
public sealed record RunBacktestRequest(string ScannerId, string Symbol, int LookbackDays = 180);
public sealed record UpdateProviderRequest(bool Enabled, int Priority, bool IsPrimary);
public sealed record UpdateScannerConfigRequest(bool Enabled);
public sealed record ToggleStrategyRequest(bool Enabled);
public sealed record RiskCalcRequest(decimal EntryPremium, decimal? StopPoints, decimal? TargetPrice, int? Lots, string? Underlying);

public static class UniversalEngineEndpoints
{
    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, List<(DateTimeOffset t, decimal p)> Points)> _sparklineCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, byte> _subscribedSecurityIds = new(StringComparer.OrdinalIgnoreCase);

    private static readonly string[] Nifty50Symbols =
    [
        "ADANIENT", "ADANIPORTS", "APOLLOHOSP", "ASIANPAINT", "AXISBANK",
        "BAJAJ-AUTO", "BAJFINANCE", "BAJAJFINSV", "BEL", "BHARTIARTL",
        "BPCL", "BRITANNIA", "CIPLA", "COALINDIA", "DRREDDY",
        "EICHERMOT", "GRASIM", "HCLTECH", "HDFCBANK", "HDFCLIFE",
        "HEROMOTOCO", "HINDALCO", "HINDUNILVR", "ICICIBANK", "INDUSINDBK",
        "INFY", "ITC", "JSWSTEEL", "KOTAKBANK", "LT",
        "M&M", "MARUTI", "NESTLEIND", "NTPC", "ONGC",
        "POWERGRID", "RELIANCE", "SBILIFE", "SBIN", "SHRIRAMFIN",
        "SUNPHARMA", "TATACONSUM", "TATAMOTORS", "TATASTEEL", "TCS",
        "TECHM", "TITAN", "TRENT", "ULTRACEMCO", "WIPRO"
    ];

    private static readonly string[] BankNiftySymbols =
    [
        "HDFCBANK", "ICICIBANK", "SBIN", "KOTAKBANK", "AXISBANK", "INDUSINDBK",
        "BANKBARODA", "PNB", "FEDERALBNK", "IDFCFIRSTB", "AUBANK", "CANBK"
    ];

    private static readonly string[] NiftyItSymbols =
    [
        "TCS", "INFY", "WIPRO", "HCLTECH", "TECHM", "LTIM", "PERSISTENT", "COFORGE", "MPHASIS", "LTTS"
    ];

    public static WebApplication MapUniversalEngineEndpoints(this WebApplication app)
    {
        var read = app.MapGroup("/api/v1").AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: false));
        var write = app.MapGroup("/api/v1").AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: true));

        // --- MARKET ---
        read.MapGet("/market/indices", async (
            IOptions<TradingOptions> tOpt,
            IRedisStateService redis,
            IVixProvider vix,
            ITradingCalendar calendar,
            IClock clock,
            CancellationToken ct) =>
        {
            var now = new DateTimeOffset(clock.UtcNow, TimeSpan.Zero);
            var todayIst = IstTime.TodayIst(now.UtcDateTime);
            var errors = new List<object>();

            decimal? spotLtp = null;
            decimal? bnfLtp = null;
            try
            {
                spotLtp = await redis.GetLtpAsync(tOpt.Value.PrimarySpotSecurityId, ct);
                bnfLtp = await redis.GetLtpAsync(tOpt.Value.BankNiftySecurityId, ct);
            }
            catch (Exception ex)
            {
                errors.Add(new { source = "Redis", message = ex.Message, exceptionType = ex.GetType().Name });
            }

            TradingSessionInfo? session = null;
            bool isMarketOpen = false;
            string latestCompletedSession = todayIst.ToString("yyyy-MM-dd");
            IReadOnlyList<TradingSessionInfo> upcomingHolidays = Array.Empty<TradingSessionInfo>();
            try
            {
                session = calendar.GetSession(todayIst);
                isMarketOpen = calendar.IsMarketOpen(now);
                latestCompletedSession = calendar.GetLatestCompletedSession(now).ToString("yyyy-MM-dd");
                upcomingHolidays = calendar.GetUpcomingHolidays(todayIst, 10);
            }
            catch (Exception ex)
            {
                errors.Add(new { source = "TradingCalendar", message = ex.Message, exceptionType = ex.GetType().Name });
            }

            return Results.Ok(new
            {
                session,
                isMarketOpen,
                latestCompletedSession,
                upcomingHolidays,
                indices = new object[]
                {
                    new { symbol = "NIFTY 50", securityId = tOpt.Value.PrimarySpotSecurityId, ltp = spotLtp, provider = "DhanHQ", quality = spotLtp.HasValue ? "Valid" : "Missing" },
                    new { symbol = "BANK NIFTY", securityId = tOpt.Value.BankNiftySecurityId, ltp = bnfLtp, provider = "DhanHQ", quality = bnfLtp.HasValue ? "Valid" : "Missing" },
                    new { symbol = "INDIA VIX", securityId = tOpt.Value.IndiaVixSecurityId, ltp = vix.CurrentVix > 0 ? vix.CurrentVix : (decimal?)null, slope5Day = vix.Vix5DaySlope, regime = vix.RegimeLabel, provider = "DhanHQ", quality = vix.CurrentVix > 0 ? "Valid" : "Missing" }
                },
                errors,
                error = errors.Count > 0 ? string.Join(" | ", errors.Select(e => e.ToString())) : null,
                generatedAtUtc = now
            });
        });

        read.MapGet("/market/quotes/{symbol}", async (string symbol, IScannerDataAccessor data, IClock clock, CancellationToken ct) =>
        {
            var all = await data.GetEquityQuotesAsync(ct);
            var q = all.FirstOrDefault(x => x.Symbol.Equals(symbol, StringComparison.OrdinalIgnoreCase));
            return q is null
                ? Results.Ok(new { found = false, symbol, quality = "Missing", message = "No live quote available in cache for this symbol.", generatedAtUtc = clock.UtcNow })
                : Results.Ok(new { found = true, quote = q, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/market/quotes", async (string? symbols, IScannerDataAccessor data, IClock clock, CancellationToken ct) =>
        {
            var all = await data.GetEquityQuotesAsync(ct);
            if (!string.IsNullOrWhiteSpace(symbols))
            {
                var set = symbols.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                all = all.Where(q => set.Contains(q.Symbol)).ToList();
            }
            return Results.Ok(new { items = all, count = all.Count, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/market/map", async (
            string? basket,
            Guid? watchlistId,
            bool? includeSeries,
            IOptions<UniversalEngineOptions> uOpt,
            IOptions<TradingOptions> tOpt,
            IUniversalRepository repo,
            IDhanScripMasterService scripMaster,
            IRedisStateService redis,
            INseMcpClient nseMcp,
            IScannerDataAccessor data,
            IMarketFeedSubscriptionManager subscriptionManager,
            IDhanRestClient dhanRest,
            IMarketFeedStatus feedStatus,
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            var errors = new List<object>();
            IReadOnlyList<MarketBasketDto> userBaskets = Array.Empty<MarketBasketDto>();
            IReadOnlyList<WatchlistDto> watchlists = Array.Empty<WatchlistDto>();
            try
            {
                userBaskets = await repo.GetBasketsAsync(ct);
            }
            catch (Exception ex)
            {
                errors.Add(new { source = "PostgreSQL:Baskets", message = ex.Message, exceptionType = ex.GetType().Name });
            }

            try
            {
                watchlists = await repo.GetWatchlistsAsync(ct);
            }
            catch (Exception ex)
            {
                errors.Add(new { source = "PostgreSQL:Watchlists", message = ex.Message, exceptionType = ex.GetType().Name });
            }

            var niftyPool = Nifty50Symbols.Concat(uOpt.Value.DefaultEquityUniverse)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            var basketOptions = new List<object>
            {
                new { id = "NIFTY50", label = "NIFTY 50 (Predefined)", count = niftyPool.Length, kind = "predefined" },
                new { id = "BANKNIFTY", label = "BANK NIFTY (Predefined)", count = BankNiftySymbols.Length, kind = "predefined" },
                new { id = "NIFTYIT", label = "NIFTY IT (Predefined)", count = NiftyItSymbols.Length, kind = "predefined" },
                new { id = "STOCK_BASKET", label = "Configured Stock Basket", count = tOpt.Value.StockBasketSymbols.Length, kind = "predefined" }
            };
            foreach (var b in userBaskets)
            {
                basketOptions.Add(new { id = $"BASKET:{b.BasketId}", label = $"Basket: {b.Name}", basketId = (Guid?)b.BasketId, count = b.Items.Count, kind = "user" });
            }
            foreach (var wl in watchlists)
            {
                basketOptions.Add(new { id = $"WATCHLIST:{wl.WatchlistId}", label = $"Watchlist: {wl.Name}", watchlistId = (Guid?)wl.WatchlistId, count = wl.ItemCount, kind = "watchlist" });
            }

            var selectedKey = string.IsNullOrWhiteSpace(basket) ? "NIFTY50" : basket.Trim();
            Guid? resolvedWlId = watchlistId;
            Guid? resolvedBasketId = null;

            if (selectedKey.StartsWith("BASKET:", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(selectedKey["BASKET:".Length..], out var parsedBasket))
            {
                resolvedBasketId = parsedBasket;
                selectedKey = "BASKET";
            }
            else if (selectedKey.StartsWith("WATCHLIST:", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(selectedKey["WATCHLIST:".Length..], out var parsedWl))
            {
                resolvedWlId = parsedWl;
                selectedKey = "WATCHLIST";
            }

            string[] symbols = [];
            if (selectedKey.Equals("BANKNIFTY", StringComparison.OrdinalIgnoreCase))
            {
                symbols = BankNiftySymbols;
            }
            else if (selectedKey.Equals("NIFTYIT", StringComparison.OrdinalIgnoreCase))
            {
                symbols = NiftyItSymbols;
            }
            else if (selectedKey.Equals("STOCK_BASKET", StringComparison.OrdinalIgnoreCase))
            {
                symbols = tOpt.Value.StockBasketSymbols;
            }
            else if (selectedKey.Equals("BASKET", StringComparison.OrdinalIgnoreCase) && resolvedBasketId.HasValue)
            {
                var ub = userBaskets.FirstOrDefault(x => x.BasketId == resolvedBasketId.Value);
                symbols = ub?.Items.Select(i => i.Symbol).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
            }
            else if (selectedKey.Equals("WATCHLIST", StringComparison.OrdinalIgnoreCase) && resolvedWlId.HasValue)
            {
                try
                {
                    var detail = await repo.GetWatchlistDetailAsync(resolvedWlId.Value, ct);
                    symbols = detail.Items.Select(i => i.Symbol).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
                catch (Exception ex)
                {
                    errors.Add(new { source = "PostgreSQL:WatchlistDetail", message = ex.Message, exceptionType = ex.GetType().Name });
                }
            }
            else
            {
                selectedKey = "NIFTY50";
                symbols = niftyPool;
            }

            symbols = symbols.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim().ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            if (scripMaster.AllInstruments.Count == 0)
            {
                errors.Add(new { source = "DhanScripMaster", message = "DhanHQ Scrip Master has 0 loaded instruments; live SecurityId resolution is unavailable.", exceptionType = "InvalidOperationException" });
            }

            // Resolve scrips, auto-subscribe to DhanHQ live WebSocket feed, and fetch live DhanHQ REST quotes.
            var scripBySymbol = new Dictionary<string, ScripInstrument>(StringComparer.OrdinalIgnoreCase);
            var toSubscribe = new List<(DhanExchangeSegment Segment, string SecurityId)>();
            var allSecurityIds = new List<string>();
            foreach (var sym in symbols)
            {
                var scrip = scripMaster.AllInstruments.FirstOrDefault(i =>
                    i.Exchange.Equals("NSE", StringComparison.OrdinalIgnoreCase)
                    && i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase)
                    && (i.TradingSymbol.Equals(sym, StringComparison.OrdinalIgnoreCase)
                        || i.TradingSymbol.Equals($"{sym}-EQ", StringComparison.OrdinalIgnoreCase)
                        || i.SymbolName.Equals(sym, StringComparison.OrdinalIgnoreCase)));
                if (scrip is not null)
                {
                    scripBySymbol[sym] = scrip;
                    allSecurityIds.Add(scrip.SecurityId);
                    if (!_subscribedSecurityIds.ContainsKey(scrip.SecurityId))
                    {
                        toSubscribe.Add((DhanExchangeSegment.NseEq, scrip.SecurityId));
                    }
                }
            }
            if (toSubscribe.Count > 0)
            {
                try
                {
                    await subscriptionManager.SubscribeAsync(toSubscribe, requestCode: 17, ct);
                    if (feedStatus.IsMarketFeedConnected)
                    {
                        foreach (var item in toSubscribe) _subscribedSecurityIds.TryAdd(item.SecurityId, 1);
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(new { source = "DhanHQ:WebSocketSubscribe", message = ex.Message, exceptionType = ex.GetType().Name });
                }
            }

            IReadOnlyDictionary<string, DhanEquityQuote> dhanQuotes = new Dictionary<string, DhanEquityQuote>(StringComparer.OrdinalIgnoreCase);
            if (allSecurityIds.Count > 0)
            {
                try
                {
                    dhanQuotes = await dhanRest.GetEquityMarketQuotesAsync(allSecurityIds, ct);
                }
                catch (Exception ex)
                {
                    errors.Add(new { source = "DhanHQ:RestQuotes", message = ex.Message, exceptionType = ex.GetType().Name });
                }
            }

            var mcpBySymbol = new Dictionary<string, NormalizedQuote>(StringComparer.OrdinalIgnoreCase);
            if (symbols.Length > 0 && nseMcp.IsEnabled && dhanQuotes.Count < symbols.Length)
            {
                try
                {
                    var bulk = await nseMcp.GetBulkQuotesAsync(symbols, ct);
                    foreach (var q in bulk) mcpBySymbol[q.Symbol] = q;
                }
                catch (Exception ex)
                {
                    errors.Add(new { source = "NSE_MCP:BulkQuotes", message = ex.Message, exceptionType = ex.GetType().Name });
                }
            }

            var fetchSeries = includeSeries ?? true;
            var seriesSem = new SemaphoreSlim(6, 6);
            var itemTasks = symbols.Select(async sym =>
            {
                mcpBySymbol.TryGetValue(sym, out var mq);
                scripBySymbol.TryGetValue(sym, out var scrip);
                DhanEquityQuote? dq = scrip is not null && dhanQuotes.TryGetValue(scrip.SecurityId, out var foundDq) ? foundDq : null;

                decimal? redisLtp = null;
                if (scrip is not null)
                {
                    try
                    {
                        redisLtp = await redis.GetLtpAsync(scrip.SecurityId, ct);
                        if (dq is not null && dq.Ltp > 0m && (!redisLtp.HasValue || redisLtp.Value != dq.Ltp))
                        {
                            await redis.SetLtpAsync(scrip.SecurityId, dq.Ltp, ct);
                        }
                    }
                    catch (Exception ex)
                    {
                        lock (errors) { errors.Add(new { source = $"Redis:{sym}", message = ex.Message, exceptionType = ex.GetType().Name }); }
                    }
                }

                // Prefer fresh DhanHQ REST quote when available (never freeze on a stale Redis value),
                // while allowing live WebSocket Redis ticks when REST quote wasn't fetched.
                var liveLtp = dq?.Ltp is > 0m ? dq.Ltp
                    : redisLtp is > 0m ? redisLtp.Value
                    : mq?.LastTradedPrice;

                var open = dq?.Open is > 0m ? dq.Open : (mq?.Open is > 0m ? mq.Open : (liveLtp ?? 0m));
                var prevClose = dq?.PreviousClose is > 0m ? dq.PreviousClose : (mq?.PreviousClose is > 0m ? mq.PreviousClose : (open > 0m ? open : (liveLtp ?? 0m)));
                var high = dq?.High is > 0m ? dq.High : (mq?.High is > 0m ? mq.High : (liveLtp ?? 0m));
                var low = dq?.Low is > 0m ? dq.Low : (mq?.Low is > 0m ? mq.Low : (liveLtp ?? 0m));
                if (liveLtp is > 0m)
                {
                    if (high <= 0m || liveLtp.Value > high) high = liveLtp.Value;
                    if (low <= 0m || liveLtp.Value < low) low = liveLtp.Value;
                }

                decimal? change = liveLtp is > 0m && prevClose > 0m ? Math.Round(liveLtp.Value - prevClose, 2)
                    : (mq is not null && mq.PreviousClose > 0m ? Math.Round(mq.LastTradedPrice - mq.PreviousClose, 2) : null);
                decimal? changePct = liveLtp is > 0m && prevClose > 0m ? Math.Round((liveLtp.Value - prevClose) / prevClose * 100m, 2) : mq?.ChangePct;
                var provider = redisLtp is > 0m || dq is not null
                    ? (mq is not null ? "DhanHQ+NSE_MCP" : "DhanHQ")
                    : mq is not null ? mq.Provider : "Unavailable";
                var quality = liveLtp is > 0m ? "Valid" : "Missing";

                var sparkline = new List<object>();
                if (fetchSeries)
                {
                    List<(DateTimeOffset t, decimal p)> basePoints;
                    if (_sparklineCache.TryGetValue(sym, out var cached) && cached.ExpiresUtc > nowUtc)
                    {
                        basePoints = cached.Points;
                    }
                    else
                    {
                        basePoints = [];
                        await seriesSem.WaitAsync(ct);
                        try
                        {
                            var candles = await data.GetHistoricalCandlesAsync(sym, "1d", 14, ct);
                            foreach (var c in candles.TakeLast(15))
                            {
                                basePoints.Add((c.StartTimeUtc, c.Close));
                            }
                            _sparklineCache[sym] = (nowUtc.AddMinutes(5), basePoints);
                        }
                        catch (Exception ex)
                        {
                            lock (errors) { errors.Add(new { source = $"History:{sym}", message = ex.Message, exceptionType = ex.GetType().Name }); }
                        }
                        finally { seriesSem.Release(); }
                    }

                    foreach (var pt in basePoints)
                    {
                        sparkline.Add(new { t = pt.t, p = pt.p });
                    }
                    if (liveLtp is > 0m && (basePoints.Count == 0 || basePoints[^1].p != liveLtp.Value))
                    {
                        sparkline.Add(new { t = nowUtc, p = liveLtp.Value });
                    }
                }

                return new
                {
                    symbol = sym,
                    securityId = scrip?.SecurityId ?? mq?.InstrumentId ?? sym,
                    ltp = liveLtp,
                    open = open > 0m ? (decimal?)open : null,
                    high = high > 0m ? (decimal?)high : null,
                    low = low > 0m ? (decimal?)low : null,
                    previousClose = prevClose > 0m ? (decimal?)prevClose : null,
                    change,
                    changePct,
                    volume = mq?.Volume,
                    provider,
                    quality,
                    retrievedAtUtc = mq?.RetrievedAtUtc ?? nowUtc,
                    sparkline
                };
            });

            var items = await Task.WhenAll(itemTasks);
            return Results.Ok(new
            {
                basket = selectedKey,
                basketId = resolvedBasketId,
                watchlistId = resolvedWlId,
                baskets = basketOptions,
                items,
                count = items.Length,
                errors,
                error = errors.Count > 0 ? $"{errors.Count} data/provider issue(s) occurred while loading Market Map." : null,
                generatedAtUtc = nowUtc
            });
        });

        read.MapGet("/market/symbols/search", (
            string? q,
            int? limit,
            IDhanScripMasterService scripMaster,
            IOptions<UniversalEngineOptions> uOpt,
            IOptions<TradingOptions> tOpt) =>
        {
            var term = (q ?? string.Empty).Trim();
            var max = Math.Clamp(limit ?? 15, 1, 50);
            if (term.Length == 0)
            {
                var defaults = Nifty50Symbols.Take(max).Select(s =>
                {
                    var scrip = scripMaster.AllInstruments.FirstOrDefault(i =>
                        i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase)
                        && (i.SymbolName.Equals(s, StringComparison.OrdinalIgnoreCase) || i.TradingSymbol.Equals(s, StringComparison.OrdinalIgnoreCase)));
                    return new
                    {
                        symbol = s,
                        tradingSymbol = scrip?.TradingSymbol ?? s,
                        displayName = scrip?.SymbolName ?? s,
                        securityId = scrip?.SecurityId ?? s,
                        exchangeSegment = scrip is not null ? "NSE_EQ" : "NSE_EQ",
                        lotSize = scrip?.LotSize ?? 1
                    };
                }).ToList();
                return Results.Ok(new { items = defaults, count = defaults.Count });
            }

            var termUpper = term.ToUpperInvariant();
            var matches = scripMaster.AllInstruments
                .Where(i => i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase) || i.Segment.Equals("I", StringComparison.OrdinalIgnoreCase))
                .Where(i => i.SymbolName.Contains(termUpper, StringComparison.OrdinalIgnoreCase)
                         || i.TradingSymbol.Contains(termUpper, StringComparison.OrdinalIgnoreCase))
                .OrderBy(i => i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(i => i.TradingSymbol.StartsWith(termUpper, StringComparison.OrdinalIgnoreCase)
                             || i.SymbolName.StartsWith(termUpper, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(i => i.TradingSymbol.Length)
                .GroupBy(i => i.TradingSymbol, StringComparer.OrdinalIgnoreCase)
                .Take(max)
                .Select(g =>
                {
                    var i = g.First();
                    var sym = string.IsNullOrWhiteSpace(i.TradingSymbol) ? i.SymbolName : i.TradingSymbol;
                    return new
                    {
                        symbol = sym.ToUpperInvariant(),
                        tradingSymbol = i.TradingSymbol,
                        displayName = i.SymbolName,
                        securityId = i.SecurityId,
                        exchangeSegment = i.Segment.Equals("I", StringComparison.OrdinalIgnoreCase) ? "IDX_I" : "NSE_EQ",
                        lotSize = i.LotSize
                    };
                })
                .ToList();

            if (matches.Count == 0)
            {
                var fallbackPool = Nifty50Symbols
                    .Concat(BankNiftySymbols)
                    .Concat(NiftyItSymbols)
                    .Concat(uOpt.Value.DefaultEquityUniverse)
                    .Concat(tOpt.Value.StockBasketSymbols)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(s => s.Contains(termUpper, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(s => s.StartsWith(termUpper, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                    .ThenBy(s => s)
                    .Take(max)
                    .Select(s => new
                    {
                        symbol = s.ToUpperInvariant(),
                        tradingSymbol = s.ToUpperInvariant(),
                        displayName = s.ToUpperInvariant(),
                        securityId = s.ToUpperInvariant(),
                        exchangeSegment = "NSE_EQ",
                        lotSize = 1
                    })
                    .ToList();
                return Results.Ok(new { items = fallbackPool, count = fallbackPool.Count });
            }

            return Results.Ok(new { items = matches, count = matches.Count });
        });

        read.MapGet("/market/baskets", async (
            IOptions<UniversalEngineOptions> uOpt,
            IOptions<TradingOptions> tOpt,
            IUniversalRepository repo,
            IClock clock,
            CancellationToken ct) =>
        {
            var niftyPool = Nifty50Symbols.Concat(uOpt.Value.DefaultEquityUniverse).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var predefined = new[]
            {
                new { id = "NIFTY50", name = "NIFTY 50", description = "Predefined NIFTY 50 constituents", symbols = niftyPool },
                new { id = "BANKNIFTY", name = "BANK NIFTY", description = "Predefined BANK NIFTY banking constituents", symbols = BankNiftySymbols },
                new { id = "NIFTYIT", name = "NIFTY IT", description = "Predefined NIFTY IT sector constituents", symbols = NiftyItSymbols },
                new { id = "STOCK_BASKET", name = "Configured Stock Basket", description = "From runtime Trading:StockBasketSymbols", symbols = tOpt.Value.StockBasketSymbols }
            };
            IReadOnlyList<MarketBasketDto> userBaskets = Array.Empty<MarketBasketDto>();
            string? error = null;
            try
            {
                userBaskets = await repo.GetBasketsAsync(ct);
            }
            catch (Exception ex)
            {
                error = $"PostgreSQL Baskets error ({ex.GetType().Name}): {ex.Message}";
            }
            return Results.Ok(new { predefined, userBaskets, error, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/market/baskets", async (CreateBasketRequest body, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Name))
                return Results.BadRequest(new { error = "Basket name is required." });
            var created = await repo.CreateBasketAsync(body.Name, body.Description ?? string.Empty, ct);
            return Results.Created($"/api/v1/market/baskets/{created.BasketId}", new { basket = created, generatedAtUtc = clock.UtcNow });
        });

        write.MapPut("/market/baskets/{basketId:guid}", async (Guid basketId, UpdateBasketRequest body, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Name))
                return Results.BadRequest(new { error = "Basket name is required." });
            var updated = await repo.UpdateBasketAsync(basketId, body.Name, body.Description ?? string.Empty, ct);
            return updated is null ? Results.NotFound(new { error = "Basket not found." }) : Results.Ok(new { basket = updated, generatedAtUtc = clock.UtcNow });
        });

        write.MapDelete("/market/baskets/{basketId:guid}", async (Guid basketId, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var deleted = await repo.DeleteBasketAsync(basketId, ct);
            return deleted ? Results.Ok(new { deleted = true, basketId, generatedAtUtc = clock.UtcNow }) : Results.NotFound(new { error = "Basket not found." });
        });

        write.MapPost("/market/baskets/{basketId:guid}/items", async (
            Guid basketId,
            AddBasketItemRequest body,
            IUniversalRepository repo,
            IDhanScripMasterService scripMaster,
            IMarketFeedSubscriptionManager subscriptionManager,
            IClock clock,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Symbol))
                return Results.BadRequest(new { error = "Symbol is required." });

            var symUpper = body.Symbol.Trim().ToUpperInvariant();
            var scrip = scripMaster.AllInstruments.FirstOrDefault(i =>
                i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase)
                && (i.TradingSymbol.Equals(symUpper, StringComparison.OrdinalIgnoreCase)
                    || i.SymbolName.Equals(symUpper, StringComparison.OrdinalIgnoreCase)));

            var resolvedSymbol = scrip is not null && !string.IsNullOrWhiteSpace(scrip.TradingSymbol)
                ? scrip.TradingSymbol.ToUpperInvariant()
                : symUpper;
            var secId = !string.IsNullOrWhiteSpace(body.SecurityId) ? body.SecurityId! : (scrip?.SecurityId ?? resolvedSymbol);
            var seg = !string.IsNullOrWhiteSpace(body.ExchangeSegment) ? body.ExchangeSegment! : "NSE_EQ";
            var disp = !string.IsNullOrWhiteSpace(body.DisplayName) ? body.DisplayName! : (scrip?.SymbolName ?? resolvedSymbol);

            var added = await repo.AddBasketItemAsync(basketId, resolvedSymbol, secId, seg, disp, ct);
            if (added is null) return Results.BadRequest(new { error = "Invalid symbol." });

            if (scrip is not null && _subscribedSecurityIds.TryAdd(scrip.SecurityId, 1))
            {
                try { await subscriptionManager.SubscribeAsync([(DhanExchangeSegment.NseEq, scrip.SecurityId)], 17, ct); } catch { }
            }

            return Results.Ok(new { item = added, generatedAtUtc = clock.UtcNow });
        });

        write.MapDelete("/market/baskets/{basketId:guid}/items/{itemId:guid}", async (
            Guid basketId,
            Guid itemId,
            IUniversalRepository repo,
            IClock clock,
            CancellationToken ct) =>
        {
            var deleted = await repo.DeleteBasketItemAsync(basketId, itemId, ct);
            return deleted ? Results.Ok(new { deleted = true, itemId, generatedAtUtc = clock.UtcNow }) : Results.NotFound(new { error = "Basket item not found." });
        });

        read.MapGet("/market/candles/{symbol}", async (string symbol, string? interval, int? days, IScannerDataAccessor data, IClock clock, CancellationToken ct) =>
        {
            var tf = interval ?? "5m";
            try
            {
                var candles = await data.GetHistoricalCandlesAsync(symbol, tf, days ?? 10, ct);
                var tech = SharedTechnicalAnalytics.Compute(candles);
                var vp = candles.Count >= 5 ? VolumeProfileAndSmcAnalytics.ComputeVolumeProfile(candles) : null;
                var smc = candles.Count >= 10 ? VolumeProfileAndSmcAnalytics.DetectSmcStructures(candles, tf) : [];
                return Results.Ok(new { symbol, interval = tf, count = candles.Count, candles, technicals = tech, volumeProfile = vp, smcStructures = smc, error = (string?)null, generatedAtUtc = clock.UtcNow });
            }
            catch (Exception ex)
            {
                return Results.Ok(new
                {
                    symbol,
                    interval = tf,
                    count = 0,
                    candles = Array.Empty<object>(),
                    technicals = (object?)null,
                    volumeProfile = (object?)null,
                    smcStructures = Array.Empty<object>(),
                    error = $"{ex.GetType().Name}: {ex.Message}",
                    generatedAtUtc = clock.UtcNow
                });
            }
        });

        read.MapGet("/market/breadth", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            try
            {
                var b = await repo.GetLatestBreadthAsync(ct);
                return Results.Ok(new { available = b is not null, breadth = b, generatedAtUtc = clock.UtcNow });
            }
            catch (Exception ex) { return Results.Ok(new { available = false, error = ex.Message, generatedAtUtc = clock.UtcNow }); }
        });

        read.MapGet("/market/sectors", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            try
            {
                var sectors = await repo.GetLatestSectorsAsync(ct);
                return Results.Ok(new { available = sectors.Count > 0, sectors, generatedAtUtc = clock.UtcNow });
            }
            catch (Exception ex) { return Results.Ok(new { available = false, sectors = Array.Empty<object>(), error = ex.Message, generatedAtUtc = clock.UtcNow }); }
        });

        read.MapGet("/market/movers", async (IScannerDataAccessor data, INseMcpClient nseMcp, IClock clock, CancellationToken ct) =>
        {
            var quotes = await data.GetEquityQuotesAsync(ct);
            var gainers = quotes.OrderByDescending(q => q.ChangePct).Take(10).ToList();
            var losers = quotes.OrderBy(q => q.ChangePct).Take(10).ToList();
            var source = "DhanHQ";

            if (quotes.Count == 0 && nseMcp.IsEnabled)
            {
                var mcp = await nseMcp.GetTopMoversAsync("live", 10, null, ct);
                gainers = mcp.Gainers.ToList();
                losers = mcp.Losers.ToList();
                source = mcp.Source == "live" ? "NSE_MCP_LIVE" : "NSE_MCP_BHAVCOPY";
            }

            return Results.Ok(new { gainers, losers, totalQuotes = quotes.Count, source, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/market/data-health", (IProviderRegistry registry, ITradingCalendar calendar, IClock clock) =>
        {
            var now = new DateTimeOffset(clock.UtcNow, TimeSpan.Zero);
            var providers = registry.GetAllProviders();
            return Results.Ok(new
            {
                providers,
                configuredCount = providers.Count(p => p.IsConfigured),
                healthyCount = providers.Count(p => p.HealthStatus == "HEALTHY"),
                isMarketOpen = calendar.IsMarketOpen(now),
                generatedAtUtc = now
            });
        });

        // --- STRATEGIES (PLUG-AND-PLAY) ---
        read.MapGet("/strategies", (IStrategyRegistry registry, IClock clock) =>
        {
            var strategies = registry.GetStrategies();
            return Results.Ok(new { strategies, count = strategies.Count, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/strategies/{strategyId}/toggle", (
            string strategyId,
            ToggleStrategyRequest body,
            IStrategyRegistry registry,
            IClock clock) =>
        {
            try
            {
                var updated = registry.SetEnabled(strategyId, body.Enabled);
                return Results.Ok(new { strategy = updated, generatedAtUtc = clock.UtcNow });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        // --- UNDERLYING SCORING (FUNDAMENTAL / TECHNICAL / SENTIMENTAL) ---
        read.MapGet("/scores/{symbol}", async (string symbol, IUnderlyingScoringService scoring, IClock clock, CancellationToken ct) =>
        {
            var score = await scoring.GetScoreAsync(symbol, ct);
            return Results.Ok(new { score, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/scores", async (string? symbols, IUnderlyingScoringService scoring, IClock clock, CancellationToken ct) =>
        {
            var list = (symbols ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var items = list.Length == 0
                ? new Dictionary<string, UnderlyingScoreBreakdown>(StringComparer.OrdinalIgnoreCase)
                : await scoring.GetScoresAsync(list, ct);
            return Results.Ok(new { items, count = items.Count, generatedAtUtc = clock.UtcNow });
        });

        // --- SCANNERS ---
        read.MapGet("/scanners", async (IScannerOrchestrator orchestrator, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            IReadOnlyList<ScannerRunRecord> recentRuns = [];
            try { recentRuns = await repo.GetScannerRunsAsync(limit: 40, ct: ct); } catch { /* DB offline */ }

            var scanners = orchestrator.GetScanners().Select(def =>
            {
                var lastRun = recentRuns.FirstOrDefault(r => r.ScannerId.Equals(def.ScannerId, StringComparison.OrdinalIgnoreCase));
                return new
                {
                    def.ScannerId,
                    def.DisplayName,
                    def.Category,
                    def.Description,
                    def.RuleVersion,
                    def.Enabled,
                    def.ScheduleDescription,
                    def.RequiredDatasets,
                    def.RecommendationsOnly,
                    isRunning = orchestrator.GetActiveRunIds().Count > 0 && lastRun?.Status == ScannerRunStatus.Running,
                    lastRun = lastRun is null ? null : new
                    {
                        lastRun.RunId,
                        status = lastRun.Status.ToString(),
                        lastRun.SessionDateIst,
                        lastRun.CandidatesFound,
                        lastRun.CandidatesRejected,
                        lastRun.CompletedAtUtc,
                        lastRun.TriggerSource,
                        issueCount = lastRun.DataQualityIssues.Count
                    }
                };
            }).ToList();

            return Results.Ok(new { scanners, activeRunIds = orchestrator.GetActiveRunIds(), generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/scanners/{scannerId}", async (string scannerId, IScannerOrchestrator orchestrator, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var def = orchestrator.GetScanner(scannerId);
            if (def is null) return Results.NotFound(new { error = $"Scanner '{scannerId}' not found." });
            IReadOnlyList<ScannerRunRecord> runs = [];
            try { runs = await repo.GetScannerRunsAsync(scannerId, 20, ct); } catch { }
            return Results.Ok(new { definition = def, recentRuns = runs, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/scanners/{scannerId}/runs", async (string scannerId, RunScannerRequest? body, IScannerOrchestrator orchestrator, IClock clock, CancellationToken ct) =>
        {
            DateOnly? session = DateOnly.TryParse(body?.SessionDateIst, out var d) ? d : null;
            try
            {
                var run = await orchestrator.RunScannerAsync(scannerId, "manual", session, ct);
                return Results.Ok(new { run, generatedAtUtc = clock.UtcNow });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
        });

        read.MapGet("/scanners/{scannerId}/runs", async (string scannerId, int? limit, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            try
            {
                var runs = await repo.GetScannerRunsAsync(scannerId, limit ?? 20, ct);
                return Results.Ok(new { scannerId, runs, generatedAtUtc = clock.UtcNow });
            }
            catch (Exception ex) { return Results.Ok(new { scannerId, runs = Array.Empty<object>(), error = ex.Message, generatedAtUtc = clock.UtcNow }); }
        });

        read.MapGet("/scanner-runs/{runId:guid}", async (Guid runId, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var run = await repo.GetScannerRunByIdAsync(runId, ct);
            return run is null ? Results.NotFound(new { error = "Run not found." }) : Results.Ok(new { run, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/scanner-runs/{runId:guid}/candidates", async (Guid runId, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var run = await repo.GetScannerRunByIdAsync(runId, ct);
            return run is null ? Results.NotFound(new { error = "Run not found." }) : Results.Ok(new { runId, candidates = run.Candidates, issues = run.DataQualityIssues, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/scanner-candidates/{candidateId:guid}", async (Guid candidateId, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var c = await repo.GetCandidateByIdAsync(candidateId, ct);
            return c is null ? Results.NotFound(new { error = "Candidate not found." }) : Results.Ok(new { candidate = c, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/scanner-candidates/{candidateId:guid}/trade", async (
            Guid candidateId,
            ScannerCandidateTradeRequest? body,
            IUniversalRepository repo,
            IScannerSignalExecutor signalExecutor,
            IClock clock,
            CancellationToken ct) =>
        {
            var c = await repo.GetCandidateByIdAsync(candidateId, ct);
            if (c is null)
                return Results.NotFound(new { error = "Candidate not found." });

            var scannerId = string.IsNullOrWhiteSpace(body?.ScannerId) ? "SCANNER_MANUAL" : body.ScannerId!;
            var result = await signalExecutor.ExecuteOrProposeCandidateAsync(scannerId, c, body?.ForceApproval ?? false, ct);
            return Results.Ok(new { result, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/scanner-runs/{runId:guid}/cancel", (Guid runId, IScannerOrchestrator orchestrator, IClock clock) =>
        {
            var cancelled = orchestrator.CancelRun(runId);
            return Results.Ok(new { runId, cancelled, generatedAtUtc = clock.UtcNow });
        });

        // --- OPTIONS (Extended per §28) ---
        read.MapGet("/options/chain/{underlying}", (string underlying, IOptionChainSnapshotStore oiStore, IClock clock) =>
        {
            var snap = oiStore.GetLatest(underlying);
            return Results.Ok(new { available = snap is not null, snapshot = snap, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/options/analytics/{underlying}", (string underlying, IOptionChainSnapshotStore oiStore, IDhanScripMasterService scripMaster, IOptions<TradingOptions> tOpt, IClock clock) =>
        {
            var snap = oiStore.GetLatest(underlying);
            var lotSize = scripMaster.GetLotSize(underlying, tOpt.Value.DefaultNiftyLotSize);
            if (snap is null) return Results.Ok(new { available = false, underlying, lotSize, generatedAtUtc = clock.UtcNow });

            var ceOi = snap.Strikes.Where(s => s.OptionType == OptionType.Call).Sum(s => s.OpenInterest);
            var peOi = snap.Strikes.Where(s => s.OptionType == OptionType.Put).Sum(s => s.OpenInterest);
            var ceVol = snap.Strikes.Where(s => s.OptionType == OptionType.Call).Sum(s => s.Volume);
            var peVol = snap.Strikes.Where(s => s.OptionType == OptionType.Put).Sum(s => s.Volume);
            return Results.Ok(new
            {
                available = true,
                underlying,
                lotSize,
                expiryDate = snap.ExpiryDate.ToString("yyyy-MM-dd"),
                atmStrike = snap.GetAtmStrike(),
                totalCallOi = ceOi,
                totalPutOi = peOi,
                pcrOi = ceOi > 0 ? Math.Round((decimal)peOi / ceOi, 2) : 0m,
                pcrVolume = ceVol > 0 ? Math.Round((decimal)peVol / ceVol, 2) : 0m,
                capturedAtUtc = snap.CapturedAtUtc,
                note = "PCR and Max Pain are context indicators only, never standalone trade signals.",
                generatedAtUtc = clock.UtcNow
            });
        });

        read.MapGet("/options/pcr/{underlying}", (string underlying, IOptionChainSnapshotStore oiStore, IClock clock) =>
        {
            var snap = oiStore.GetLatest(underlying);
            if (snap is null) return Results.Ok(new { available = false, underlying, generatedAtUtc = clock.UtcNow });
            var ceOi = snap.Strikes.Where(s => s.OptionType == OptionType.Call).Sum(s => s.OpenInterest);
            var peOi = snap.Strikes.Where(s => s.OptionType == OptionType.Put).Sum(s => s.OpenInterest);
            var ceVol = snap.Strikes.Where(s => s.OptionType == OptionType.Call).Sum(s => s.Volume);
            var peVol = snap.Strikes.Where(s => s.OptionType == OptionType.Put).Sum(s => s.Volume);
            return Results.Ok(new
            {
                available = true, underlying,
                pcrOi = ceOi > 0 ? Math.Round((decimal)peOi / ceOi, 2) : 0m,
                pcrVolume = ceVol > 0 ? Math.Round((decimal)peVol / ceVol, 2) : 0m,
                capturedAtUtc = snap.CapturedAtUtc, generatedAtUtc = clock.UtcNow
            });
        });

        read.MapGet("/options/oi-movers", async (IScannerDataAccessor data, IClock clock, CancellationToken ct) =>
        {
            try
            {
                var movers = await data.GetOiMoversAsync(ct);
                return Results.Ok(new { items = movers, count = movers.Count, note = "Price/OI classifications are heuristics; OI includes spreads and hedges.", error = (string?)null, generatedAtUtc = clock.UtcNow });
            }
            catch (Exception ex)
            {
                return Results.Ok(new { items = Array.Empty<object>(), count = 0, note = "Price/OI classifications are heuristics; OI includes spreads and hedges.", error = $"{ex.GetType().Name}: {ex.Message}", generatedAtUtc = clock.UtcNow });
            }
        });

        read.MapGet("/options/greeks/{instrumentId}", (string instrumentId, IOptionChainSnapshotStore oiStore, IOptions<TradingOptions> tOpt, IClock clock) =>
        {
            var snap = oiStore.GetLatest(tOpt.Value.PrimaryUnderlying);
            var strike = snap?.Strikes.FirstOrDefault(s => s.SecurityId == instrumentId);
            return strike is null
                ? Results.NotFound(new { error = "Instrument not found in latest option chain snapshot." })
                : Results.Ok(new { strike.SecurityId, strike.StrikePrice, optionType = strike.OptionType.ToString(), strike.ImpliedVolatility, strike.Greeks, capturedAtUtc = snap!.CapturedAtUtc, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/options/risk-check", (RiskCalcRequest body, ICentralRiskEngine risk, IScannerDataAccessor data, IClock clock) =>
        {
            var lotSize = data.GetCurrentLotSize(body.Underlying ?? data.PrimaryUnderlying);
            var assessment = risk.EvaluateOptionTrade(body.EntryPremium, body.StopPoints, body.TargetPrice, lotSize, body.Lots ?? 1, true, true, true);
            return Results.Ok(new { assessment, generatedAtUtc = clock.UtcNow });
        });

        // --- RECOVERY ---
        read.MapGet("/recovery/candidates", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            try
            {
                var items = await repo.GetCandidatesByScannerAsync("RECOVERY_52W", 50, ct);
                return Results.Ok(new
                {
                    items = items.Select(i => new { i.RunId, sessionDateIst = i.SessionDateIst.ToString("yyyy-MM-dd"), candidate = i.Candidate }).ToList(),
                    generatedAtUtc = clock.UtcNow
                });
            }
            catch (Exception ex) { return Results.Ok(new { items = Array.Empty<object>(), error = ex.Message, generatedAtUtc = clock.UtcNow }); }
        });

        read.MapGet("/recovery/candidates/{symbol}", async (string symbol, IScannerDataAccessor data, IClock clock, CancellationToken ct) =>
        {
            var candles = await data.GetHistoricalCandlesAsync(symbol, "1d", 260, ct);
            var tech = SharedTechnicalAnalytics.Compute(candles);
            var fund = await data.GetFundamentalsAsync(symbol, ct);
            var (score, missing, evidence, provisional) = DerivativesAndBreadthAnalytics.Score52WeekRecovery(fund, tech, null, null);
            return Results.Ok(new { symbol, score, missingFields = missing, evidence, provisional, technicals = tech, fundamentals = fund, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/recovery/scores", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            try
            {
                var items = await repo.GetCandidatesByScannerAsync("RECOVERY_52W", 50, ct);
                return Results.Ok(new
                {
                    scores = items.Select(i => new { i.Candidate.Symbol, i.Candidate.Score, i.Candidate.Stage, i.Candidate.Quality, i.Candidate.DataTimestampUtc }).ToList(),
                    generatedAtUtc = clock.UtcNow
                });
            }
            catch (Exception ex) { return Results.Ok(new { scores = Array.Empty<object>(), error = ex.Message, generatedAtUtc = clock.UtcNow }); }
        });

        // --- INTELLIGENCE / NEWS / MACRO / FII-DII ---
        read.MapGet("/news/latest", async (string? category, string? geography, string? symbol, int? limit, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            try
            {
                var items = await repo.GetNewsAsync(category, geography, limit ?? 60, ct);
                if (!string.IsNullOrWhiteSpace(symbol))
                {
                    var normalized = symbol.Trim().ToUpperInvariant();
                    items = items.Where(n => n.AffectedEntities.Any(e => e.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                        || n.Headline.Contains(normalized, StringComparison.OrdinalIgnoreCase))).ToList();
                }
                return Results.Ok(new { items, count = items.Count, generatedAtUtc = clock.UtcNow });
            }
            catch (Exception ex) { return Results.Ok(new { items = Array.Empty<object>(), count = 0, error = ex.Message, generatedAtUtc = clock.UtcNow }); }
        });

        read.MapGet("/news/events", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var items = await repo.GetNewsAsync(limit: 80, ct: ct);
            var high = items.Where(n => n.Severity >= NewsSeverity.High).ToList();
            return Results.Ok(new { items = high, count = high.Count, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/news/sector-impact", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var items = await repo.GetNewsAsync(limit: 100, ct: ct);
            var impact = items
                .SelectMany(n => n.AffectedSectors.Select(s => new { Sector = s, n.SentimentScore, n.Severity }))
                .GroupBy(x => x.Sector)
                .Select(g => new
                {
                    sector = g.Key,
                    eventCount = g.Count(),
                    avgSentiment = Math.Round(g.Average(x => x.SentimentScore), 1),
                    highSeverityCount = g.Count(x => x.Severity >= NewsSeverity.High)
                })
                .OrderByDescending(x => x.eventCount)
                .ToList();
            return Results.Ok(new { sectors = impact, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/news/geopolitical", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var items = await repo.GetNewsAsync(limit: 100, ct: ct);
            var geo = items.Where(n => n.Category.Contains("Geopolitical", StringComparison.OrdinalIgnoreCase)
                                       || n.Category.Contains("Oil", StringComparison.OrdinalIgnoreCase)
                                       || n.Category.Contains("Tariff", StringComparison.OrdinalIgnoreCase)
                                       || !n.Geography.Equals("India", StringComparison.OrdinalIgnoreCase)).ToList();
            return Results.Ok(new { items = geo, count = geo.Count, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/news/sentiment", async (string? symbol, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var items = await repo.GetNewsAsync(limit: 100, ct: ct);
            if (!string.IsNullOrWhiteSpace(symbol))
            {
                var normalized = symbol.Trim().ToUpperInvariant();
                items = items.Where(n => n.AffectedEntities.Any(e => e.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                    || n.Headline.Contains(normalized, StringComparison.OrdinalIgnoreCase))).ToList();
            }
            var avg = items.Count > 0 ? Math.Round(items.Average(n => n.SentimentScore), 1) : 50m;
            var byGeo = items.GroupBy(n => n.Geography)
                .Select(g => new { geography = g.Key, count = g.Count(), avgSentiment = Math.Round(g.Average(n => n.SentimentScore), 1) })
                .ToList();
            return Results.Ok(new { symbol, overallSentiment = avg, totalEvents = items.Count, byGeography = byGeo,
                evidence = items.Count == 0 ? "INSUFFICIENT_EVIDENCE" : items.Count < 3 ? "LIMITED" : "SUFFICIENT",
                generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/news/sentiment/{symbol}", async (string symbol, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var normalized = symbol.Trim().ToUpperInvariant();
            var items = (await repo.GetNewsAsync(limit: 200, ct: ct))
                .Where(n => n.AffectedEntities.Any(e => e.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                    || n.Headline.Contains(normalized, StringComparison.OrdinalIgnoreCase))).ToList();
            var score = items.Count == 0 ? 50m : Math.Round(items.Average(n => n.SentimentScore), 1);
            return Results.Ok(new { symbol = normalized, sentimentScore = score, eventCount = items.Count,
                impact = score >= 60m ? "POSITIVE" : score <= 40m ? "NEGATIVE" : "NEUTRAL",
                evidence = items.Count == 0 ? "INSUFFICIENT_EVIDENCE" : items.Count < 3 ? "LIMITED" : "SUFFICIENT",
                generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/news/refresh", async (IEnumerable<INewsProvider> providers, IUniversalRepository repo, IProviderRegistry registry, IClock clock, CancellationToken ct) =>
        {
            var total = 0;
            foreach (var p in providers.Where(x => x.IsConfigured))
            {
                var items = await p.FetchLatestAsync(null, ct);
                if (items.Count > 0)
                {
                    await repo.SaveNewsItemsAsync(items, ct);
                    registry.RecordSuccess(p.ProviderId);
                    total += items.Count;
                }
            }
            return Results.Ok(new { ingestedCount = total, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/macro/snapshot", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var snap = await repo.GetLatestMacroSnapshotAsync(ct);
            return Results.Ok(new { available = snap is not null, snapshot = snap, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/macro/refresh", async (IMacroDataProvider macroProvider, IUniversalRepository repo, IProviderRegistry registry, IClock clock, CancellationToken ct) =>
        {
            var snap = await macroProvider.GetLatestMacroAsync(ct);
            if (snap is not null)
            {
                await repo.SaveMacroSnapshotAsync(snap, ct);
                registry.RecordSuccess(macroProvider.ProviderId);
            }
            return Results.Ok(new { available = snap is not null, snapshot = snap, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/flows/fii-dii", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var items = await repo.GetRecentFiiDiiAsync(15, ct);
            return Results.Ok(new
            {
                available = items.Count > 0,
                items,
                note = items.Count == 0 ? "FII/DII provider not configured (missing data stays empty — never estimated)." : null,
                generatedAtUtc = clock.UtcNow
            });
        });

        // --- WATCHLISTS & PERFORMANCE ---
        read.MapGet("/watchlists", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var lists = await repo.GetWatchlistsAsync(ct);
            return Results.Ok(new { items = lists, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/watchlists", async (CreateWatchlistRequest body, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Name)) return Results.BadRequest(new { error = "Watchlist name is required." });
            var created = await repo.CreateWatchlistAsync(body.Name.Trim(), body.Description?.Trim() ?? string.Empty, ct);
            return Results.Ok(new { watchlist = created, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/watchlists/{id:guid}", async (Guid id, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var (wl, items) = await repo.GetWatchlistDetailAsync(id, ct);
            return wl is null ? Results.NotFound(new { error = "Watchlist not found." }) : Results.Ok(new { watchlist = wl, items, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/watchlists/{id:guid}/items", async (Guid id, AddWatchlistItemRequest body, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Symbol) || body.ReferencePrice <= 0)
                return Results.BadRequest(new { error = "Valid symbol and positive referencePrice are required." });
            var item = await repo.AddWatchlistItemAsync(
                id, body.Symbol, body.ScannerId ?? "MANUAL", body.Direction ?? "LONG",
                body.ReferencePrice, body.StopLoss, body.Target1, body.Score, body.Provider ?? "Dashboard", ct);
            return Results.Ok(new { item, generatedAtUtc = clock.UtcNow });
        });

        write.MapDelete("/watchlists/{id:guid}/items/{itemId:guid}", async (Guid id, Guid itemId, IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var deleted = await repo.DeleteWatchlistItemAsync(id, itemId, ct);
            return Results.Ok(new { deleted, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/watchlists/performance", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var items = await repo.GetAllWatchlistItemsAsync(200, ct);
            var byScanner = items.GroupBy(i => i.ScannerId)
                .Select(g => new
                {
                    scannerId = g.Key,
                    count = g.Count(),
                    winners = g.Count(x => (x.ReturnPct ?? 0) > 0),
                    avgReturnPct = Math.Round(g.Average(x => x.ReturnPct ?? 0), 2)
                }).ToList();
            return Results.Ok(new { items, byScanner, totalTracked = items.Count, generatedAtUtc = clock.UtcNow });
        });

        // --- BACKTESTING ---
        read.MapGet("/backtests", async (IUniversalRepository repo, IClock clock, CancellationToken ct) =>
        {
            var runs = await repo.GetBacktestRunsAsync(30, ct);
            return Results.Ok(new { runs, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/backtests/run", async (RunBacktestRequest body, BacktestEngineService engine, IClock clock, CancellationToken ct) =>
        {
            var (result, error) = await engine.RunDetailedAsync(body.ScannerId, body.Symbol, body.LookbackDays, ct);
            return result is null
                ? Results.Ok(new { succeeded = false, error, generatedAtUtc = clock.UtcNow })
                : Results.Ok(new
                {
                    succeeded = true,
                    summary = result.Summary,
                    dataSource = result.DataSource,
                    interval = result.Interval,
                    barsEvaluated = result.BarsEvaluated,
                    trades = result.Trades,
                    equityCurve = result.EquityCurve,
                    generatedAtUtc = clock.UtcNow
                });
        });

        // --- ADMIN: PROVIDERS & SCANNER CONFIGS ---
        read.MapGet("/admin/providers", (IProviderRegistry registry, IClock clock) =>
            Results.Ok(new { providers = registry.GetAllProviders(), generatedAtUtc = clock.UtcNow }));

        read.MapGet("/admin/providers/health", async (IProviderRegistry registry, IClock clock, CancellationToken ct) =>
            Results.Ok(new { providers = await registry.RefreshHealthAsync(ct), generatedAtUtc = clock.UtcNow }));

        write.MapPost("/admin/providers/{id}/test", async (string id, IProviderRegistry registry, IClock clock, CancellationToken ct) =>
        {
            var result = await registry.TestProviderAsync(id, ct);
            return result is null ? Results.NotFound(new { error = $"Provider '{id}' not found." }) : Results.Ok(new { provider = result, generatedAtUtc = clock.UtcNow });
        });

        write.MapPut("/admin/providers/{id}", (string id, UpdateProviderRequest body, IProviderRegistry registry, IClock clock) =>
        {
            registry.UpsertConfiguration(id, body.Enabled, body.Priority, body.IsPrimary);
            return Results.Ok(new { providers = registry.GetAllProviders(), generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/admin/scanner-configurations", (IScannerOrchestrator orchestrator, IClock clock) =>
            Results.Ok(new { scanners = orchestrator.GetScanners(), generatedAtUtc = clock.UtcNow }));

        write.MapPut("/admin/scanner-configurations/{id}", (string id, UpdateScannerConfigRequest body, IScannerOrchestrator orchestrator, IClock clock) =>
        {
            orchestrator.UpdateScannerEnabled(id, body.Enabled);
            return Results.Ok(new { scanner = orchestrator.GetScanner(id), generatedAtUtc = clock.UtcNow });
        });

        return app;
    }
}

public sealed record ScannerCandidateTradeRequest(string? ScannerId = null, bool ForceApproval = false);
public sealed record CreateBasketRequest(string Name, string? Description = null);
public sealed record UpdateBasketRequest(string Name, string? Description = null);
public sealed record AddBasketItemRequest(string Symbol, string? SecurityId = null, string? ExchangeSegment = null, string? DisplayName = null);


