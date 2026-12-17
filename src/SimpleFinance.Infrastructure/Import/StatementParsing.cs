using System.Globalization;
using System.Text;

namespace SimpleFinance.Infrastructure.Import;

/// <summary>One movement read from a statement file. Amount is signed: negative leaves the account.</summary>
public sealed record ParsedTransaction(string? ExternalId, DateTime Date, decimal Amount, string Description);

/// <summary>
/// A parsed statement: its movements, the closing balance when the file states one, and how many
/// lines were left out because they were balance lines or could not be read.
/// </summary>
public sealed record ParsedStatement(
    IReadOnlyList<ParsedTransaction> Transactions, decimal? Balance, string? CurrencyCode, int SkippedLines = 0);

/// <summary>A file the importer cannot read. The message is shown to the user.</summary>
public sealed class StatementFormatException(string code, string message) : Exception(message)
{
    /// <summary>Stable error code for the API response.</summary>
    public string Code { get; } = code;
}

internal static class StatementText
{
    static StatementText()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>
    /// Decodes a statement. Brazilian banks often export OFX and CSV in Windows-1252, so bytes that
    /// are not valid UTF-8 are read as Windows-1252.
    /// </summary>
    public static string Decode(byte[] bytes)
    {
        var span = bytes.AsSpan();
        if (span.StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) span = span[3..];
        try
        {
            return StrictUtf8.GetString(span);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252).GetString(span);
        }
    }

    /// <summary>
    /// Parses an amount as Brazilian and international exports write it: "R$ -1.234,56",
    /// "-1234.56", "1,234.56", "(1.234,56)" or "1.234,56-". Returns null when it is not a number.
    /// </summary>
    public static decimal? ParseAmount(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = new StringBuilder();
        foreach (var c in raw.Trim())
        {
            if (!char.IsWhiteSpace(c)) text.Append(c);
        }
        var s = text.ToString();
        foreach (var prefix in new[] { "R$", "US$", "$" })
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) s = s[prefix.Length..];
        }

        var negative = false;
        if (s.StartsWith('(') && s.EndsWith(')')) { negative = true; s = s[1..^1]; }
        if (s.EndsWith('-')) { negative = !negative; s = s[..^1]; }
        if (s.StartsWith('+')) s = s[1..];
        if (s.StartsWith('-')) { negative = !negative; s = s[1..]; }
        foreach (var prefix in new[] { "R$", "US$", "$" })
        {
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) s = s[prefix.Length..];
        }
        if (s.Length == 0 || s.Any(c => !char.IsAsciiDigit(c) && c != '.' && c != ',')) return null;

        var lastDot = s.LastIndexOf('.');
        var lastComma = s.LastIndexOf(',');
        string normalized;
        if (lastDot >= 0 && lastComma >= 0)
        {
            // Both present: the one that comes last is the decimal separator.
            var decimalSep = lastDot > lastComma ? '.' : ',';
            var groupSep = decimalSep == '.' ? ',' : '.';
            normalized = s.Replace(groupSep.ToString(), "").Replace(decimalSep, '.');
        }
        else if (lastDot >= 0 || lastComma >= 0)
        {
            var sep = lastDot >= 0 ? '.' : ',';
            var parts = s.Split(sep);
            // "1.234.567" or "1,234" with groups of exactly three digits is a grouped integer.
            var grouped = parts.Length > 1 && parts[0].Length is >= 1 and <= 3
                && parts.Skip(1).All(p => p.Length == 3)
                && (parts.Length > 2 || sep == '.');
            normalized = grouped
                ? string.Concat(parts)
                : parts.Length == 2 ? $"{parts[0]}.{parts[1]}" : "";
        }
        else
        {
            normalized = s;
        }

        if (!decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
        {
            return null;
        }
        return negative ? -value : value;
    }

    private static readonly string[] DateFormats =
    [
        "dd/MM/yyyy", "d/M/yyyy", "dd/MM/yy", "d/M/yy", "yyyy-MM-dd", "dd-MM-yyyy", "dd.MM.yyyy", "yyyy/MM/dd",
        "yyyyMMdd",
    ];

    /// <summary>
    /// Parses the calendar day of a statement line and returns it as midnight UTC, the form
    /// Pluggy uses for a day without a time. A time part after the date is ignored.
    /// </summary>
    public static DateTime? ParseDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = raw.Trim();
        var cut = text.IndexOfAny([' ', 'T']);
        if (cut > 0) text = text[..cut];
        if (DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return DateTime.SpecifyKind(date.Date, DateTimeKind.Utc);
        }
        return null;
    }

    /// <summary>Collapses whitespace and trims a description to the stored length.</summary>
    public static string CleanDescription(string? raw, int maxLength = 512)
    {
        var collapsed = string.Join(' ', (raw ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return collapsed.Length <= maxLength ? collapsed : collapsed[..maxLength];
    }
}
