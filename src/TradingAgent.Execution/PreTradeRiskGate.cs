using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.Execution;

/// <summary>
/// Second deterministic safety gate executed immediately after human Telegram approval.
/// Enforces kill-switch, TTL expiry, cooldown, live slippage tolerance, daily loss limits, and margin.
/// </summary>
public sealed class PreTradeRiskGate : IPreTradeRiskGate
{
    private readonly RiskOptions _riskOptions;
    private readonly TradingOptions _tradingOptions;
    private readonly IRedisStateService _redis;
    private readonly IPositionMonitor _positionMonitor;
    private readonly IDhanRestClient _dhanRestClient;
    private readonly IClock _clock;
    private readonly IPortfolioService? _portfolioService;
    private readonly ILogger<PreTradeRiskGate> _logger;

    public PreTradeRiskGate(
        IOptions<RiskOptions> riskOptions,
        IOptions<TradingOptions> tradingOptions,
        IRedisStateService redis,
        IPositionMonitor positionMonitor,
        IDhanRestClient dhanRestClient,
        IClock clock,
        ILogger<PreTradeRiskGate> logger,
        IPortfolioService? portfolioService = null)
    {
        _riskOptions = riskOptions.Value;
        _tradingOptions = tradingOptions.Value;
        _redis = redis;
        _positionMonitor = positionMonitor;
        _dhanRestClient = dhanRestClient;
        _clock = clock;
        _portfolioService = portfolioService;
        _logger = logger;
    }

