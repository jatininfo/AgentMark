using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TradingAgent.Analytics;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;
using TradingAgent.Host.Services;
using TradingAgent.Host.Workers;
using TradingAgent.Intelligence;
using TradingAgent.Scanners;
using TradingAgent.Strategies;

namespace TradingAgent.Host.Endpoints;

public sealed record ProposalDecisionRequest(string Action);
public sealed record KillSwitchRequest(string? Reason = null);
public sealed record PositionProtectionRequest(decimal? StopLoss = null, decimal? Target = null);
public sealed record LoginRequest(string Token);
public sealed record UpdateExecutionSettingsRequest(
    string? ExecutionMode = null,
    bool? AutoExecuteInPaperMode = null,
    bool? AutoExecuteInLiveMode = null,
    bool? AutoExecuteScannerSignals = null,
    bool? NotifyTelegramOnAllSignals = null,
    string? ConfirmLivePhrase = null);

public static class DashboardEndpoints
{
    private static readonly JsonSerializerOptions SseJsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly object FundsCacheLock = new();
    private static (DateTime ExpiresAtUtc, FundLimitSnapshot Snapshot)? _cachedFunds;

    public static WebApplication MapDashboardEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api/v1");

        // Auth endpoints (always public so UI can detect auth mode and log in).
        api.MapGet("/auth/status", (HttpRequest req, IOptions<DashboardOptions> opt, IClock clock) =>
        {
            var dashboardOpt = opt.Value;
            return Results.Ok(new
            {
                authRequired = DashboardAuth.IsConfigured(dashboardOpt),
                requireAuthForReads = DashboardAuth.IsConfigured(dashboardOpt) && dashboardOpt.RequireAuthForReads,
                authenticated = DashboardAuth.IsAuthorized(req, dashboardOpt),
                generatedAtUtc = clock.UtcNow
            });
        });

