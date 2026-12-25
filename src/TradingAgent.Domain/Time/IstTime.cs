namespace TradingAgent.Domain.Time;

public interface IClock
{
    DateTime UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public DateTime UtcNow => DateTime.UtcNow;
}

public static class IstTime
{
    private static readonly TimeZoneInfo IstZone = ResolveIstTimeZone();

    public static DateTime ToIst(DateTime utcDateTime)
    {
        var normalized = utcDateTime.Kind == DateTimeKind.Utc
            ? utcDateTime
            : DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc);
        return TimeZoneInfo.ConvertTimeFromUtc(normalized, IstZone);
    }

    public static DateTime ToUtc(DateTime istLocalDateTime)
    {
        var unspecified = DateTime.SpecifyKind(istLocalDateTime, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(unspecified, IstZone);
    }

    public static DateOnly TodayIst(DateTime utcNow) => DateOnly.FromDateTime(ToIst(utcNow));

    public static TimeOnly TimeOfDayIst(DateTime utcNow) => TimeOnly.FromDateTime(ToIst(utcNow));

    public static DateTime MarketOpenUtc(DateOnly tradingDateIst) =>
        ToUtc(tradingDateIst.ToDateTime(new TimeOnly(9, 15, 0)));

    public static int TradingDaysBetween(DateOnly fromInclusive, DateOnly toInclusive)
    {
        if (toInclusive <= fromInclusive) return 0;

        var days = 0;
        var cursor = fromInclusive.AddDays(1);
        while (cursor <= toInclusive)
        {
            if (cursor.DayOfWeek is not DayOfWeek.Saturday and not DayOfWeek.Sunday)
            {
                days++;
            }
            cursor = cursor.AddDays(1);
        }
        return days;
    }

    private static TimeZoneInfo ResolveIstTimeZone()
    {
        foreach (var id in new[] { "Asia/Kolkata", "India Standard Time" })
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (TimeZoneNotFoundException)
            {
            }
            catch (InvalidTimeZoneException)
            {
            }
        }

        return TimeZoneInfo.CreateCustomTimeZone("IST", TimeSpan.FromHours(5.5), "India Standard Time", "IST");
    }
}
