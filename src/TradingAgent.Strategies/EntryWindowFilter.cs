using TradingAgent.Domain.Configuration;
using TradingAgent.Domain.Time;

namespace TradingAgent.Strategies;

public sealed class EntryWindowFilter
{
    private readonly StrategyOptions _options;

    public EntryWindowFilter(StrategyOptions options)
    {
        _options = options;
    }

    public bool IsEntryAllowed(DateTime utcTime, out string reason)
    {
        var ist = IstTime.TimeOfDayIst(utcTime);

        if (ist >= _options.MorningWindowStartIst && ist <= _options.MorningWindowEndIst)
        {
            reason = $"Morning window ({ist:HH\\:mm\\:ss} IST)";
            return true;
        }

        if (ist >= _options.AfternoonWindowStartIst && ist <= _options.AfternoonWindowEndIst)
        {
            reason = $"Afternoon window ({ist:HH\\:mm\\:ss} IST)";
            return true;
        }

        reason = $"Outside active entry windows ({ist:HH\\:mm\\:ss} IST dead zone)";
        return false;
    }
}