        api.MapPost("/auth/login", (LoginRequest body, HttpResponse res, IOptions<DashboardOptions> opt, IClock clock) =>
        {
            var dashboardOpt = opt.Value;
            if (!DashboardAuth.IsConfigured(dashboardOpt))
            {
                return Results.Ok(new { authenticated = true, authRequired = false, generatedAtUtc = clock.UtcNow });
            }

            if (!DashboardAuth.ValidateToken(body.Token, dashboardOpt.AuthToken))
            {
                return Results.Json(new { error = "Invalid access token.", generatedAtUtc = clock.UtcNow },
                    statusCode: StatusCodes.Status401Unauthorized);
            }

            res.Cookies.Append(DashboardAuth.CookieName, body.Token.Trim(), new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = res.HttpContext.Request.IsHttps,
                MaxAge = TimeSpan.FromDays(7),
                Path = "/"
            });

            return Results.Ok(new { authenticated = true, authRequired = true, generatedAtUtc = clock.UtcNow });
        });

        api.MapPost("/auth/logout", (HttpResponse res, IClock clock) =>
        {
            res.Cookies.Delete(DashboardAuth.CookieName, new CookieOptions { Path = "/" });
            return Results.Ok(new { authenticated = false, generatedAtUtc = clock.UtcNow });
        });

        // Read endpoints (protected when Dashboard:AuthToken is set and RequireAuthForReads=true).
        var read = api.MapGroup("").AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: false));

        read.MapGet("/overview", async (
            IOptions<TradingOptions> tradingOpt,
            IOptions<RiskOptions> riskOpt,
            IOptions<StrategyOptions> strategyOpt,
            IOptions<AiOptions> aiOpt,
            IOptions<TelegramOptions> tgOpt,
            IExecutionSettingsService execSettings,
            IMarketFeedStatus feedStatus,
            IPositionMonitor monitor,
            IPositionRepository positionRepo,
            ITradeProposalRepository proposalRepo,
            IStrategySignalLogRepository signalRepo,
            IDhanScripMasterService scripMaster,
            ICandleFeed candleFeed,
            IOptionChainSnapshotStore oiStore,
            IRedisStateService redis,
            IVixProvider vix,
             IPortfolioService portfolioService,
            IClock clock,
            CancellationToken ct) =>
        {
            var payload = await BuildOverviewAsync(
                tradingOpt.Value, riskOpt.Value, strategyOpt.Value, aiOpt.Value, tgOpt.Value,
                execSettings.Current, feedStatus, monitor, positionRepo, proposalRepo, signalRepo,
                 scripMaster, candleFeed, oiStore, redis, vix, portfolioService, clock, ct);
            return Results.Ok(payload);
        });

        read.MapGet("/health", async (IDependencyHealthService healthService, bool? refresh, CancellationToken ct) =>
        {
            var report = await healthService.CheckAllAsync(bypassCache: refresh == true, ct);
            return Results.Ok(new
            {
                status = report.Status,
                executionMode = report.ExecutionMode,
                checkedAtUtc = report.Utc,
                dependencies = report.Dependencies.Select(kv => new
                {
                    name = kv.Key,
                    status = kv.Value.Status,
                    critical = kv.Value.Critical,
                    latencyMs = kv.Value.LatencyMs,
                    detail = kv.Value.Detail
                }).ToList()
            });
        });

        read.MapGet("/version", (IHostEnvironment env, IClock clock) =>
        {
            return Results.Ok(ServiceVersionProvider.GetSnapshot(env.EnvironmentName, clock.UtcNow));
        });

        read.MapGet("/positions", async (
            int? limit,
            IPositionMonitor monitor,
            IPositionRepository positionRepo,
            IRedisStateService redis,
            IClock clock,
             IPortfolioService portfolioService,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            var openList = new List<object>();
            decimal totalUnrealized = 0m;
            decimal totalOpenTradePnl = 0m;
             var portfolioSummaries = new List<PortfolioSummary>();
             foreach (var portfolio in await portfolioService.GetPortfoliosAsync("default", ct))
             {
                 try { portfolioSummaries.Add(await portfolioService.GetSummaryAsync(portfolio.PortfolioId, "default", ct)); }
                 catch { }
             }

            foreach (var p in monitor.OpenPositions)
            {
                var memLtp = monitor.GetLastLtp(p.OptionSecurityId);
                var ltp = memLtp ?? await redis.GetLtpAsync(p.OptionSecurityId, ct);
                var lastTickUtc = monitor.GetLastTickUtc(p.OptionSecurityId);
                var ltpAgeSec = lastTickUtc.HasValue ? Math.Round(Math.Max(0, (nowUtc - lastTickUtc.Value).TotalSeconds), 0) : (double?)null;
                var currentPx = ltp ?? p.EntryPrice;
                var isShortSpot = p.Target1Price > 0m && p.HardSlPrice > 0m && p.Target1Price < p.HardSlPrice;
                var signedDelta = isShortSpot ? p.EntryPrice - currentPx : currentPx - p.EntryPrice;
                var unrealized = signedDelta * p.RemainingQuantity;
                var retPct = p.EntryPrice > 0m ? signedDelta / p.EntryPrice * 100m : 0m;
                var elapsedMin = Math.Max(0, (nowUtc - p.OpenedAtUtc).TotalMinutes);
                var timeStopPct = p.TimeStopMinutes > 0 ? Math.Min(100, elapsedMin / p.TimeStopMinutes * 100) : 0;
                totalUnrealized += unrealized;
                 totalOpenTradePnl += unrealized + p.RealizedPnlInr;

                openList.Add(new
                {
                    p.PositionId,
                     p.PortfolioId,
                    p.ProposalId,
                    p.Underlying,
                    p.FuturesSecurityId,
                    p.OptionSecurityId,
                    p.TradingSymbol,
                    direction = p.Direction.ToString(),
                    p.EntryPrice,
                    currentLtp = currentPx,
                    hasLiveLtp = ltp.HasValue && lastTickUtc.HasValue,
                    ltpUpdatedAtUtc = lastTickUtc,
                    ltpAgeSeconds = ltpAgeSec,
                    p.InitialQuantity,
                    p.RemainingQuantity,
                    p.LotSize,
                    lotsRemaining = p.RemainingQuantity / Math.Max(1, p.LotSize),
                    unrealizedPnlInr = Math.Round(unrealized, 2),
                     tradePnlInr = Math.Round(unrealized + p.RealizedPnlInr, 2),
                    returnPct = Math.Round(retPct, 2),
                    p.StructuralSlFutures,
                    p.SessionVwapAtEntry,
                    p.HardSlPrice,
                    p.Target1Price,
                    p.HardSlPct,
                    p.TimeStopMinutes,
                    p.TimeStopTargetPct,
                    elapsedMinutes = Math.Round(elapsedMin, 1),
                    timeStopProgressPct = Math.Round(timeStopPct, 1),
                    p.BrokerHardSlOrderId,
                    p.IsTarget1Hit,
                    p.IsBreakevenMoved,
                    p.RealizedPnlInr,
                    p.StrategyName,
                    p.ExecutionMode,
                    p.MaxFavorableExcursionPct,
                    p.MaxAdverseExcursionPct,
                    p.MaxRiskInr,
                    p.OpenedAtUtc
                });
            }

            IReadOnlyList<PositionState> allRecent = [];
            string? dbError = null;
            try
            {
                allRecent = await positionRepo.GetRecentAsync(Math.Clamp(limit ?? 100, 1, 500), ct);
            }
            catch (Exception ex)
            {
                dbError = Truncate(ex.Message);
            }

            var closed = allRecent.Where(x => x.IsClosed).OrderByDescending(x => x.ClosedAtUtc ?? x.OpenedAtUtc).ToList();
            var stats = ComputeTradeStats(closed);

            return Results.Ok(new
            {
                openPositions = openList,
                totalUnrealizedPnlInr = Math.Round(totalUnrealized, 2),
                 totalOpenTradePnlInr = Math.Round(totalOpenTradePnl, 2),
                closedPositions = closed.Select(p => new
                {
                    p.PositionId,
                     p.PortfolioId,
                    p.ProposalId,
                    p.Underlying,
                    p.TradingSymbol,
                    direction = p.Direction.ToString(),
                    p.EntryPrice,
                    p.ExitPrice,
                    p.InitialQuantity,
                    p.LotSize,
                    p.HardSlPrice,
                    p.Target1Price,
                    p.IsTarget1Hit,
                    p.IsBreakevenMoved,
                    p.RealizedPnlInr,
                    p.StrategyName,
                    p.ExecutionMode,
                    p.MaxFavorableExcursionPct,
                    p.MaxAdverseExcursionPct,
                    exitReason = p.ExitReason.ToString(),
                    p.OpenedAtUtc,
                    p.ClosedAtUtc,
                    durationMinutes = p.ClosedAtUtc.HasValue
                        ? Math.Round(Math.Max(0, (p.ClosedAtUtc.Value - p.OpenedAtUtc).TotalMinutes), 1)
                        : (double?)null
                }).ToList(),
                stats,
                 portfolioSummaries,
                dbError,
                generatedAtUtc = nowUtc
            });
        });

        read.MapGet("/proposals", async (
            int? limit,
            string? status,
            ITradeProposalRepository proposalRepo,
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            IReadOnlyList<TradeProposal> proposals = [];
            string? dbError = null;
            try
            {
                proposals = await proposalRepo.GetRecentAsync(Math.Clamp(limit ?? 50, 1, 200), ct);
            }
            catch (Exception ex)
            {
                dbError = Truncate(ex.Message);
            }

            var statusBreakdown = proposals
                .GroupBy(p => p.Status.ToString())
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            IEnumerable<TradeProposal> filtered = proposals;
            if (!string.IsNullOrWhiteSpace(status) && !status.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(p => p.Status.ToString().Equals(status, StringComparison.OrdinalIgnoreCase));
            }

            var items = filtered.Select(p =>
            {
                var remainingSec = Math.Max(0, (int)Math.Ceiling((p.ExpiresAtUtc - nowUtc).TotalSeconds));
                var totalTtlSec = Math.Max(1, (int)Math.Ceiling((p.ExpiresAtUtc - p.CreatedAtUtc).TotalSeconds));
                return new
                {
                    p.ProposalId,
                    p.SignalId,
                    p.Underlying,
                    direction = p.Direction.ToString(),
                    contract = new
                    {
                        p.Contract.SecurityId,
                        p.Contract.TradingSymbol,
                        expiryDate = p.Contract.ExpiryDate.ToString("yyyy-MM-dd"),
                        p.Contract.TradingDaysToExpiry,
                        p.Contract.StrikePrice,
                        p.Contract.UseNextWeeklyExpiry,
                        regime = p.Contract.Regime.ToString(),
                        p.Contract.Ltp,
                        p.Contract.Delta,
                        p.Contract.Gamma,
                        p.Contract.Theta,
                        p.Contract.Vega,
                        p.Contract.ImpliedVolatility,
                        p.Contract.OpenInterest,
                        p.Contract.BidAskSpreadPct,
                        p.Contract.LotSize,
                        p.Contract.EfficiencyScore,
                        p.Contract.RecommendedLots,
                        p.Contract.TimeStopMinutes,
                        p.Contract.TimeStopTargetPct,
                        p.Contract.HardSlPct,
                        p.Contract.TargetOneRrRatio,
                        p.Contract.SelectionReason
                    },
                    p.Quantity,
                    p.Lots,
                    p.EntryPrice,
                    p.HardSlPrice,
                    p.Target1Price,
                    p.StructuralSlFutures,
                    p.MaxRiskInr,
                     p.AiConfidenceScore,
                     aiApprovalMode = p.AiApprovalMode.ToString(),
                     p.AiCalibratedScore,
                     p.AiMinimumScore,
                     p.AiApprovedForExecution,
                     p.AiUsedFallback,
                     aiAlignment = p.AiAlignment.ToString(),
                     p.AiDisagreement,
                     p.AiHistoricalSampleCount,
                     p.AiGateAllowed,
                     p.AiGateReason,
                    p.AiRationale,
                    status = p.Status.ToString(),
                    isActionable = p.Status == ProposalStatus.Notified && p.ExpiresAtUtc > nowUtc,
                    remainingSeconds = p.Status == ProposalStatus.Notified ? remainingSec : 0,
                    totalTtlSeconds = totalTtlSec,
                    p.CreatedAtUtc,
                    p.ExpiresAtUtc,
                    p.DecidedAtUtc,
                    p.DecisionNotes,
                    p.TelegramMessageId
                };
            }).ToList();

            return Results.Ok(new
            {
                items,
                statusBreakdown,
                pendingCount = proposals.Count(p => p.Status == ProposalStatus.Notified && p.ExpiresAtUtc > nowUtc),
                dbError,
                generatedAtUtc = nowUtc
            });
        });

        read.MapGet("/orders", async (
            int? limit,
            IExecutionSettingsService execSettings,
            IDhanRestClient dhanRest,
            IOrderAuditRepository auditRepo,
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            var mode = execSettings.Current.ExecutionMode;

            IReadOnlyList<OrderUpdateEvent> brokerOrders = [];
            string? brokerError = null;
            if (mode == ExecutionMode.Live)
            {
                try
                {
                    brokerOrders = await dhanRest.GetOrderBookAsync(ct);
                }
                catch (Exception ex)
                {
                    brokerError = Truncate(ex.Message);
                }
            }

            IReadOnlyList<OrderAuditRecord> audits = [];
            string? dbError = null;
            try
            {
                audits = await auditRepo.GetRecentAsync(Math.Clamp(limit ?? 100, 1, 500), ct);
            }
            catch (Exception ex)
            {
                dbError = Truncate(ex.Message);
            }

            var statusBreakdown = audits
                .GroupBy(a => a.Status.ToString())
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

            return Results.Ok(new
            {
                executionMode = mode.ToString().ToUpperInvariant(),
                brokerOrders = brokerOrders.Select(o => new
                {
                    o.BrokerOrderId,
                    o.CorrelationId,
                    o.SecurityId,
                    side = o.Side.ToString(),
                    status = o.Status.ToString(),
                    o.AverageTradedPrice,
                    o.FilledQuantity,
                    o.RemainingQuantity,
                    o.RejectionReason,
                    o.UpdatedAtUtc
                }).ToList(),
                auditLogs = audits.Select(a => new
                {
                    a.AuditId,
                    a.ProposalId,
                     a.PortfolioId,
                    a.CorrelationId,
                    a.BrokerOrderId,
                    a.SecurityId,
                    a.TradingSymbol,
                    side = a.Side.ToString(),
                    orderType = a.OrderType.ToString(),
                    a.Quantity,
                    a.RequestedPrice,
                    a.TriggerPrice,
                    a.FillPrice,
                    status = a.Status.ToString(),
                    a.ExecutionMode,
                    a.ErrorMessage,
                    a.CreatedAtUtc
                }).ToList(),
                statusBreakdown,
                brokerError,
                dbError,
                generatedAtUtc = nowUtc
            });
        });

        read.MapGet("/signals", async (
            int? limit,
            bool? passed,
            string? gate,
            string? strategy,
            IStrategySignalLogRepository signalRepo,
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            IReadOnlyList<StrategySignalLogRecord> signals = [];
            string? dbError = null;
            try
            {
                signals = await signalRepo.GetRecentAsync(Math.Clamp(limit ?? 200, 1, 2000), ct);
            }
            catch (Exception ex)
            {
                dbError = Truncate(ex.Message);
            }

            IEnumerable<StrategySignalLogRecord> scoped = signals;
            if (!string.IsNullOrWhiteSpace(strategy) && !strategy.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                scoped = scoped.Where(s => s.StrategyName.Equals(strategy, StringComparison.OrdinalIgnoreCase));
            }
            var scopedList = scoped.ToList();

            var total = scopedList.Count;
            var passedCount = scopedList.Count(s => s.PassedFilters);
            var blockedCount = total - passedCount;
            var avgRvol = total > 0 ? Math.Round(scopedList.Average(s => s.Rvol), 2) : 0m;
            var topReasons = scopedList
                .GroupBy(s => string.IsNullOrWhiteSpace(s.OutcomeReason) ? (s.PassedFilters ? "Passed" : "Filtered") : s.OutcomeReason)
                .OrderByDescending(g => g.Count())
                .Take(8)
                .Select(g => new { reason = g.Key, count = g.Count(), passed = g.Any(x => x.PassedFilters) })
                .ToList();
            var gateBreakdown = scopedList
                .GroupBy(s => string.IsNullOrWhiteSpace(s.GateStage) ? (s.PassedFilters ? "PASSED" : "BLOCKED") : s.GateStage.ToUpperInvariant())
                .OrderByDescending(g => g.Count())
                .Select(g => new { gate = g.Key, count = g.Count(), passed = g.Any(x => x.PassedFilters) })
                .ToList();
            var strategies = signals.Select(s => s.StrategyName).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).ToList();

            IEnumerable<StrategySignalLogRecord> filtered = scopedList;
            if (passed.HasValue)
            {
                filtered = filtered.Where(s => s.PassedFilters == passed.Value);
            }
            if (!string.IsNullOrWhiteSpace(gate) && !gate.Equals("all", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(s => s.GateStage.Equals(gate, StringComparison.OrdinalIgnoreCase));
            }

            return Results.Ok(new
            {
                items = filtered.Select(s => new
                {
                    s.LogId,
                    s.SignalId,
                    s.StrategyName,
                    s.Underlying,
                    direction = s.Direction.ToString(),
                    s.FuturesPrice,
                    s.Rvol,
                    s.Vix,
                    s.Vix5DaySlope,
                    s.PassedFilters,
                    s.OutcomeReason,
                    s.GateStage,
                    s.ExecutionMode,
                    s.SessionVwap,
                    s.Ema20,
                    s.SqueezeBarsCount,
                    s.CandleClosePosition,
                    s.Atr5m,
                    s.ProposalId,
                    s.ExecutePrice,
                    s.StopLossPrice,
                    s.TargetPrice,
                    s.RiskRewardRatio,
                    s.RecordedAtUtc
                }).ToList(),
                summary = new
                {
                    total,
                    passedCount,
                    blockedCount,
                    passRatePct = total > 0 ? Math.Round(passedCount * 100m / total, 1) : 0m,
                    avgRvol,
                    topReasons,
                    gateBreakdown,
                    strategies
                },
                dbError,
                generatedAtUtc = nowUtc
            });
        });

        read.MapGet("/performance", async (
            int? limit,
            string? strategy,
            string? mode,
            IPositionRepository positionRepo,
            ITradeProposalRepository proposalRepo,
            IStrategySignalLogRepository signalRepo,
            IPositionMonitor monitor,
            IRedisStateService redis,
            IOptions<RiskOptions> riskOpt,
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            var cap = Math.Clamp(limit ?? 1000, 1, 5000);
            IReadOnlyList<PositionState> positions = [];
            IReadOnlyList<TradeProposal> proposals = [];
            IReadOnlyList<StrategySignalLogRecord> signals = [];
            string? dbError = null;

            try
            {
                positions = await positionRepo.GetRecentAsync(cap, ct);
                proposals = await proposalRepo.GetRecentAsync(Math.Min(cap, 2000), ct);
                signals = await signalRepo.GetRecentAsync(cap, ct);
            }
            catch (Exception ex)
            {
                dbError = Truncate(ex.Message);
            }

            // Merge live in-memory open position MTM / MFE / MAE snapshots
            var posById = positions.ToDictionary(p => p.PositionId);
            foreach (var live in monitor.OpenPositions)
            {
                posById[live.PositionId] = live;
            }
            var mergedPositions = posById.Values.ToList();

            var liveLtps = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var open in mergedPositions.Where(p => !p.IsClosed))
            {
                try
                {
                    var ltp = await redis.GetLtpAsync(open.OptionSecurityId, ct);
                    if (ltp.HasValue && ltp.Value > 0m)
                    {
                        liveLtps[open.OptionSecurityId] = ltp.Value;
                    }
                }
                catch
                {
                    // Ignore Redis read failures for LTP enrichment
                }
            }

            var report = PerformanceEvaluator.Evaluate(
                mergedPositions,
                proposals,
                signals,
                liveLtps,
                riskOpt.Value.CapitalInr,
                riskOpt.Value.BacktestCostPerLotRoundTripInr,
                nowUtc,
                strategy,
                mode);

            return Results.Ok(new
            {
                report.Overall,
                report.ByStrategy,
                report.Trades,
                report.AvailableStrategies,
                costPerLotRoundTripInr = riskOpt.Value.BacktestCostPerLotRoundTripInr,
                capitalInr = riskOpt.Value.CapitalInr,
                dbError,
                report.GeneratedAtUtc
            });
        });

        read.MapGet("/candles", async (
            string? symbol,
            string? timeframe,
            int? limit,
            IOptions<TradingOptions> tradingOpt,
            IOptions<StrategyOptions> strategyOpt,
            IDhanScripMasterService scripMaster,
            ICandleFeed candleFeed,
            IScannerDataAccessor dataAccessor,
            PublicYahooFinanceClient yahoo,
            IPositionMonitor monitor,
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            var todayIst = IstTime.TodayIst(nowUtc);
            var requestedUnderlying = string.IsNullOrWhiteSpace(symbol)
                ? tradingOpt.Value.PrimaryUnderlying
                : UnderlyingScoreCalculator.NormalizeUnderlyingSymbol(symbol);
            if (string.IsNullOrWhiteSpace(requestedUnderlying))
            {
                requestedUnderlying = tradingOpt.Value.PrimaryUnderlying;
            }

            var activeFut = scripMaster.GetCurrentMonthFuture(requestedUnderlying, todayIst);
            var eqScrip = activeFut is null
                ? scripMaster.AllInstruments.FirstOrDefault(i =>
                    i.Exchange.Equals("NSE", StringComparison.OrdinalIgnoreCase)
                    && i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase)
                    && (i.TradingSymbol.Equals(requestedUnderlying, StringComparison.OrdinalIgnoreCase)
                        || i.TradingSymbol.Equals($"{requestedUnderlying}-EQ", StringComparison.OrdinalIgnoreCase)
                        || i.SymbolName.Equals(requestedUnderlying, StringComparison.OrdinalIgnoreCase)))
                : null;
            var resolvedScrip = activeFut ?? eqScrip;

            var tf = timeframe?.Trim().ToLowerInvariant() switch
            {
                "1m" => CandleTimeframe.OneMinute,
                "1d" => CandleTimeframe.Daily,
                _ => CandleTimeframe.FiveMinutes
            };
            var tfLabel = tf switch
            {
                CandleTimeframe.OneMinute => "1m",
                CandleTimeframe.Daily => "1d",
                _ => "5m"
            };

            IReadOnlyList<Candle> history = resolvedScrip is not null
                ? candleFeed.GetHistory(resolvedScrip.SecurityId, tf)
                : Array.Empty<Candle>();
            var vwap = resolvedScrip is not null ? candleFeed.GetSessionVwap(resolvedScrip.SecurityId) : 0m;
            string? fallbackError = null;

            if (history.Count == 0)
            {
                try
                {
                    var normCandles = await dataAccessor.GetHistoricalCandlesAsync(
                        requestedUnderlying,
                        tfLabel,
                        tf == CandleTimeframe.Daily ? 180 : 10,
                        ct);
                    if (normCandles.Count == 0 && tf == CandleTimeframe.Daily)
                    {
                        var yahooChart = await yahoo.GetDailyChartAsync(requestedUnderlying, ct);
                        normCandles = yahooChart.Candles;
                    }

                    if (normCandles.Count > 0)
                    {
                        var secId = resolvedScrip?.SecurityId ?? requestedUnderlying;
                        history = normCandles
                            .OrderBy(nc => nc.StartTimeUtc)
                            .Select(nc => new Candle(secId, tf, nc.Open, nc.High, nc.Low, nc.Close, nc.Volume, nc.StartTimeUtc.UtcDateTime, true))
                            .ToList();
                    }
                }
                catch (Exception ex)
                {
                    fallbackError = $"{ex.GetType().Name}: {ex.Message}";
                }
            }

            if (vwap <= 0m && history.Count > 0)
            {
                var lastDay = IstTime.TodayIst(history[^1].OpenTimeUtc);
                var sessionBars = history.Where(c => IstTime.TodayIst(c.OpenTimeUtc) == lastDay).ToList();
                var volSum = sessionBars.Sum(c => (decimal)c.Volume);
                if (volSum > 0m)
                {
                    vwap = sessionBars.Sum(c => ((c.High + c.Low + c.Close) / 3m) * c.Volume) / volSum;
                }
            }

            var sOpt = strategyOpt.Value;
            var take = Math.Clamp(limit ?? 150, 20, 400);
            var indicators = history.Count > 0
                ? IndicatorCalculator.Compute(
                    history,
                    sOpt.BollingerPeriod, sOpt.BollingerStdDev,
                    sOpt.KeltnerPeriod, sOpt.KeltnerAtrMultiplier,
                    sOpt.EmaTrendPeriod, sOpt.EmaRunnerPeriod,
                    sOpt.AtrPeriod)
                : null;

            var startIdx = Math.Max(0, history.Count - take);
            var enriched = new List<object>(history.Count - startIdx);
            for (var i = startIdx; i < history.Count; i++)
            {
                var c = history[i];
                var bb = indicators?.BollingerBands[i];
                var kc = indicators?.KeltnerChannels[i];
                var e9 = indicators?.Ema9[i].Ema;
                var e20 = indicators?.Ema20[i].Ema;
                var atr5 = indicators?.Atr5[i].Atr;
                var rvol = IndicatorCalculator.ComputeRvol(history, i, sOpt.VolumeSmaPeriod);
                var isSqueezed = bb?.UpperBand is not null && bb.LowerBand is not null
                                 && kc?.UpperBand is not null && kc.LowerBand is not null
                                 && bb.UpperBand.Value < kc.UpperBand.Value
                                 && bb.LowerBand.Value > kc.LowerBand.Value;

                enriched.Add(new
                {
                    timeUtc = c.OpenTimeUtc,
                    unixSeconds = new DateTimeOffset(DateTime.SpecifyKind(c.OpenTimeUtc, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                    c.Open,
                    c.High,
                    c.Low,
                    c.Close,
                    c.Volume,
                    c.IsClosed,
                    ema9 = e9.HasValue ? Math.Round((decimal)e9.Value, 2) : (decimal?)null,
                    ema20 = e20.HasValue ? Math.Round((decimal)e20.Value, 2) : (decimal?)null,
                    bbUpper = bb?.UpperBand.HasValue == true ? Math.Round((decimal)bb.UpperBand.Value, 2) : (decimal?)null,
                    bbLower = bb?.LowerBand.HasValue == true ? Math.Round((decimal)bb.LowerBand.Value, 2) : (decimal?)null,
                    kcUpper = kc?.UpperBand.HasValue == true ? Math.Round((decimal)kc.UpperBand.Value, 2) : (decimal?)null,
                    kcLower = kc?.LowerBand.HasValue == true ? Math.Round((decimal)kc.LowerBand.Value, 2) : (decimal?)null,
                    atr5 = atr5.HasValue ? Math.Round((decimal)atr5.Value, 2) : (decimal?)null,
                    rvol,
                    isSqueezed
                });
            }

            var positionLevels = monitor.OpenPositions
                .Where(p => p.Underlying.Equals(requestedUnderlying, StringComparison.OrdinalIgnoreCase))
                .Select(p => new
                {
                    p.TradingSymbol,
                    direction = p.Direction.ToString(),
                    p.StructuralSlFutures,
                    p.SessionVwapAtEntry
                })
                .ToList();

            var displayTradingSymbol = activeFut?.TradingSymbol
                ?? eqScrip?.TradingSymbol
                ?? $"{requestedUnderlying} ({tfLabel})";

            return Results.Ok(new
            {
                securityId = resolvedScrip?.SecurityId,
                tradingSymbol = displayTradingSymbol,
                underlying = requestedUnderlying,
                timeframe = tfLabel,
                sessionVwap = Math.Round(vwap, 2),
                lastCandleAtUtc = history.Count > 0 ? history[^1].OpenTimeUtc : (DateTime?)null,
                candles = enriched,
                positionLevels,
                message = history.Count == 0
                    ? (fallbackError ?? $"No candles available for {requestedUnderlying} ({tfLabel}). Try 1d timeframe or Sync Market Data.")
                    : null,
                generatedAtUtc = nowUtc
            });
        });

        read.MapGet("/option-chain", async (
            string? symbol,
            IOptions<TradingOptions> tradingOpt,
            IOptions<StrategyOptions> strategyOpt,
            IOptionChainSnapshotStore oiStore,
            IDhanScripMasterService scripMaster,
            IDhanRestClient dhanRest,
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            var underlying = string.IsNullOrWhiteSpace(symbol)
                ? tradingOpt.Value.PrimaryUnderlying
                : UnderlyingScoreCalculator.NormalizeUnderlyingSymbol(symbol);
            if (string.IsNullOrWhiteSpace(underlying))
            {
                underlying = tradingOpt.Value.PrimaryUnderlying;
            }

            var snapshot = oiStore.GetLatest(underlying);
            string? fetchError = null;
            if (snapshot is null)
            {
                try
                {
                    int? underlyingScrip = null;
                    string? underlyingSeg = null;
                    if (underlying.Equals(tradingOpt.Value.PrimaryUnderlying, StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(tradingOpt.Value.PrimarySpotSecurityId, out var primaryId))
                    {
                        underlyingScrip = primaryId;
                        underlyingSeg = "IDX_I";
                    }
                    else if (underlying.Equals("BANKNIFTY", StringComparison.OrdinalIgnoreCase) &&
                        int.TryParse(tradingOpt.Value.BankNiftySecurityId, out var bnfId))
                    {
                        underlyingScrip = bnfId;
                        underlyingSeg = "IDX_I";
                    }
                    else
                    {
                        var scrip = scripMaster.AllInstruments.FirstOrDefault(i =>
                            i.Exchange.Equals("NSE", StringComparison.OrdinalIgnoreCase)
                            && (i.Segment.Equals("E", StringComparison.OrdinalIgnoreCase) || i.Segment.Equals("I", StringComparison.OrdinalIgnoreCase))
                            && (i.TradingSymbol.Equals(underlying, StringComparison.OrdinalIgnoreCase)
                                || i.TradingSymbol.Equals($"{underlying}-EQ", StringComparison.OrdinalIgnoreCase)
                                || i.SymbolName.Equals(underlying, StringComparison.OrdinalIgnoreCase)));
                        if (scrip is not null && int.TryParse(scrip.SecurityId, out var sid))
                        {
                            underlyingScrip = sid;
                            underlyingSeg = scrip.Segment.Equals("I", StringComparison.OrdinalIgnoreCase) ? "IDX_I" : "NSE_EQ";
                        }
                    }

                    if (underlyingScrip.HasValue && underlyingSeg is not null)
                    {
                        var expiries = await dhanRest.GetOptionExpiryListAsync(underlyingScrip.Value, underlyingSeg, ct);
                        if (expiries.Count > 0)
                        {
                            snapshot = await dhanRest.GetOptionChainAsync(underlyingScrip.Value, underlyingSeg, expiries[0], underlying, ct);
                            if (snapshot.Strikes.Count > 0)
                            {
                                oiStore.RecordSnapshot(snapshot);
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    fetchError = $"{ex.GetType().Name}: {ex.Message}";
                }
            }

            if (snapshot is null)
            {
                return Results.Ok(new
                {
                    available = false,
                    underlying,
                    message = fetchError ?? $"No Option Chain snapshot available for {underlying} (requires DhanHQ credentials or F&O listing).",
                    strikes = Array.Empty<object>(),
                    generatedAtUtc = nowUtc
                });
            }

            var atm = snapshot.GetAtmStrike();
            var sOpt = strategyOpt.Value;
            var oiCe = oiStore.EvaluateOiUnwinding(underlying, snapshot.UnderlyingLastPrice, TradeDirection.LongCE, sOpt.OiLookbackMinutes, sOpt.OiAdditionDominanceRatio);
            var oiPe = oiStore.EvaluateOiUnwinding(underlying, snapshot.UnderlyingLastPrice, TradeDirection.ShortPE, sOpt.OiLookbackMinutes, sOpt.OiAdditionDominanceRatio);

            var grouped = snapshot.Strikes
                .GroupBy(s => s.StrikePrice)
                .OrderBy(g => g.Key)
                .Select(g =>
                {
                    var ce = g.FirstOrDefault(x => x.OptionType == OptionType.Call);
                    var pe = g.FirstOrDefault(x => x.OptionType == OptionType.Put);
                    return new
                    {
                        strikePrice = g.Key,
                        isAtm = g.Key == atm,
                        call = ce is null ? null : MapStrike(ce),
                        put = pe is null ? null : MapStrike(pe)
                    };
                })
                .ToList();

            var totalCallOi = snapshot.Strikes.Where(s => s.OptionType == OptionType.Call).Sum(s => s.OpenInterest);
            var totalPutOi = snapshot.Strikes.Where(s => s.OptionType == OptionType.Put).Sum(s => s.OpenInterest);
            var totalCallOiChg = snapshot.Strikes.Where(s => s.OptionType == OptionType.Call).Sum(s => s.OpenInterest - s.PreviousOpenInterest);
            var totalPutOiChg = snapshot.Strikes.Where(s => s.OptionType == OptionType.Put).Sum(s => s.OpenInterest - s.PreviousOpenInterest);
            var totalCallVol = snapshot.Strikes.Where(s => s.OptionType == OptionType.Call).Sum(s => s.Volume);
            var totalPutVol = snapshot.Strikes.Where(s => s.OptionType == OptionType.Put).Sum(s => s.Volume);
            var pcrOi = totalCallOi > 0 ? Math.Round((decimal)totalPutOi / totalCallOi, 2) : 0m;
            var pcrVol = totalCallVol > 0 ? Math.Round((decimal)totalPutVol / totalCallVol, 2) : 0m;
            var pcrSentiment = pcrOi >= 1.2m ? "Bullish" : pcrOi <= 0.8m && pcrOi > 0 ? "Bearish" : "Neutral";
            var maxPain = ComputeMaxPainStrike(snapshot.Strikes);
            var maxPainDist = Math.Round(maxPain - snapshot.UnderlyingLastPrice, 1);

            var maxCall = snapshot.Strikes.Where(s => s.OptionType == OptionType.Call).OrderByDescending(s => s.OpenInterest).FirstOrDefault();
            var maxPut = snapshot.Strikes.Where(s => s.OptionType == OptionType.Put).OrderByDescending(s => s.OpenInterest).FirstOrDefault();
            var topCallChg = snapshot.Strikes.Where(s => s.OptionType == OptionType.Call).OrderByDescending(s => Math.Abs(s.OpenInterest - s.PreviousOpenInterest)).FirstOrDefault();
            var topPutChg = snapshot.Strikes.Where(s => s.OptionType == OptionType.Put).OrderByDescending(s => Math.Abs(s.OpenInterest - s.PreviousOpenInterest)).FirstOrDefault();

            var atmCe = snapshot.FindStrike(atm, OptionType.Call);
            var atmPe = snapshot.FindStrike(atm, OptionType.Put);
            var atmIv = atmCe is not null && atmPe is not null
                ? Math.Round((atmCe.ImpliedVolatility + atmPe.ImpliedVolatility) / 2m, 2)
                : atmCe?.ImpliedVolatility ?? atmPe?.ImpliedVolatility ?? 0m;
            var atmStraddle = Math.Round((atmCe?.LastPrice ?? 0m) + (atmPe?.LastPrice ?? 0m), 2);
            var expectedMovePct = snapshot.UnderlyingLastPrice > 0m
                ? Math.Round(atmStraddle / snapshot.UnderlyingLastPrice * 100m, 2)
                : 0m;
            var lowerBreakeven = Math.Round(atm - atmStraddle, 1);
            var upperBreakeven = Math.Round(atm + atmStraddle, 1);

            return Results.Ok(new
            {
                available = true,
                snapshot.Underlying,
                expiryDate = snapshot.ExpiryDate.ToString("yyyy-MM-dd"),
                snapshot.UnderlyingLastPrice,
                atmStrike = atm,
                maxPainStrike = maxPain,
                maxPainDistancePts = maxPainDist,
                maxCallOiStrike = maxCall?.StrikePrice,
                maxCallOi = maxCall?.OpenInterest ?? 0,
                maxPutOiStrike = maxPut?.StrikePrice,
                maxPutOi = maxPut?.OpenInterest ?? 0,
                topCallOiChgStrike = topCallChg?.StrikePrice,
                topCallOiChg = topCallChg is null ? 0 : topCallChg.OpenInterest - topCallChg.PreviousOpenInterest,
                topPutOiChgStrike = topPutChg?.StrikePrice,
                topPutOiChg = topPutChg is null ? 0 : topPutChg.OpenInterest - topPutChg.PreviousOpenInterest,
                atmIv,
                atmStraddlePrice = atmStraddle,
                expectedMovePct,
                lowerBreakeven,
                upperBreakeven,
                totalCallOi,
                totalPutOi,
                totalCallOiChange = totalCallOiChg,
                totalPutOiChange = totalPutOiChg,
                totalCallVol,
                totalPutVol,
                pcrOi,
                pcrVolume = pcrVol,
                pcrSentiment,
                oiCatalystCe = new { oiCe.IsCatalystPresent, oiCe.CallOiChange15m, oiCe.PutOiChange15m, oiCe.Reason },
                oiCatalystPe = new { oiPe.IsCatalystPresent, oiPe.CallOiChange15m, oiPe.PutOiChange15m, oiPe.Reason },
                capturedAtUtc = snapshot.CapturedAtUtc,
                strikes = grouped,
                generatedAtUtc = nowUtc
            });
        });

        read.MapGet("/funds", async (
            bool? refresh,
            IOptions<DhanOptions> dhanOpt,
            IDhanRestClient dhanRest,
            IClock clock,
            CancellationToken ct) =>
        {
            var nowUtc = clock.UtcNow;
            if (string.IsNullOrWhiteSpace(dhanOpt.Value.AccessToken) || string.IsNullOrWhiteSpace(dhanOpt.Value.ClientId))
            {
                return Results.Ok(new
                {
                    configured = false,
                    available = false,
                    message = "DhanHQ credentials not configured.",
                    generatedAtUtc = nowUtc
                });
            }

            if (refresh != true)
            {
                lock (FundsCacheLock)
                {
                    if (_cachedFunds is { } cached && nowUtc < cached.ExpiresAtUtc)
                    {
                        return Results.Ok(new
                        {
                            configured = true,
                            available = true,
                            cached = true,
                            cached.Snapshot.AvailableBalance,
                            cached.Snapshot.UtilizedMargin,
                            cached.Snapshot.CollateralAmount,
                            cached.Snapshot.WithdrawableBalance,
                            capturedAtUtc = cached.Snapshot.CapturedAtUtc,
                            generatedAtUtc = nowUtc
                        });
                    }
                }
            }

            try
            {
                var snap = await dhanRest.GetFundLimitAsync(ct);
                lock (FundsCacheLock)
                {
                    _cachedFunds = (nowUtc.AddSeconds(15), snap);
                }

                return Results.Ok(new
                {
                    configured = true,
                    available = true,
                    cached = false,
                    snap.AvailableBalance,
                    snap.UtilizedMargin,
                    snap.CollateralAmount,
                    snap.WithdrawableBalance,
                    capturedAtUtc = snap.CapturedAtUtc,
                    generatedAtUtc = nowUtc
                });
            }
            catch (Exception ex)
            {
                return Results.Ok(new
                {
                    configured = true,
                    available = false,
                    message = Truncate(ex.Message),
                    generatedAtUtc = nowUtc
                });
            }
        });

        read.MapGet("/config", (IRuntimeConfigService runtimeConfig) =>
            Results.Ok(runtimeConfig.BuildMaskedConfigResponse()));

        // Server-Sent Events (SSE) stream pushing live overview updates with timestamps.
        read.MapGet("/stream", async (
            HttpContext httpContext,
            IOptions<DashboardOptions> dashOpt,
            IOptions<TradingOptions> tradingOpt,
            IOptions<RiskOptions> riskOpt,
            IOptions<StrategyOptions> strategyOpt,
            IOptions<AiOptions> aiOpt,
            IOptions<TelegramOptions> tgOpt,
            IExecutionSettingsService execSettings,
            IMarketFeedStatus feedStatus,
            IPositionMonitor monitor,
            IPositionRepository positionRepo,
            ITradeProposalRepository proposalRepo,
            IStrategySignalLogRepository signalRepo,
            IDhanScripMasterService scripMaster,
            ICandleFeed candleFeed,
            IOptionChainSnapshotStore oiStore,
            IRedisStateService redis,
            IVixProvider vix,
             IPortfolioService portfolioService,
            IClock clock) =>
        {
            var ct = httpContext.RequestAborted;
            httpContext.Response.Headers.ContentType = "text/event-stream";
            httpContext.Response.Headers.CacheControl = "no-cache";
            httpContext.Response.Headers.Connection = "keep-alive";
            httpContext.Response.Headers["X-Accel-Buffering"] = "no";

            var interval = TimeSpan.FromSeconds(Math.Clamp(dashOpt.Value.StreamIntervalSeconds, 1, 15));

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var overview = await BuildOverviewAsync(
                        tradingOpt.Value, riskOpt.Value, strategyOpt.Value, aiOpt.Value, tgOpt.Value,
                        execSettings.Current, feedStatus, monitor, positionRepo, proposalRepo, signalRepo,
                         scripMaster, candleFeed, oiStore, redis, vix, portfolioService, clock, ct);

                    var json = JsonSerializer.Serialize(overview, SseJsonOptions);
                    await httpContext.Response.WriteAsync($"event: overview\ndata: {json}\n\n", ct);
                    await httpContext.Response.Body.FlushAsync(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    break;
                }
                catch
                {
                    // Keep stream alive across transient errors.
                }

                try
                {
                    await Task.Delay(interval, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        });

        // Write / Interactive user control endpoints (ALWAYS protected when Dashboard:AuthToken is set).
        var write = api.MapGroup("").AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: true));
        const string portfolioOwnerKey = "default";
        var portfolioRead = api.MapGroup("/portfolios").AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: false));
        var portfolioWrite = api.MapGroup("/portfolios").AddEndpointFilter(DashboardAuth.RequireAuth(writeOnly: true));

        write.MapPut("/positions/{positionId:guid}/protection", async (
            Guid positionId,
            PositionProtectionRequest? body,
            IPositionMonitor monitor,
            IClock clock,
            CancellationToken ct) =>
        {
            if (body is null || (!body.StopLoss.HasValue && !body.Target.HasValue))
            {
                return Results.BadRequest(new { error = "Provide stopLoss and/or target." });
            }

            var result = await monitor.UpdateProtectionLevelsAsync(positionId, body.StopLoss, body.Target, ct);
            return result.Succeeded
                ? Results.Ok(new { positionId, message = result.Message, position = result.Position, generatedAtUtc = clock.UtcNow })
                : Results.BadRequest(new { positionId, error = result.Message, generatedAtUtc = clock.UtcNow });
        });

        portfolioRead.MapGet("", async (IPortfolioService portfolios, CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(new { items = await portfolios.GetPortfoliosAsync(portfolioOwnerKey, ct) });
            }
            catch (Exception ex) when (ex is DbUpdateException || ex.GetType().Name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem($"Portfolio storage is unavailable: {ex.Message}", statusCode: 503);
            }
        });

        portfolioRead.MapGet("/{portfolioId:guid}", async (
            Guid portfolioId,
            IPortfolioService portfolios,
            CancellationToken ct) =>
        {
            try
            {
                var portfolio = await portfolios.GetByIdAsync(portfolioId, portfolioOwnerKey, ct);
                return portfolio is null ? Results.NotFound(new { error = "Portfolio not found.", portfolioId }) : Results.Ok(portfolio);
            }
            catch (Exception ex) when (ex is DbUpdateException || ex.GetType().Name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem($"Portfolio storage is unavailable: {ex.Message}", statusCode: 503);
            }
        });

        portfolioRead.MapGet("/{portfolioId:guid}/summary", async (
            Guid portfolioId,
            IPortfolioService portfolios,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await portfolios.GetSummaryAsync(portfolioId, portfolioOwnerKey, ct));
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message, portfolioId });
            }
            catch (Exception ex) when (ex is DbUpdateException || ex.GetType().Name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem($"Portfolio storage is unavailable: {ex.Message}", statusCode: 503);
            }
        });

        portfolioRead.MapGet("/{portfolioId:guid}/ledger", async (
            Guid portfolioId,
            int? limit,
            IPortfolioService portfolios,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(new { items = await portfolios.GetLedgerAsync(portfolioId, portfolioOwnerKey, limit ?? 100, ct) });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message, portfolioId });
            }
            catch (Exception ex) when (ex is DbUpdateException || ex.GetType().Name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem($"Portfolio storage is unavailable: {ex.Message}", statusCode: 503);
            }
        });

        portfolioRead.MapGet("/{portfolioId:guid}/positions", async (
            Guid portfolioId,
            int? limit,
            IPortfolioService portfolios,
            IPositionRepository positions,
            CancellationToken ct) =>
        {
            try
            {
                if (await portfolios.GetByIdAsync(portfolioId, portfolioOwnerKey, ct) is null)
                    return Results.NotFound(new { error = "Portfolio not found.", portfolioId });
                var items = (await positions.GetRecentAsync(Math.Clamp(limit ?? 100, 1, 5000), ct))
                    .Where(x => x.PortfolioId == portfolioId)
                    .ToList();
                return Results.Ok(new { items });
            }
            catch (Exception ex) when (ex is DbUpdateException || ex.GetType().Name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem($"Portfolio storage is unavailable: {ex.Message}", statusCode: 503);
            }
        });

        portfolioRead.MapGet("/{portfolioId:guid}/orders", async (
            Guid portfolioId,
            int? limit,
            IPortfolioService portfolios,
            IOrderAuditRepository orders,
            CancellationToken ct) =>
        {
            try
            {
                if (await portfolios.GetByIdAsync(portfolioId, portfolioOwnerKey, ct) is null)
                    return Results.NotFound(new { error = "Portfolio not found.", portfolioId });
                var items = (await orders.GetRecentAsync(Math.Clamp(limit ?? 100, 1, 5000), ct))
                    .Where(x => x.PortfolioId == portfolioId)
                    .ToList();
                return Results.Ok(new { items });
            }
            catch (Exception ex) when (ex is DbUpdateException || ex.GetType().Name.Contains("Npgsql", StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem($"Portfolio storage is unavailable: {ex.Message}", statusCode: 503);
            }
        });

        portfolioWrite.MapPost("", async (
            CreatePortfolioRequest body,
            IPortfolioService portfolios,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Created($"/api/v1/portfolios", await portfolios.CreateAsync(portfolioOwnerKey, body, ct));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message });
            }
            catch (DbUpdateException ex)
            {
                return Results.Problem($"Portfolio storage is unavailable: {ex.InnerException?.Message ?? ex.Message}", statusCode: 503);
            }
        });

        portfolioWrite.MapPost("/{portfolioId:guid}/select", async (
            Guid portfolioId,
            IPortfolioService portfolios,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await portfolios.SelectAsync(portfolioId, portfolioOwnerKey, ct));
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message, portfolioId });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Conflict(new { error = ex.Message, portfolioId });
            }
        });

        portfolioWrite.MapPost("/{portfolioId:guid}/deposit", async (
            Guid portfolioId,
            PortfolioCashMovementRequest body,
            IPortfolioService portfolios,
            CancellationToken ct) => await ApplyCashMovementAsync(portfolioId, body, portfolios.DepositAsync, ct));

        portfolioWrite.MapPost("/{portfolioId:guid}/withdraw", async (
            Guid portfolioId,
            PortfolioCashMovementRequest body,
            IPortfolioService portfolios,
            CancellationToken ct) => await ApplyCashMovementAsync(portfolioId, body, portfolios.WithdrawAsync, ct));

        portfolioWrite.MapPut("/{portfolioId:guid}/risk-limit", async (
            Guid portfolioId,
            PortfolioRiskLimitRequest body,
            IPortfolioService portfolios,
            CancellationToken ct) =>
        {
            try
            {
                return Results.Ok(await portfolios.SetRiskLimitAsync(portfolioId, portfolioOwnerKey, body, ct));
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
            catch (KeyNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message, portfolioId });
            }
        });

        write.MapPost("/proposals/{proposalId:guid}/decision", async (
            Guid proposalId,
            ProposalDecisionRequest body,
            IProposalOrchestrator orchestrator,
            ITradeProposalRepository proposalRepo,
            IOptions<TelegramOptions> tgOpt,
            IClock clock,
            CancellationToken ct) =>
        {
            var action = body.Action?.Trim().ToLowerInvariant();
            if (action is not ("approve" or "half" or "reject"))
            {
                return Results.BadRequest(new { error = "Invalid action. Expected 'approve', 'half', or 'reject'." });
            }

            var existing = await proposalRepo.GetByIdAsync(proposalId, ct);
            if (existing is null)
            {
                return Results.NotFound(new { error = "Proposal not found.", proposalId });
            }

            var approved = action is "approve" or "half";
            var halfQty = action == "half";
            await orchestrator.HandleUserDecisionAsync(proposalId, approved, halfQty, tgOpt.Value.OwnerChatId, ct);

            var updated = await proposalRepo.GetByIdAsync(proposalId, ct);
            return Results.Ok(new
            {
                proposalId,
                action,
                status = updated?.Status.ToString(),
                decisionNotes = updated?.DecisionNotes,
                decidedAtUtc = updated?.DecidedAtUtc,
                generatedAtUtc = clock.UtcNow
            });
        });

        write.MapPost("/positions/squareoff", async (
            IPositionMonitor monitor,
            IClock clock,
            CancellationToken ct) =>
        {
            var openCount = monitor.OpenPositions.Count;
            if (openCount > 0)
            {
                await monitor.SquareOffAllAsync(ExitReason.ManualKillSwitch, ct);
            }

            return Results.Ok(new
            {
                squaredOffCount = openCount,
                remainingOpenCount = monitor.OpenPositions.Count,
                generatedAtUtc = clock.UtcNow
            });
        });

        write.MapPost("/positions/{positionId:guid}/squareoff", async (
            Guid positionId,
            IPositionMonitor monitor,
            IClock clock,
            CancellationToken ct) =>
        {
            var squaredOff = await monitor.SquareOffAsync(positionId, ExitReason.ManualKillSwitch, ct);
            if (!squaredOff)
            {
                return Results.NotFound(new
                {
                    error = "Open position not found or already closed.",
                    positionId,
                    generatedAtUtc = clock.UtcNow
                });
            }

            return Results.Ok(new
            {
                positionId,
                squaredOffCount = 1,
                remainingOpenCount = monitor.OpenPositions.Count,
                generatedAtUtc = clock.UtcNow
            });
        });

        write.MapPost("/system/kill", async (
            KillSwitchRequest? body,
            IKillSwitchService killSwitch,
            IClock clock,
            CancellationToken ct) =>
        {
            var reason = string.IsNullOrWhiteSpace(body?.Reason)
                ? "Web dashboard emergency kill switch"
                : body!.Reason!.Trim();
            await killSwitch.ExecuteKillSwitchAsync(reason, ct);
            return Results.Ok(new { halted = true, reason, generatedAtUtc = clock.UtcNow });
        });

        write.MapPost("/system/resume", async (
            IKillSwitchService killSwitch,
            IClock clock,
            CancellationToken ct) =>
        {
            await killSwitch.ResumeAsync(ct);
            return Results.Ok(new { halted = false, generatedAtUtc = clock.UtcNow });
        });

        read.MapGet("/settings/execution", (IExecutionSettingsService settings, IClock clock) =>
        {
            var s = settings.Current;
            return Results.Ok(new
            {
                executionMode = s.ExecutionMode.ToString().ToUpperInvariant(),
                s.AutoExecuteInPaperMode,
                s.AutoExecuteInLiveMode,
                s.AutoExecuteScannerSignals,
                s.NotifyTelegramOnAllSignals,
                s.UpdatedAtUtc,
                generatedAtUtc = clock.UtcNow
            });
        });

        write.MapPut("/settings/execution", async (
            UpdateExecutionSettingsRequest body,
            IExecutionSettingsService settings,
            ITelegramHitlService telegram,
            IClock clock,
            CancellationToken ct) =>
        {
            ExecutionMode? requestedMode = null;
            if (!string.IsNullOrWhiteSpace(body.ExecutionMode))
            {
                if (!Enum.TryParse<ExecutionMode>(body.ExecutionMode.Trim(), ignoreCase: true, out var parsedMode))
                {
                    return Results.BadRequest(new { error = "executionMode must be PAPER or LIVE." });
                }
                requestedMode = parsedMode;
            }

            var current = settings.Current;
            var turningOnLiveMode = requestedMode == ExecutionMode.Live && current.ExecutionMode != ExecutionMode.Live;
            var turningOnLiveAuto = body.AutoExecuteInLiveMode == true && !current.AutoExecuteInLiveMode;

            if ((turningOnLiveMode || turningOnLiveAuto)
                && !string.Equals(body.ConfirmLivePhrase?.Trim(), "ENABLE LIVE", StringComparison.Ordinal))
            {
                return Results.BadRequest(new { error = "Confirmation phrase 'ENABLE LIVE' is required to enable LIVE execution or live auto-trading." });
            }

            var updated = await settings.UpdateAsync(
                requestedMode,
                body.AutoExecuteInPaperMode,
                body.AutoExecuteInLiveMode,
                body.AutoExecuteScannerSignals,
                body.NotifyTelegramOnAllSignals,
                ct);

            try
            {
                await telegram.SendAlertAsync(
                    $"⚙️ EXECUTION SETTINGS UPDATED\n" +
                    $"Mode: {updated.ExecutionMode}\n" +
                    $"Auto Paper: {updated.AutoExecuteInPaperMode} | Auto Live: {updated.AutoExecuteInLiveMode}\n" +
                    $"Auto Scanner Signals: {updated.AutoExecuteScannerSignals} | Notify All: {updated.NotifyTelegramOnAllSignals}",
                    ct);
            }
            catch
            {
                // Best-effort Telegram notification
            }

            return Results.Ok(new
            {
                executionMode = updated.ExecutionMode.ToString().ToUpperInvariant(),
                updated.AutoExecuteInPaperMode,
                updated.AutoExecuteInLiveMode,
                updated.AutoExecuteScannerSignals,
                updated.NotifyTelegramOnAllSignals,
                updated.UpdatedAtUtc,
                generatedAtUtc = clock.UtcNow
            });
        });

        write.MapPut("/config", async (
            RuntimeConfigPatch body,
            IRuntimeConfigService runtimeConfig,
            ITelegramHitlService telegram,
            CancellationToken ct) =>
        {
            var (ok, error, changedSections, dhanCredsChanged) = await runtimeConfig.ApplyPatchAsync(body, ct);
            if (!ok)
            {
                return Results.BadRequest(new { error });
            }

            if (dhanCredsChanged)
            {
                lock (FundsCacheLock)
                {
                    _cachedFunds = null;
                }
            }

            if (changedSections.Count > 0)
            {
                try
                {
                    await telegram.SendAlertAsync(
                        $"⚙️ SETTINGS UPDATED FROM DASHBOARD\nSections: {string.Join(", ", changedSections)}\n" +
                        (dhanCredsChanged ? "DhanHQ credentials updated — funds cache cleared (run Sync Market Data if needed)." : "Changes are active immediately and persisted in Redis."),
                        ct);
                }
                catch
                {
                    // Best-effort notification (token may have just been cleared or not configured yet).
                }
            }

            return Results.Ok(new
            {
                succeeded = true,
                changedSections,
                dhanCredentialsChanged = dhanCredsChanged,
                config = runtimeConfig.BuildMaskedConfigResponse()
            });
        });

        write.MapPost("/system/sync", async (
            IMarketSyncTrigger marketSync,
            IDhanScripMasterService scripMaster,
            IVixProvider vix,
            IClock clock,
            CancellationToken ct) =>
        {
            var todayIst = IstTime.TodayIst(clock.UtcNow);
            var ok = await marketSync.RunScripMasterAndWarmupAsync(todayIst, ct);
            return Results.Ok(new
            {
                succeeded = ok,
                instrumentsCount = scripMaster.AllInstruments.Count,
                lastSyncedAtUtc = scripMaster.LastSyncedAtUtc,
                currentVix = vix.CurrentVix,
                vixRegimeLabel = vix.RegimeLabel,
                generatedAtUtc = clock.UtcNow
            });
        });

        return app;
    }

    private static async Task<IResult> ApplyCashMovementAsync(
        Guid portfolioId,
        PortfolioCashMovementRequest request,
        Func<Guid, string, PortfolioCashMovementRequest, CancellationToken, Task<PortfolioLedgerEntry>> operation,
        CancellationToken ct)
    {
        try
        {
            return Results.Ok(await operation(portfolioId, "default", request, ct));
        }
        catch (ArgumentException ex)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (KeyNotFoundException ex)
        {
            return Results.NotFound(new { error = ex.Message, portfolioId });
        }
        catch (InvalidOperationException ex)
        {
            return Results.Conflict(new { error = ex.Message, portfolioId });
        }
    }

    private static async Task<object> BuildOverviewAsync(
        TradingOptions tOpt,
        RiskOptions rOpt,
        StrategyOptions sOpt,
        AiOptions aiOpt,
        TelegramOptions tgOpt,
        ExecutionSettingsSnapshot execCfg,
        IMarketFeedStatus feedStatus,
        IPositionMonitor monitor,
        IPositionRepository positionRepo,
        ITradeProposalRepository proposalRepo,
        IStrategySignalLogRepository signalRepo,
        IDhanScripMasterService scripMaster,
        ICandleFeed candleFeed,
        IOptionChainSnapshotStore oiStore,
        IRedisStateService redis,
        IVixProvider vix,
        IPortfolioService portfolioService,
        IClock clock,
        CancellationToken ct)
    {
        var nowUtc = clock.UtcNow;
        var nowIst = IstTime.ToIst(nowUtc);
        var todayIst = IstTime.TodayIst(nowUtc);
        var timeIst = IstTime.TimeOfDayIst(nowUtc);
        PortfolioSummary? portfolioSummary = null;
        try
        {
            var selected = await portfolioService.GetExecutionPortfolioAsync("default", execCfg.ExecutionMode, ct);
            portfolioSummary = await portfolioService.GetSummaryAsync(selected.PortfolioId, "default", ct);
        }
        catch
        {
            // Portfolio reporting must not make the existing overview unavailable during startup.
        }

        var (halted, haltReason) = await redis.GetSystemHaltedAsync(ct);
        var realizedPnl = await redis.GetDailyPnlAsync(todayIst, ct);
        var consecutiveLosses = await redis.GetConsecutiveLossesAsync(todayIst, ct);
        var cooldownActive = await redis.IsInCooldownAsync(tOpt.PrimaryUnderlying, ct);

        decimal unrealizedPnl = 0m;
        foreach (var pos in monitor.OpenPositions)
        {
            var ltp = await redis.GetLtpAsync(pos.OptionSecurityId, ct);
            if (ltp.HasValue)
            {
                unrealizedPnl += (ltp.Value - pos.EntryPrice) * pos.RemainingQuantity;
            }
        }

        var totalPnl = realizedPnl + unrealizedPnl;
        var maxDrawdownInr = rOpt.CapitalInr * rOpt.MaxDailyDrawdownPct;
        var drawdownUsedInr = totalPnl < 0m ? Math.Abs(totalPnl) : 0m;
        var drawdownUsedPct = maxDrawdownInr > 0m ? Math.Min(100m, Math.Round(drawdownUsedInr / maxDrawdownInr * 100m, 1)) : 0m;

        var activeFut = scripMaster.GetCurrentMonthFuture(tOpt.PrimaryUnderlying, todayIst);
        decimal? futuresLtp = activeFut is not null ? await redis.GetLtpAsync(activeFut.SecurityId, ct) : null;
        decimal? spotLtp = await redis.GetLtpAsync(tOpt.PrimarySpotSecurityId, ct);

        var warmupBars = activeFut is not null ? candleFeed.GetHistory(activeFut.SecurityId, CandleTimeframe.FiveMinutes).Count : 0;
        var minWarmupBars = Math.Max(sOpt.BollingerPeriod, Math.Max(sOpt.KeltnerPeriod, sOpt.VolumeSmaPeriod)) + sOpt.SqueezeLookbackBars;
        var latestOiSnap = oiStore.GetLatest(tOpt.PrimaryUnderlying);
        var oiSnapshotCount = oiStore.GetSnapshotCount(tOpt.PrimaryUnderlying);

        var pendingCount = 0;
        DateTime? latestProposalAtUtc = null;
        DateTime? latestSignalAtUtc = null;
        string? latestSignalSummary = null;
        var totalSignalEvaluations = 0;
        var passedSignalsCount = 0;
        var signalGateCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var closedCount = 0;
        var winRatePct = 0m;
        var recentProposalStatus = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var recentProposals = await proposalRepo.GetRecentAsync(50, ct);
            pendingCount = recentProposals.Count(p => p.Status == ProposalStatus.Notified && p.ExpiresAtUtc > nowUtc);
            latestProposalAtUtc = recentProposals.FirstOrDefault()?.CreatedAtUtc;
            foreach (var g in recentProposals.GroupBy(p => p.Status.ToString()))
            {
                recentProposalStatus[g.Key] = g.Count();
            }
        }
        catch { /* DB optional in offline mode */ }

        try
        {
            var recentSignals = await signalRepo.GetRecentAsync(100, ct);
            totalSignalEvaluations = recentSignals.Count;
            passedSignalsCount = recentSignals.Count(s => s.PassedFilters);
            foreach (var g in recentSignals.GroupBy(s => string.IsNullOrWhiteSpace(s.GateStage) ? (s.PassedFilters ? "PASSED" : "BLOCKED") : s.GateStage.ToUpperInvariant()))
            {
                signalGateCounts[g.Key] = g.Count();
            }
            if (recentSignals.Count > 0)
            {
                var s = recentSignals[0];
                latestSignalAtUtc = s.RecordedAtUtc;
                latestSignalSummary = $"{s.Direction} @ {s.FuturesPrice:0.0} (RVOL {s.Rvol:0.00}) — {s.OutcomeReason}";
            }
        }
        catch { /* DB optional in offline mode */ }

        try
        {
            var recentPositions = await positionRepo.GetRecentAsync(100, ct);
            var closed = recentPositions.Where(p => p.IsClosed).ToList();
            closedCount = closed.Count;
            if (closedCount > 0)
            {
                winRatePct = Math.Round(closed.Count(p => p.RealizedPnlInr > 0m) * 100m / closedCount, 1);
            }
        }
        catch { /* DB optional in offline mode */ }

        var isWeekday = nowIst.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday;
        var inMorning = isWeekday && timeIst >= sOpt.MorningWindowStartIst && timeIst <= sOpt.MorningWindowEndIst;
        var inAfternoon = isWeekday && timeIst >= sOpt.AfternoonWindowStartIst && timeIst <= sOpt.AfternoonWindowEndIst;
        var sessionState = !isWeekday ? "Weekend Closed"
            : timeIst < new TimeOnly(9, 15) ? "Pre-Market"
            : (inMorning || inAfternoon) ? "Entry Window Active"
            : timeIst < tOpt.HardSquareOffTimeIst ? "Monitoring Only"
            : timeIst <= new TimeOnly(15, 30) ? "Square-Off / Closing"
            : "Market Closed";

        return new
        {
            executionMode = execCfg.ExecutionMode.ToString().ToUpperInvariant(),
            portfolio = portfolioSummary,
            isSystemHalted = halted,
            haltReason,
            cooldownActive,
            sessionState,
            serverTimeUtc = nowUtc,
            serverTimeIst = nowIst.ToString("yyyy-MM-dd HH:mm:ss"),
            feeds = new
            {
                marketFeedConnected = feedStatus.IsMarketFeedConnected,
                orderFeedConnected = feedStatus.IsOrderFeedConnected,
                lastMarketTickAtUtc = feedStatus.LastMarketTickAtUtc,
                lastMarketDisconnectCode = feedStatus.LastMarketDisconnectCode
            },
            instruments = new
            {
                primaryUnderlying = tOpt.PrimaryUnderlying,
                activeFutureSymbol = activeFut?.TradingSymbol,
                activeFutureSecurityId = activeFut?.SecurityId,
                futuresLtp,
                spotLtp,
                scripMasterCount = scripMaster.AllInstruments.Count,
                scripMasterLastSyncedAtUtc = scripMaster.LastSyncedAtUtc
            },
            pnl = new
            {
                realizedInr = Math.Round(realizedPnl, 2),
                unrealizedInr = Math.Round(unrealizedPnl, 2),
                totalInr = Math.Round(totalPnl, 2),
                capitalInr = rOpt.CapitalInr,
                maxRiskPerTradeInr = Math.Round(rOpt.CapitalInr * rOpt.MaxRiskPerTradePct, 2),
                maxDailyDrawdownInr = Math.Round(maxDrawdownInr, 2),
                drawdownUsedInr = Math.Round(drawdownUsedInr, 2),
                drawdownUsedPct,
                returnOnCapitalPct = rOpt.CapitalInr > 0m ? Math.Round(totalPnl / rOpt.CapitalInr * 100m, 2) : 0m
            },
            risk = new
            {
                consecutiveLosses,
                maxConsecutiveLosses = rOpt.MaxConsecutiveLosses,
                openPositions = monitor.OpenPositions.Count,
                maxOpenPositions = rOpt.MaxOpenPositions
            },
            vix = new
            {
                current = vix.CurrentVix,
                slope5Day = vix.Vix5DaySlope,
                regimeLabel = vix.RegimeLabel,
                lowThreshold = sOpt.LowVixThreshold,
                highThreshold = sOpt.HighVixThreshold
            },
            activity = new
            {
                pendingProposalsCount = pendingCount,
                latestProposalAtUtc,
                latestSignalAtUtc,
                latestSignalSummary,
                closedTradesCount = closedCount,
                winRatePct,
                recentProposalStatus
            },
            pipelineDiagnostics = new
            {
                warmupBars,
                minWarmupBars,
                optionChainSnapshots = oiSnapshotCount,
                lastOptionChainAtUtc = latestOiSnap?.CapturedAtUtc,
                totalSignalEvaluations,
                passedSignalsCount,
                signalGateCounts,
                autoExecuteInPaperMode = execCfg.AutoExecuteInPaperMode,
                autoExecuteInLiveMode = execCfg.AutoExecuteInLiveMode,
                autoExecuteScannerSignals = execCfg.AutoExecuteScannerSignals
            },
            services = new
            {
                aiEnabled = aiOpt.Enabled && !string.IsNullOrWhiteSpace(aiOpt.ApiKey),
                aiModel = $"{aiOpt.Provider} / {aiOpt.ModelId}",
                telegramConfigured = !string.IsNullOrWhiteSpace(tgOpt.BotToken) && tgOpt.OwnerChatId != 0
            },
            generatedAtUtc = nowUtc
        };
    }

    private static object ComputeTradeStats(IReadOnlyList<PositionState> closed)
    {
        if (closed.Count == 0)
        {
            return new
            {
                totalTrades = 0,
                wins = 0,
                losses = 0,
                winRatePct = 0m,
                totalRealizedPnlInr = 0m,
                avgWinInr = 0m,
                avgLossInr = 0m,
                profitFactor = 0m,
                bestTradeInr = 0m,
                worstTradeInr = 0m,
                dailyPnlSeries = Array.Empty<object>()
            };
        }

        var wins = closed.Where(p => p.RealizedPnlInr > 0m).ToList();
        var losses = closed.Where(p => p.RealizedPnlInr < 0m).ToList();
        var grossProfit = wins.Sum(p => p.RealizedPnlInr);
        var grossLoss = Math.Abs(losses.Sum(p => p.RealizedPnlInr));

        decimal cumulative = 0m;
        var dailySeries = closed
            .GroupBy(p => IstTime.TodayIst(p.ClosedAtUtc ?? p.OpenedAtUtc))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var dayPnl = g.Sum(p => p.RealizedPnlInr);
                cumulative += dayPnl;
                return new
                {
                    dateIst = g.Key.ToString("yyyy-MM-dd"),
                    realizedPnlInr = Math.Round(dayPnl, 2),
                    cumulativePnlInr = Math.Round(cumulative, 2),
                    trades = g.Count(),
                    wins = g.Count(p => p.RealizedPnlInr > 0m)
                };
            })
            .ToList();

        return new
        {
            totalTrades = closed.Count,
            wins = wins.Count,
            losses = losses.Count,
            winRatePct = Math.Round(wins.Count * 100m / closed.Count, 1),
            totalRealizedPnlInr = Math.Round(closed.Sum(p => p.RealizedPnlInr), 2),
            avgWinInr = wins.Count > 0 ? Math.Round(wins.Average(p => p.RealizedPnlInr), 2) : 0m,
            avgLossInr = losses.Count > 0 ? Math.Round(losses.Average(p => p.RealizedPnlInr), 2) : 0m,
            profitFactor = grossLoss > 0m ? Math.Round(grossProfit / grossLoss, 2) : (grossProfit > 0m ? 99m : 0m),
            bestTradeInr = Math.Round(closed.Max(p => p.RealizedPnlInr), 2),
            worstTradeInr = Math.Round(closed.Min(p => p.RealizedPnlInr), 2),
            dailyPnlSeries = dailySeries
        };
    }

    private static object MapStrike(OptionStrikeData s) => new
    {
        s.SecurityId,
        s.LastPrice,
        s.AveragePrice,
        s.ImpliedVolatility,
        s.OpenInterest,
        oiChange = s.OpenInterest - s.PreviousOpenInterest,
        s.PreviousOpenInterest,
        s.Volume,
        s.TopBidPrice,
        s.TopBidQuantity,
        s.TopAskPrice,
        s.TopAskQuantity,
        bidAskSpreadPct = s.BidAskSpreadPct == decimal.MaxValue ? 0m : Math.Round(s.BidAskSpreadPct * 100m, 3),
        s.PreviousClosePrice,
        greeks = s.Greeks is null ? null : new
        {
            s.Greeks.Delta,
            s.Greeks.Theta,
            s.Greeks.Gamma,
            s.Greeks.Vega
        }
    };

    private static decimal ComputeMaxPainStrike(IReadOnlyList<OptionStrikeData> strikes)
    {
        var distinct = strikes.Select(s => s.StrikePrice).Distinct().OrderBy(x => x).ToList();
        if (distinct.Count == 0) return 0m;

        decimal bestStrike = distinct[0];
        decimal minPain = decimal.MaxValue;

        foreach (var expiryPrice in distinct)
        {
            decimal pain = 0m;
            foreach (var s in strikes)
            {
                if (s.OptionType == OptionType.Call && expiryPrice > s.StrikePrice)
                    pain += (expiryPrice - s.StrikePrice) * s.OpenInterest;
                else if (s.OptionType == OptionType.Put && expiryPrice < s.StrikePrice)
                    pain += (s.StrikePrice - expiryPrice) * s.OpenInterest;
            }

            if (pain < minPain)
            {
                minPain = pain;
                bestStrike = expiryPrice;
            }
        }

        return bestStrike;
    }

    private static string Truncate(string msg, int maxLen = 220)
    {
        if (string.IsNullOrWhiteSpace(msg)) return "unknown error";
        msg = msg.ReplaceLineEndings(" ").Trim();
        return msg.Length > maxLen ? msg[..maxLen] + "..." : msg;
    }
}
