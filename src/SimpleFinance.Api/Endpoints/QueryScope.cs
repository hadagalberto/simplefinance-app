using SimpleFinance.Domain.Enums;

namespace SimpleFinance.Api.Endpoints;

/// <summary>
/// The optional <c>scope</c> query parameter that narrows a read to personal (PF) or business (PJ)
/// accounts: <c>scope=Personal</c> or <c>scope=Business</c>, case-insensitive. Absent or empty means
/// everything. Any other value is a 400, so a typo never silently shows the unfiltered totals.
/// </summary>
internal static class QueryScope
{
    public const string InvalidMessage = "scope must be Personal or Business.";

    public static bool TryParse(string? raw, out AccountScope? scope)
    {
        scope = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var value = raw.Trim();
        if (char.IsDigit(value[0]) || value[0] == '-'
            || !Enum.TryParse<AccountScope>(value, ignoreCase: true, out var parsed)
            || !Enum.IsDefined(parsed))
        {
            return false;
        }

        scope = parsed;
        return true;
    }

    public static IResult Invalid() => Results.BadRequest(new { error = InvalidMessage });
}
