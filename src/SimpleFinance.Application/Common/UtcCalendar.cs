namespace SimpleFinance.Application.Common;

public static class UtcCalendar
{
    // PostgreSQL stores timestamps to microsecond precision.
    public static DateTime EndOfDay(DateOnly day) =>
        day.ToDateTime(new TimeOnly(23, 59, 59, 999, 999), DateTimeKind.Utc);

    public static (DateTime Start, DateTime End) MonthBounds(int year, int month) =>
        (new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc),
            EndOfDay(new DateOnly(year, month, DateTime.DaysInMonth(year, month))));
}
