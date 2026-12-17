using System.Security.Cryptography;
using System.Text;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using SimpleFinance.Application.Sync;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Jobs;
using SimpleFinance.Infrastructure.Persistence;

namespace SimpleFinance.Infrastructure.Import;

public sealed record StatementImportResult(int Imported, int Duplicates, int Skipped, decimal Balance);

/// <summary>
/// Imports an OFX or CSV statement into a manual account (one not synced by Pluggy). Each line
/// gets a stable id derived from the file's own id (OFX FITID, a CSV id column) or, without one,
/// from its date, amount, description and position among identical lines, so importing the same
/// or an overlapping statement again skips what is already there. New lines go through the same
/// category rules as synced transactions, and the AI follow-up jobs are queued afterwards.
/// </summary>
public sealed class StatementImportService(
    SimpleFinanceDbContext db,
    ICategorizationService categorizationService,
    IBackgroundJobClient jobClient)
{
    public const int MaxFileBytes = 5 * 1024 * 1024;
    public const int MaxTransactions = 20_000;
    private const string IdPrefix = "import:";

    public static ParsedStatement Parse(byte[] content, string? fileName)
    {
        if (content.Length == 0)
        {
            throw new StatementFormatException("empty_file", "O arquivo está vazio.");
        }

        var text = StatementText.Decode(content);
        var isOfx = fileName?.EndsWith(".ofx", StringComparison.OrdinalIgnoreCase) == true
            || fileName?.EndsWith(".qfx", StringComparison.OrdinalIgnoreCase) == true
            || OfxStatementParser.LooksLikeOfx(text);
        var statement = isOfx ? OfxStatementParser.Parse(text) : CsvStatementParser.Parse(text);

        if (statement.Transactions.Count > MaxTransactions)
        {
            throw new StatementFormatException("too_many_lines",
                $"O arquivo tem mais de {MaxTransactions} lançamentos. Divida o extrato em partes menores.");
        }
        return statement;
    }

    public async Task<StatementImportResult> ImportAsync(
        Account account, ParsedStatement statement, bool invertSigns, CancellationToken ct)
    {
        var lines = statement.Transactions
            .Select(t => invertSigns ? t with { Amount = -t.Amount } : t)
            .ToList();

        var ids = StableIds(account.Id, lines);
        var existing = (await db.Transactions.IgnoreQueryFilters()
                .Where(t => t.AccountId == account.Id && t.PluggyTransactionId.StartsWith(IdPrefix))
                .Select(t => t.PluggyTransactionId)
                .ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);

        var now = DateTime.UtcNow;
        var imported = 0;
        decimal importedSum = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (!existing.Add(ids[i])) continue;

            var line = lines[i];
            var categorization = await categorizationService.CategorizeAsync(
                account.UserId, new CategorizationInput(line.Description, null, line.Amount, null, null), ct);

            db.Transactions.Add(new Transaction
            {
                Id = Guid.NewGuid(),
                UserId = account.UserId,
                AccountId = account.Id,
                PluggyTransactionId = ids[i],
                Date = line.Date,
                Description = line.Description,
                DescriptionRaw = line.Description,
                Amount = line.Amount,
                Type = line.Amount < 0 ? TransactionType.Debit : TransactionType.Credit,
                CurrencyCode = account.CurrencyCode,
                Status = TransactionStatus.Posted,
                CategoryId = categorization.CategoryId,
                CategorySource = categorization.Source,
                CreatedAt = now,
                UpdatedAt = now,
            });
            imported++;
            importedSum += line.Amount;
        }

        // A stated closing balance wins. Without one, the new lines move the balance.
        if (statement.Balance is { } balance)
        {
            account.Balance = invertSigns ? -balance : balance;
        }
        else
        {
            account.Balance += importedSum;
        }
        account.UpdatedAt = now;

        await db.SaveChangesAsync(ct);

        if (imported > 0) EnqueueAiCascade();

        return new StatementImportResult(imported, lines.Count - imported, statement.SkippedLines, account.Balance);
    }

    /// <summary>
    /// The stored id for each line. A file id is used as given (hashed to fit the column). Lines
    /// without one are keyed by their content and by how many identical lines came before them,
    /// so two equal coffees on the same day stay two transactions.
    /// </summary>
    private static List<string> StableIds(Guid accountId, IReadOnlyList<ParsedTransaction> lines)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var ids = new List<string>(lines.Count);
        foreach (var line in lines)
        {
            string key;
            if (line.ExternalId is { } externalId)
            {
                key = $"id|{externalId}";
            }
            else
            {
                var content = $"row|{line.Date:yyyy-MM-dd}|{line.Amount:0.00}|{line.Description.ToUpperInvariant()}";
                var occurrence = seen.TryGetValue(content, out var count) ? count + 1 : 1;
                seen[content] = occurrence;
                key = $"{content}|{occurrence}";
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{accountId:N}|{key}"));
            ids.Add(IdPrefix + Convert.ToHexStringLower(hash)[..40]);
        }
        return ids;
    }

    /// <summary>Same follow-up as a Pluggy sync: embeddings, then AI categorization, then anomalies.</summary>
    private void EnqueueAiCascade()
    {
        try
        {
            var embeddingJobId = jobClient.Enqueue<AiEmbeddingJob>(j => j.ExecuteAsync(CancellationToken.None));
            var categorizationJobId = jobClient.ContinueJobWith<AiCategorizationJob>(embeddingJobId, j => j.ExecuteAsync(CancellationToken.None));
            jobClient.ContinueJobWith<AiAnomalyJob>(categorizationJobId, j => j.ExecuteAsync(CancellationToken.None));
        }
        catch
        {
            // The import is saved. The nightly AI jobs pick up anything a failed enqueue missed.
        }
    }
}
