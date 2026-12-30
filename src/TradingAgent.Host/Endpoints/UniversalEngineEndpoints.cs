using Microsoft.Extensions.Options;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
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
public sealed record RiskCalcRequest(decimal EntryPremium, decimal? StopPoints, decimal? TargetPrice, int? Lots, string? Underlying);

public static class UniversalEngineEndpoints
{
    private static readonly ConcurrentDictionary<string, (DateTime ExpiresUtc, List<(DateTimeOffset t, decimal p)> Points)> _sparklineCache = new(StringComparer.OrdinalIgnoreCase);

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
            var spotLtp = await redis.GetLtpAsync(tOpt.Value.PrimarySpotSecurityId, ct);
            var bnfLtp = await redis.GetLtpAsync(tOpt.Value.BankNiftySecurityId, ct);
            var session = calendar.GetSession(todayIst);

            return Results.Ok(new
            {
                session,
                isMarketOpen = calendar.IsMarketOpen(now),
                latestCompletedSession = calendar.GetLatestCompletedSession(now).ToString("yyyy-MM-dd"),
                upcomingHolidays = calendar.GetUpcomingHolidays(todayIst, 10),
                indices = new object[]
                {
                    new { symbol = "NIFTY 50", securityId = tOpt.Value.PrimarySpotSecurityId, ltp = spotLtp, provider = "DhanHQ", quality = spotLtp.HasValue ? "Valid" : "Missing" },
                    new { symbol = "BANK NIFTY", securityId = tOpt.Value.BankNiftySecurityId, ltp = bnfLtp, provider = "DhanHQ", quality = bnfLtp.HasValue ? "Valid" : "Missing" },
                    new { symbol = "INDIA VIX", securityId = tOpt.Value.IndiaVixSecurityId, ltp = vix.CurrentVix > 0 ? vix.CurrentVix : (decimal?)null, slope5Day = vix.Vix5DaySlope, regime = vix.RegimeLabel, provider = "DhanHQ", quality = vix.CurrentVix > 0 ? "Valid" : "Missing" }
                },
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
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            var watchlists = await repo.GetWatchlistsAsync(ct);
            var basketOptions = new List<object>
            {
                new { id = "NIFTY50", label = "NIFTY 50 / Equity Universe", count = uOpt.Value.DefaultEquityUniverse.Length },
                new { id = "BANKNIFTY", label = "BANK NIFTY Constituents", count = 12 },
                new { id = "STOCK_BASKET", label = "Configured Stock Basket", count = tOpt.Value.StockBasketSymbols.Length }
            };
            foreach (var wl in watchlists)
            {
                basketOptions.Add(new { id = $"WATCHLIST:{wl.WatchlistId}", label = $"Watchlist: {wl.Name}", watchlistId = (Guid?)wl.WatchlistId, count = wl.ItemCount });
            }

            var selectedKey = string.IsNullOrWhiteSpace(basket) ? "NIFTY50" : basket.Trim();
            Guid? resolvedWlId = watchlistId;
            if (selectedKey.StartsWith("WATCHLIST:", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParse(selectedKey["WATCHLIST:".Length..], out var parsedWl))
            {
                resolvedWlId = parsedWl;
                selectedKey = "WATCHLIST";
            }

            string[] symbols;
            if (selectedKey.Equals("BANKNIFTY", StringComparison.OrdinalIgnoreCase))
            {
                symbols = ["HDFCBANK", "ICICIBANK", "SBIN", "KOTAKBANK", "AXISBANK", "INDUSINDBK", "BANKBARODA", "PNB", "FEDERALBNK", "IDFCFIRSTB", "AUBANK", "CANBK"];
            }
            else if (selectedKey.Equals("STOCK_BASKET", StringComparison.OrdinalIgnoreCase))
            {
                symbols = tOpt.Value.StockBasketSymbols;
            }
            else if (selectedKey.Equals("WATCHLIST", StringComparison.OrdinalIgnoreCase) && resolvedWlId.HasValue)
            {
                var detail = await repo.GetWatchlistDetailAsync(resolvedWlId.Value, ct);
                symbols = detail.Items.Select(i => i.Symbol).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            }
            else
            {
                selectedKey = "NIFTY50";
                symbols = uOpt.Value.DefaultEquityUniverse;
            }

            symbols = symbols.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim().ToUpperInvariant()).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            var mcpBySymbol = new Dictionary<string, NormalizedQuote>(StringComparer.OrdinalIgnoreCase);
            if (symbols.Length > 0 && nseMcp.IsEnabled)
            {
                try
                {
                    var bulk = await nseMcp.GetBulkQuotesAsync(symbols, ct);
                    foreach (var q in bulk) mcpBySymbol[q.Symbol] = q;
                }
                catch { /* Non-fatal; DhanHQ Redis LTP still applies */ }
            }

            var fetchSeries = includeSeries ?? true;
            var seriesSem = new SemaphoreSlim(6, 6);
            var itemTasks = symbols.Select(async sym =>
            {
                mcpBySymbol.TryGetValue(sym, out var mq);
                var scrip = scripMaster.AllInstruments.FirstOrDefault(i =>
                    i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase)
                    && (i.SymbolName.Equals(sym, StringComparison.OrdinalIgnoreCase)
                        || i.TradingSymbol.Equals(sym, StringComparison.OrdinalIgnoreCase)));
                decimal? redisLtp = scrip is not null ? await redis.GetLtpAsync(scrip.SecurityId, ct) : null;
                var liveLtp = redisLtp is > 0m ? redisLtp.Value : mq?.LastTradedPrice;

                var open = mq?.Open is > 0m ? mq.Open : (liveLtp ?? 0m);
                var prevClose = mq?.PreviousClose is > 0m ? mq.PreviousClose : (open > 0m ? open : (liveLtp ?? 0m));
                var high = mq?.High is > 0m ? mq.High : (liveLtp ?? 0m);
                var low = mq?.Low is > 0m ? mq.Low : (liveLtp ?? 0m);
                if (liveLtp is > 0m)
                {
                    if (high <= 0m || liveLtp.Value > high) high = liveLtp.Value;
                    if (low <= 0m || liveLtp.Value < low) low = liveLtp.Value;
                }

                decimal? change = liveLtp is > 0m && prevClose > 0m ? Math.Round(liveLtp.Value - prevClose, 2)
                    : (mq is not null && mq.PreviousClose > 0m ? Math.Round(mq.LastTradedPrice - mq.PreviousClose, 2) : null);
                decimal? changePct = liveLtp is > 0m && prevClose > 0m ? Math.Round((liveLtp.Value - prevClose) / prevClose * 100m, 2) : mq?.ChangePct;
                var provider = redisLtp is > 0m && mq is not null ? "DhanHQ+NSE_MCP"
                    : redisLtp is > 0m ? "DhanHQ"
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
                        catch { /* Leave sparkline empty if history unavailable */ }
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
                watchlistId = resolvedWlId,
                baskets = basketOptions,
                items,
                count = items.Length,
                generatedAtUtc = nowUtc
            });
        });

        read.MapGet("/market/candles/{symbol}", async (string symbol, string? interval, int? days, IScannerDataAccessor data, IClock clock, CancellationToken ct) =>
        {
            var candles = await data.GetHistoricalCandlesAsync(symbol, interval ?? "5m", days ?? 10, ct);
            var tech = SharedTechnicalAnalytics.Compute(candles);
            var vp = candles.Count >= 5 ? VolumeProfileAndSmcAnalytics.ComputeVolumeProfile(candles) : null;
            var smc = candles.Count >= 10 ? VolumeProfileAndSmcAnalytics.DetectSmcStructures(candles, interval ?? "5m") : [];
            return Results.Ok(new { symbol, interval = interval ?? "5m", count = candles.Count, candles, technicals = tech, volumeProfile = vp, smcStructures = smc, generatedAtUtc = clock.UtcNow });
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
            var movers = await data.GetOiMoversAsync(ct);
            return Results.Ok(new { items = movers, count = movers.Count, note = "Price/OI classifications are heuristics; OI includes spreads and hedges.", generatedAtUtc = clock.UtcNow });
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