    public async Task<RiskGateResult> ValidateAsync(TradeProposal proposal, int requestedLots, CancellationToken ct = default)
    {
        var nowUtc = _clock.UtcNow;
        var todayIst = IstTime.TodayIst(nowUtc);

        // 1. State & TTL expiry check.
        if (proposal.Status != ProposalStatus.Notified)
        {
            return Reject($"Proposal state is {proposal.Status} (expected Notified).");
        }

        if (nowUtc > proposal.ExpiresAtUtc)
        {
            return Reject($"Proposal expired at {proposal.ExpiresAtUtc:O} (now {nowUtc:O}).");
        }

        if (_portfolioService is not null && proposal.PortfolioId is null)
        {
            return Reject("Trade proposal has no portfolio assigned.");
        }

        var portfolioRisk = proposal.Lots > 0
            ? proposal.MaxRiskInr * requestedLots / proposal.Lots
            : proposal.MaxRiskInr;
        if (_portfolioService is not null &&
            !await _portfolioService.CanOpenPositionAsync(proposal.PortfolioId!.Value, "default", portfolioRisk, ct))
        {
            var summary = await _portfolioService.GetSummaryAsync(proposal.PortfolioId.Value, "default", ct);
            var reason = summary is null
                ? "Portfolio buying power or portfolio risk cap is insufficient. Deposit funds on the Portfolio tab or adjust Risk Cap."
                : summary.AvailableBuyingPowerInr < portfolioRisk
                    ? $"Portfolio '{summary.Name}' buying power ₹{summary.AvailableBuyingPowerInr:N2} is below required ₹{portfolioRisk:N2}. Deposit funds on the Portfolio tab to trade."
                    : $"Portfolio '{summary.Name}' risk cap ₹{summary.PortfolioRiskCapInr:N2} would be exceeded (required ₹{portfolioRisk:N2}). Increase Risk Cap on Portfolio tab or close an open position.";
            return Reject(reason);
        }

        // 2. Kill-switch check.
        var (halted, haltReason) = await _redis.GetSystemHaltedAsync(ct);
        if (halted)
        {
            return Reject($"System is halted: {haltReason ?? "kill-switch active"}.");
        }

        // 3. Symbol cooldown check.
        if (await _redis.IsInCooldownAsync(proposal.Underlying, ct))
        {
            return Reject($"{proposal.Underlying} is in {_riskOptions.SymbolCooldownMinutes}-minute post-stop-out cooldown.");
        }

        // 4. Daily consecutive loss breaker.
        var consecutiveLosses = await _redis.GetConsecutiveLossesAsync(todayIst, ct);
        if (consecutiveLosses >= _riskOptions.MaxConsecutiveLosses)
        {
            return Reject($"Daily consecutive loss limit reached ({consecutiveLosses}/{_riskOptions.MaxConsecutiveLosses}).");
        }

        // 5. Daily drawdown breaker (4.0% of capital).
        var dailyPnl = await _redis.GetDailyPnlAsync(todayIst, ct);
        var maxDailyLossInr = _riskOptions.CapitalInr * _riskOptions.MaxDailyDrawdownPct;
        if (dailyPnl <= -maxDailyLossInr)
        {
            return Reject($"Daily drawdown limit breached (P&L ₹{dailyPnl:N2} <= -₹{maxDailyLossInr:N2}).");
        }

        // 6. Open positions cap.
        if (_positionMonitor.OpenPositions.Count >= _riskOptions.MaxOpenPositions)
        {
            return Reject($"Max open positions reached ({_positionMonitor.OpenPositions.Count}/{_riskOptions.MaxOpenPositions}).");
        }

        // 7. Live slippage check (<= 3.0%).
        var currentLtp = await _redis.GetLtpAsync(proposal.Contract.SecurityId, ct);
        decimal? slippagePct = null;
        if (currentLtp.HasValue && currentLtp.Value > 0m && proposal.EntryPrice > 0m)
        {
            slippagePct = Math.Abs(currentLtp.Value - proposal.EntryPrice) / proposal.EntryPrice;
            if (slippagePct.Value > _riskOptions.MaxSlippagePct)
            {
                return new RiskGateResult(
                    false,
                    $"Live slippage {slippagePct.Value * 100m:0.00}% exceeds max {_riskOptions.MaxSlippagePct * 100m:0.00}% (proposal ₹{proposal.EntryPrice:0.00}, live ₹{currentLtp.Value:0.00}).",
                    currentLtp.Value,
                    slippagePct.Value);
            }
        }

        // 8. Margin verification (identical math in LIVE and PAPER; only the funding source differs:
        //    LIVE reads real broker funds, PAPER uses simulated equity = CapitalInr + dailyPnl).
        var requiredMargin = (currentLtp ?? proposal.EntryPrice) * requestedLots * proposal.Contract.LotSize;
        if (_tradingOptions.ExecutionMode == ExecutionMode.Live)
        {
            try
            {
                var funds = await _dhanRestClient.GetFundLimitAsync(ct);
                if (funds.AvailableBalance < requiredMargin)
                {
                    return new RiskGateResult(
                        false,
                        $"Insufficient margin: available ₹{funds.AvailableBalance:N2}, required ₹{requiredMargin:N2}.",
                        currentLtp,
                        slippagePct);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to verify DhanHQ margin during LIVE PreTradeRiskGate");
                return new RiskGateResult(false, $"Unable to verify broker margin: {ex.Message}", currentLtp, slippagePct);
            }
        }
        else
        {
            var simulatedAvailable = _riskOptions.CapitalInr + dailyPnl;
            if (simulatedAvailable < requiredMargin)
            {
                return new RiskGateResult(
                    false,
                    $"Insufficient simulated margin (PAPER): available ₹{simulatedAvailable:N2}, required ₹{requiredMargin:N2}.",
                    currentLtp,
                    slippagePct);
            }
        }

        // 9. Per-trade capital allocation cap (hard-capped at 25% of CapitalInr).
        var maxTradeCapital = _riskOptions.EffectiveMaxCapitalPerTradeInr;
        if (requiredMargin > maxTradeCapital)
        {
            return new RiskGateResult(
                false,
                $"Trade capital ₹{requiredMargin:N2} exceeds per-trade capital cap ₹{maxTradeCapital:N2} ({_riskOptions.EffectivePerTradeCapitalPct * 100m:0.##}% of ₹{_riskOptions.CapitalInr:N0}).",
                currentLtp,
                slippagePct);
        }

        return new RiskGateResult(true, "All pre-trade risk gates passed.", currentLtp, slippagePct);
    }

    private static RiskGateResult Reject(string reason) => new(false, reason);
}
