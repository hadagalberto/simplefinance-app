using System.Globalization;
using System.Text.RegularExpressions;

namespace SimpleFinance.Infrastructure.Import;

/// <summary>
/// Reads OFX 1.x (SGML, leaf tags without closing tags) and OFX 2.x (XML) bank and credit card
/// statements. Only what the importer needs is read: each STMTTRN's FITID, DTPOSTED, TRNAMT, NAME
/// and MEMO, the LEDGERBAL amount and CURDEF.
/// </summary>
public static partial class OfxStatementParser
{
    public static bool LooksLikeOfx(string text) =>
        text.Contains("<OFX>", StringComparison.OrdinalIgnoreCase)
        || text.Contains("OFXHEADER", StringComparison.OrdinalIgnoreCase);

    public static ParsedStatement Parse(string text)
    {
        var transactions = new List<ParsedTransaction>();
        foreach (var body in TransactionBodies(text))
        {
            var date = ParseOfxDate(Leaf(body, "DTPOSTED"));
            var amount = StatementText.ParseAmount(Leaf(body, "TRNAMT"));
            if (date is null || amount is null)
            {
                throw new StatementFormatException("invalid_ofx_transaction",
                    "O arquivo OFX tem um lançamento sem data ou valor válido.");
            }

            var name = Leaf(body, "NAME");
            var memo = Leaf(body, "MEMO");
            // Banks put the useful text in NAME, MEMO or both. Keep both when they differ.
            string? description;
            if (string.IsNullOrWhiteSpace(name)) description = memo;
            else if (string.IsNullOrWhiteSpace(memo)) description = name;
            else if (memo.Contains(name, StringComparison.OrdinalIgnoreCase)) description = memo;
            else if (name.Contains(memo, StringComparison.OrdinalIgnoreCase)) description = name;
            else description = $"{name} {memo}";

            transactions.Add(new ParsedTransaction(
                NullIfBlank(Leaf(body, "FITID")),
                date.Value,
                amount.Value,
                StatementText.CleanDescription(string.IsNullOrWhiteSpace(description) ? Leaf(body, "TRNTYPE") ?? "Lançamento" : description)));
        }

        if (transactions.Count == 0 && !text.Contains("STMTTRN", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("BANKTRANLIST", StringComparison.OrdinalIgnoreCase))
        {
            throw new StatementFormatException("invalid_ofx", "O arquivo não parece ser um extrato OFX.");
        }

        decimal? balance = null;
        var ledger = LedgerBalance().Match(text);
        if (ledger.Success)
        {
            balance = StatementText.ParseAmount(Leaf(ledger.Groups[1].Value, "BALAMT"));
        }

        return new ParsedStatement(transactions, balance, NullIfBlank(Leaf(text, "CURDEF"))?.ToUpperInvariant());
    }

    /// <summary>
    /// The body of each STMTTRN aggregate. A few banks omit the closing tag, so without any
    /// closing tag each body runs to the next STMTTRN or the end of the transaction list.
    /// </summary>
    private static IEnumerable<string> TransactionBodies(string text)
    {
        var closed = TransactionBlock().Matches(text);
        if (closed.Count > 0)
        {
            foreach (Match block in closed) yield return block.Groups[1].Value;
            yield break;
        }

        var listEnd = text.IndexOf("</BANKTRANLIST>", StringComparison.OrdinalIgnoreCase);
        var scope = listEnd >= 0 ? text[..listEnd] : text;
        var parts = Regex.Split(scope, "<STMTTRN>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        foreach (var part in parts.Skip(1)) yield return part;
    }

    /// <summary>The text after &lt;TAG&gt; up to the next tag or line break, trimmed.</summary>
    private static string? Leaf(string body, string tag)
    {
        var match = Regex.Match(body, $@"<{tag}>([^<\r\n]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return match.Success ? System.Net.WebUtility.HtmlDecode(match.Groups[1].Value).Trim() : null;
    }

    /// <summary>OFX dates are YYYYMMDD with an optional time and zone, e.g. 20261130120000[-3:BRT].</summary>
    private static DateTime? ParseOfxDate(string? raw)
    {
        if (raw is null || raw.Length < 8) return null;
        return DateTime.TryParseExact(raw[..8], "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? DateTime.SpecifyKind(date, DateTimeKind.Utc)
            : null;
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    [GeneratedRegex(@"<STMTTRN>(.*?)</STMTTRN>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex TransactionBlock();

    [GeneratedRegex(@"<LEDGERBAL>(.*?)(?:</LEDGERBAL>|<AVAILBAL>|</STMTRS>|</CCSTMTRS>)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex LedgerBalance();
}
