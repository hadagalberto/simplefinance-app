using System.Globalization;
using System.Text;

namespace SimpleFinance.Infrastructure.Import;

/// <summary>
/// Reads the CSV statements Brazilian banks and cards export. Columns are found by their header
/// (Portuguese or English, accents and case ignored): a date, a description and either one signed
/// amount column or separate credit and debit columns, plus an optional id and balance. The
/// delimiter (comma, semicolon or tab) is detected, and up to 20 lines before the header, such as
/// a bank's title block, are skipped. "Saldo" lines are balance rows, not movements, and are skipped.
/// </summary>
public static class CsvStatementParser
{
    private const int MaxPreambleLines = 20;

    private static readonly string[] DateHeaders =
        ["data", "date", "data lancamento", "data do lancamento", "data movimento", "data da transacao", "data transacao", "dt lancamento", "data compra"];
    private static readonly string[] DescriptionHeaders =
        ["descricao", "historico", "lancamento", "description", "title", "titulo", "memo", "estabelecimento", "detalhes", "descricao do lancamento", "historico do lancamento"];
    private static readonly string[] AmountHeaders =
        ["valor", "amount", "valor (r$)", "valor r$", "quantia", "valor do lancamento", "valor lancamento"];
    private static readonly string[] CreditHeaders = ["entrada", "entradas", "credito", "creditos", "credit", "credito (r$)", "entrada (r$)"];
    private static readonly string[] DebitHeaders = ["saida", "saidas", "debito", "debitos", "debit", "debito (r$)", "saida (r$)"];
    private static readonly string[] IdHeaders = ["identificador", "id", "id transacao", "fitid", "codigo", "documento"];
    private static readonly string[] BalanceHeaders = ["saldo", "balance", "saldo (r$)"];

    public static ParsedStatement Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        for (var headerIndex = 0; headerIndex < Math.Min(lines.Length, MaxPreambleLines); headerIndex++)
        {
            if (string.IsNullOrWhiteSpace(lines[headerIndex])) continue;
            var delimiter = DetectDelimiter(lines[headerIndex]);
            var headers = SplitLine(lines[headerIndex], delimiter).Select(NormalizeHeader).ToArray();
            var columns = Columns.Find(headers);
            if (columns is not null)
            {
                return ParseRows(lines.Skip(headerIndex + 1), delimiter, columns);
            }
        }

        throw new StatementFormatException("csv_columns",
            "Não encontrei as colunas do extrato. O CSV precisa de um cabeçalho com data, descrição e valor "
            + "(ou colunas separadas de entrada e saída).");
    }

    private static ParsedStatement ParseRows(IEnumerable<string> lines, char delimiter, Columns columns)
    {
        var transactions = new List<ParsedTransaction>();
        decimal? lastBalance = null;
        var skipped = 0;

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var cells = SplitLine(line, delimiter);
            string? Cell(int? index) => index is { } i && i < cells.Count ? cells[i] : null;

            var description = StatementText.CleanDescription(Cell(columns.Description));
            if (NormalizeHeader(description).StartsWith("saldo", StringComparison.Ordinal))
            {
                // "Saldo anterior" / "Saldo do dia" lines carry a balance in the amount column.
                skipped++;
                continue;
            }

            var date = StatementText.ParseDate(Cell(columns.Date));
            decimal? amount = columns.Amount is not null
                ? StatementText.ParseAmount(Cell(columns.Amount))
                : CombineCreditDebit(StatementText.ParseAmount(Cell(columns.Credit)), StatementText.ParseAmount(Cell(columns.Debit)));

            if (date is null || amount is null)
            {
                skipped++;
                continue;
            }

            if (StatementText.ParseAmount(Cell(columns.Balance)) is { } balance) lastBalance = balance;

            var externalId = Cell(columns.Id)?.Trim();
            transactions.Add(new ParsedTransaction(
                string.IsNullOrWhiteSpace(externalId) ? null : externalId,
                date.Value,
                amount.Value,
                description.Length == 0 ? "Lançamento" : description));
        }

        return new ParsedStatement(transactions, lastBalance, null, skipped);
    }

    /// <summary>Separate credit and debit columns: a debit always leaves the account, whatever its sign.</summary>
    private static decimal? CombineCreditDebit(decimal? credit, decimal? debit)
    {
        if (credit is { } c && c != 0) return Math.Abs(c);
        if (debit is { } d && d != 0) return -Math.Abs(d);
        return credit is not null || debit is not null ? 0m : null;
    }

    private static char DetectDelimiter(string headerLine)
    {
        var counts = new Dictionary<char, int> { [';'] = 0, [','] = 0, ['\t'] = 0 };
        var quoted = false;
        foreach (var c in headerLine)
        {
            if (c == '"') quoted = !quoted;
            else if (!quoted && counts.ContainsKey(c)) counts[c]++;
        }
        return counts.OrderByDescending(kv => kv.Value).First().Key;
    }

    /// <summary>Splits one CSV line, honouring double-quoted fields with "" escapes.</summary>
    private static List<string> SplitLine(string line, char delimiter)
    {
        var cells = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else current.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == delimiter) { cells.Add(current.ToString().Trim()); current.Clear(); }
            else current.Append(c);
        }
        cells.Add(current.ToString().Trim());
        return cells;
    }

    /// <summary>Lower case, no accents, single spaces: "Descrição  do Lançamento" -> "descricao do lancamento".</summary>
    private static string NormalizeHeader(string value)
    {
        var decomposed = value.Trim().Trim('"').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) builder.Append(char.ToLowerInvariant(c));
        }
        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private sealed record Columns(int Date, int? Description, int? Amount, int? Credit, int? Debit, int? Id, int? Balance)
    {
        public static Columns? Find(string[] headers)
        {
            int? Index(string[] names)
            {
                for (var i = 0; i < headers.Length; i++)
                {
                    if (names.Contains(headers[i])) return i;
                }
                return null;
            }

            var date = Index(DateHeaders);
            var amount = Index(AmountHeaders);
            var credit = Index(CreditHeaders);
            var debit = Index(DebitHeaders);
            if (date is null || (amount is null && (credit is null || debit is null))) return null;

            return new Columns(date.Value, Index(DescriptionHeaders), amount, credit, debit, Index(IdHeaders), Index(BalanceHeaders));
        }
    }
}
