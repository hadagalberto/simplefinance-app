using Microsoft.EntityFrameworkCore;
using Npgsql;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;

namespace SimpleFinance.UnitTests.Transactions;

public class TransactionPersistenceTests
{
    [Fact]
    public async Task ProviderIdIsUniqueWithinAnAccountAndCanBeReusedInAnotherAccount()
    {
        var userId = Guid.NewGuid();
        var firstAccount = Guid.NewGuid();
        var providerId = $"synthetic-{Guid.NewGuid():N}";
        await using (var db = TestDatabase.CreateContext())
        {
            db.Transactions.AddRange(
                NewTransaction(userId, firstAccount, providerId, -12.34m),
                NewTransaction(userId, Guid.NewGuid(), providerId, -0.01m));
            await db.SaveChangesAsync();
        }

        await using (var db = TestDatabase.CreateContext())
        {
            // The sync identity is the account and provider ID together (PRD §6.3).
            // PostgreSQL documents 23505 as unique_violation: https://www.postgresql.org/docs/current/errcodes-appendix.html
            db.Transactions.Add(NewTransaction(userId, firstAccount, providerId, -99m));
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal("23505", Assert.IsType<PostgresException>(error.InnerException).SqlState);
        }

        await using (var db = TestDatabase.CreateContext())
        {
            var amounts = await db.Transactions.Where(t => t.UserId == userId)
                .OrderBy(t => t.Amount).Select(t => t.Amount).ToListAsync();
            // Only the two original debits survive, with their exact cent values.
            Assert.Equal([-12.34m, -0.01m], amounts);
        }
    }

    private static Transaction NewTransaction(Guid userId, Guid accountId, string providerId, decimal amount) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        AccountId = accountId,
        PluggyTransactionId = providerId,
        Date = new DateTime(2026, 7, 10, 12, 0, 0, DateTimeKind.Utc),
        Description = "Synthetic debit",
        Amount = amount,
        Type = TransactionType.Debit,
        CurrencyCode = "BRL",
        Status = TransactionStatus.Posted,
    };
}
