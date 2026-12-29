using System.Collections.Concurrent;
using TradingAgent.Domain.Enums;
using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Models;
using TradingAgent.Domain.Time;

namespace TradingAgent.MarketData;

/// <summary>
/// Maintains rolling Option Chain snapshots per underlying to evaluate 15-minute OI unwinding catalysts.
/// </summary>
public sealed class OptionChainSnapshotStore : IOptionChainSnapshotStore
{
    private const int MaxSnapshotsPerUnderlying = 120; // ~2 hours at 60s poll interval
    private readonly ConcurrentDictionary<string, List<OptionChainSnapshot>> _snapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sync = new();
    private readonly IClock _clock;

    public OptionChainSnapshotStore(IClock clock)
    {
        _clock = clock;
    }

    public void RecordSnapshot(OptionChainSnapshot snapshot)
    {
        lock (_sync)
        {
            var list = _snapshots.GetOrAdd(snapshot.Underlying, _ => new List<OptionChainSnapshot>(MaxSnapshotsPerUnderlying));
            list.Add(snapshot);
            if (list.Count > MaxSnapshotsPerUnderlying)
            {
                list.RemoveRange(0, list.Count - MaxSnapshotsPerUnderlying);
            }
        }
    }

    public OptionChainSnapshot? GetLatest(string underlying)
    {
        lock (_sync)
        {
            return _snapshots.TryGetValue(underlying, out var list) && list.Count > 0
                ? list[^1]
                : null;
        }
    }

    public int GetSnapshotCount(string underlying)
    {
        lock (_sync)
        {
            return _snapshots.TryGetValue(underlying, out var list) ? list.Count : 0;
        }
    }

    public OiChangeEvaluation EvaluateOiUnwinding(
        string underlying,
        decimal futuresPrice,
        TradeDirection direction,
        int lookbackMinutes,
        decimal dominanceRatio)
    {
        OptionChainSnapshot? latest;
        OptionChainSnapshot? baseline;
        int sameExpiryCount;

        lock (_sync)
        {
            if (!_snapshots.TryGetValue(underlying, out var list) || list.Count == 0)
            {
                return new OiChangeEvaluation(false, 0, 0, null, null, "No Option Chain snapshot available (0 snapshots)");
            }

            latest = list[^1];
            sameExpiryCount = list.Count(s => s.ExpiryDate == latest.ExpiryDate);
            var targetTime = latest.CapturedAtUtc.AddMinutes(-Math.Max(1, lookbackMinutes));
            baseline = list
                .Where(s => s.CapturedAtUtc <= targetTime && s.ExpiryDate == latest.ExpiryDate)
                .OrderByDescending(s => s.CapturedAtUtc)
                .FirstOrDefault()
                ?? list.FirstOrDefault(s => s.ExpiryDate == latest.ExpiryDate && s != latest);
        }

        if (baseline is null)
        {
            // Explicitly require at least 2 snapshots for the same expiry to avoid unreliable morning OI deltas.
            return new OiChangeEvaluation(false, 0, 0, null, null, $"Warming 15m OI history ({sameExpiryCount}/2 snapshots for {latest.ExpiryDate:yyyy-MM-dd})");
        }

        var distinctStrikes = latest.Strikes.Select(s => s.StrikePrice).Distinct().OrderBy(k => k).ToList();
        if (distinctStrikes.Count == 0)
        {
            return new OiChangeEvaluation(false, 0, 0, null, null, "Option chain has no strikes");
        }

        var atmIndex = 0;
        var minDist = decimal.MaxValue;
        for (var i = 0; i < distinctStrikes.Count; i++)
        {
            var dist = Math.Abs(distinctStrikes[i] - futuresPrice);
            if (dist < minDist)
            {
                minDist = dist;
                atmIndex = i;
            }
        }

        // Spec §4.4: ATM and +1 OTM Call strikes (for Long CE) or ATM and -1 OTM Put strikes (for Short PE).
        var targetStrikes = new List<decimal>(2) { distinctStrikes[atmIndex] };
        if (direction == TradeDirection.LongCE && atmIndex + 1 < distinctStrikes.Count)
        {
            targetStrikes.Add(distinctStrikes[atmIndex + 1]);
        }
        else if (direction == TradeDirection.ShortPE && atmIndex - 1 >= 0)
        {
            targetStrikes.Add(distinctStrikes[atmIndex - 1]);
        }

        long callDelta = 0, putDelta = 0, callBase = 0, putBase = 0;
        foreach (var strike in targetStrikes)
        {
            var curCe = latest.FindStrike(strike, OptionType.Call);
            var oldCe = baseline.FindStrike(strike, OptionType.Call);
            if (curCe is not null && oldCe is not null)
            {
                callDelta += curCe.OpenInterest - oldCe.OpenInterest;
                callBase += oldCe.OpenInterest;
            }

            var curPe = latest.FindStrike(strike, OptionType.Put);
            var oldPe = baseline.FindStrike(strike, OptionType.Put);
            if (curPe is not null && oldPe is not null)
            {
                putDelta += curPe.OpenInterest - oldPe.OpenInterest;
                putBase += oldPe.OpenInterest;
            }
        }

        decimal? callPct = callBase > 0 ? Math.Round(callDelta * 100m / callBase, 2) : null;
        decimal? putPct = putBase > 0 ? Math.Round(putDelta * 100m / putBase, 2) : null;

        if (direction == TradeDirection.LongCE)
        {
            var unwinding = callDelta < 0;
            var putDominance = callDelta >= 0 && putDelta > 0 && (callDelta == 0 || putDelta >= callDelta * dominanceRatio);
            var passed = unwinding || putDominance;
            var reason = unwinding
                ? $"Call OI unwound ({callDelta:N0}, {callPct?.ToString("0.00") ?? "n/a"}%) at ATM/+1 OTM over ~{lookbackMinutes}m"
                : putDominance
                    ? $"Put OI addition ({putDelta:N0}) outpaced Call OI ({callDelta:N0}) by >= {dominanceRatio:0.0}x"
                    : $"No CE OI catalyst (CE ΔOI={callDelta:N0}, PE ΔOI={putDelta:N0})";
            return new OiChangeEvaluation(passed, callDelta, putDelta, callPct, putPct, reason);
        }
        else
        {
            var unwinding = putDelta < 0;
            var callDominance = putDelta >= 0 && callDelta > 0 && (putDelta == 0 || callDelta >= putDelta * dominanceRatio);
            var passed = unwinding || callDominance;
            var reason = unwinding
                ? $"Put OI unwound ({putDelta:N0}, {putPct?.ToString("0.00") ?? "n/a"}%) at ATM/-1 OTM over ~{lookbackMinutes}m"
                : callDominance
                    ? $"Call OI addition ({callDelta:N0}) outpaced Put OI ({putDelta:N0}) by >= {dominanceRatio:0.0}x"
                    : $"No PE OI catalyst (CE ΔOI={callDelta:N0}, PE ΔOI={putDelta:N0})";
            return new OiChangeEvaluation(passed, callDelta, putDelta, callPct, putPct, reason);
        }
    }
}
