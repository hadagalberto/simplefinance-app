using System.Globalization;
using SimpleFinance.Application.Common;

namespace SimpleFinance.Api.Endpoints;

internal static class QueryDates
{
    public static DateTime AsUtc(DateTime value) => value.Kind == DateTimeKind.Local
        ? value.ToUniversalTime()
        : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    public static DateTime InclusiveEnd(HttpRequest request, DateTime value)
    {
        if (DateOnly.TryParseExact(request.Query["dateTo"].FirstOrDefault(), "yyyy-MM-dd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            return UtcCalendar.EndOfDay(day);
        }

        return AsUtc(value);
    }
}
