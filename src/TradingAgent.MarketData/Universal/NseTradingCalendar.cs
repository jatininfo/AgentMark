using TradingAgent.Domain.Interfaces;
using TradingAgent.Domain.Time;
using TradingAgent.Domain.Universal;

namespace TradingAgent.MarketData.Universal;

/// <summary>
/// NSE India trading calendar with configured official holiday list (2025-2026)
/// so scanners never assume every weekday is a valid trading session.
/// </summary>
public sealed class NseTradingCalendar : ITradingCalendar
{
    private static readonly Dictionary<DateOnly, string> Holidays = new()
    {
        // 2025 NSE Holidays
        [new DateOnly(2025, 2, 26)] = "Mahashivratri",
        [new DateOnly(2025, 3, 14)] = "Holi",
        [new DateOnly(2025, 3, 31)] = "Id-Ul-Fitr (Ramadan Eid)",
        [new DateOnly(2025, 4, 10)] = "Shri Mahavir Jayanti",
        [new DateOnly(2025, 4, 14)] = "Dr. Baba Saheb Ambedkar Jayanti",
        [new DateOnly(2025, 4, 18)] = "Good Friday",
        [new DateOnly(2025, 5, 1)] = "Maharashtra Day",
        [new DateOnly(2025, 8, 15)] = "Independence Day",
        [new DateOnly(2025, 8, 27)] = "Ganesh Chaturthi",
        [new DateOnly(2025, 10, 2)] = "Mahatma Gandhi Jayanti / Dussehra",
        [new DateOnly(2025, 10, 21)] = "Diwali Laxmi Pujan (Muhurat)",
        [new DateOnly(2025, 10, 22)] = "Diwali-Balipratipada",
        [new DateOnly(2025, 11, 5)] = "Prakash Gurpurb Sri Guru Nanak Dev",
        [new DateOnly(2025, 12, 25)] = "Christmas",
        // 2026 NSE Holidays (official weekday closures)
        [new DateOnly(2026, 1, 26)] = "Republic Day",
        [new DateOnly(2026, 3, 3)] = "Holi",
        [new DateOnly(2026, 3, 26)] = "Shri Ram Navami",
        [new DateOnly(2026, 3, 31)] = "Shri Mahavir Jayanti",
        [new DateOnly(2026, 4, 3)] = "Good Friday",
        [new DateOnly(2026, 4, 14)] = "Dr. Baba Saheb Ambedkar Jayanti",
        [new DateOnly(2026, 5, 1)] = "Maharashtra Day",
        [new DateOnly(2026, 5, 28)] = "Bakri Id",
        [new DateOnly(2026, 6, 26)] = "Muharram",
        [new DateOnly(2026, 9, 14)] = "Ganesh Chaturthi",
        [new DateOnly(2026, 10, 2)] = "Mahatma Gandhi Jayanti",
        [new DateOnly(2026, 10, 20)] = "Dussehra",
        [new DateOnly(2026, 11, 10)] = "Diwali-Balipratipada",
        [new DateOnly(2026, 11, 24)] = "Prakash Gurpurb Sri Guru Nanak Dev",
        [new DateOnly(2026, 12, 25)] = "Christmas"
    };

    private static readonly TimeOnly PreOpen = new(9, 0);
    private static readonly TimeOnly MarketOpen = new(9, 15);
    private static readonly TimeOnly MarketClose = new(15, 30);
    private readonly IClock _clock;

    public NseTradingCalendar(IClock clock) => _clock = clock;

    public TradingSessionInfo GetSession(DateOnly dateIst)
    {
        var isWeekend = dateIst.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var isHoliday = Holidays.TryGetValue(dateIst, out var holidayName);
        var isTradingDay = !isWeekend && !isHoliday;

        return new TradingSessionInfo(
            dateIst,
            isTradingDay,
            isHoliday,
            holidayName,
            IsSpecialSession: false,
            MarketOpen,
            MarketClose,
            PreOpen,
            MarketClose,
            "NSE Built-in Official Calendar (2025-2026)",
            _clock.UtcNow);
    }

    public bool IsTradingDay(DateOnly dateIst) => GetSession(dateIst).IsTradingDay;

    public bool IsMarketOpen(DateTimeOffset nowUtc)
    {
        var ist = IstTime.ToIst(nowUtc.UtcDateTime);
        var date = DateOnly.FromDateTime(ist);
        var time = TimeOnly.FromDateTime(ist);
        return IsTradingDay(date) && time >= MarketOpen && time <= MarketClose;
    }

    public DateOnly GetLatestCompletedSession(DateTimeOffset nowUtc)
    {
        var ist = IstTime.ToIst(nowUtc.UtcDateTime);
        var date = DateOnly.FromDateTime(ist);
        var time = TimeOnly.FromDateTime(ist);

        // If today is a trading day and session has already closed (after 15:40 IST), today counts as completed.
        if (IsTradingDay(date) && time >= new TimeOnly(15, 40))
        {
            return date;
        }

        // Otherwise walk backward to the previous trading day.
        var cursor = date.AddDays(-1);
        for (var i = 0; i < 15; i++)
        {
            if (IsTradingDay(cursor)) return cursor;
            cursor = cursor.AddDays(-1);
        }

        return date.AddDays(-1);
    }

    public IReadOnlyList<TradingSessionInfo> GetUpcomingHolidays(DateOnly fromDateIst, int count = 15) =>
        Holidays
            .Where(kv => kv.Key >= fromDateIst)
            .OrderBy(kv => kv.Key)
            .Take(Math.Clamp(count, 1, 50))
            .Select(kv => GetSession(kv.Key))
            .ToList();
}
