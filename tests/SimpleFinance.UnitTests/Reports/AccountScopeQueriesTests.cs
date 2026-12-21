using Microsoft.Extensions.Configuration;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Persistence;
using SimpleFinance.Infrastructure.Reporting;

namespace SimpleFinance.UnitTests.Reports;

/// <summary>
/// PF/PJ split: the dashboard and report queries narrowed by <see cref="AccountScope"/>, run against
/// the test PostgreSQL. Unscoped reads must stay exactly as before.
/// </summary>
public class AccountScopeQueriesTests
{
    private static readonly DateTime PeriodStart = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime PeriodEnd = new(2026, 6, 30, 23, 59, 59, DateTimeKind.Utc);
    private static readonly DateTime MidPeriod = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);

    private static NpgsqlDbConnectionFactory ConnectionFactory() => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Default"] = TestDatabase.ConnectionString })
        .Build());

    private static Account NewAccount(Guid userId, AccountType type, decimal balance, AccountScope scope, string name) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        ConnectionId = Guid.NewGuid(),
        PluggyAccountId = $"acct-{Guid.NewGuid():N}",
        Type = type,
        Subtype = type == AccountType.Credit ? AccountSubtype.CreditCard : AccountSubtype.CheckingAccount,
        Name = name,
        Balance = balance,
        CurrencyCode = "BRL",
        Scope = scope,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
    };

    private static Transaction NewTransaction(Guid userId, Guid accountId, decimal amount, TransactionType type, Guid? categoryId = null) => new()
    {
        Id = Guid.NewGuid(),
        UserId = userId,
        AccountId = accountId,
        PluggyTransactionId = $"txn-{Guid.NewGuid():N}",
        Date = MidPeriod,
        Description = "Test",
        Amount = amount,
        Type = type,
        CurrencyCode = "BRL",
        Status = TransactionStatus.Posted,
        CategorySource = CategorySource.SystemMapping,
        CategoryId = categoryId,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
    };

    private sealed record Seeded(Guid UserId, Account Personal, Account Business, Account BusinessCard);

    private static async Task<Seeded> SeedAsync(SimpleFinanceDbContext db)
    {
        var userId = Guid.NewGuid();
        var personal = NewAccount(userId, AccountType.Bank, 1000m, AccountScope.Personal, "Conta PF");
        var business = NewAccount(userId, AccountType.Bank, 3000m, AccountScope.Business, "Conta PJ");
        var card = NewAccount(userId, AccountType.Credit, 0m, AccountScope.Business, "Cartão PJ");
        var category = new Category
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Name = "Fornecedores",
            Type = CategoryType.Expense,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.Accounts.AddRange(personal, business, card);
        db.Categories.Add(category);
        db.CreditCardDetails.Add(new CreditCardDetail
        {
            Id = Guid.NewGuid(),
            AccountId = card.Id,
            LastStatementBalance = 400m,
            Status = CreditCardStatus.Active,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        db.Investments.Add(new Investment
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            ConnectionId = Guid.NewGuid(),
            PluggyInvestmentId = $"inv-{Guid.NewGuid():N}",
            Name = "CDB",
            Type = InvestmentType.FixedIncome,
            Value = 700m,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        db.Transactions.AddRange(
            NewTransaction(userId, personal.Id, 500m, TransactionType.Credit),
            NewTransaction(userId, personal.Id, 80m, TransactionType.Debit, category.Id),
            NewTransaction(userId, business.Id, 200m, TransactionType.Debit, category.Id),
            NewTransaction(userId, card.Id, 50m, TransactionType.Debit, category.Id));
        await db.SaveChangesAsync();
        return new Seeded(userId, personal, business, card);
    }

    [Fact]
    public async Task GetTotalsAsync_ScopedViewsCountOnlyThatScope_UnscopedCountsEverything()
    {
        await using var db = TestDatabase.CreateContext();
        var seeded = await SeedAsync(db);
        var queries = new DashboardQueries(ConnectionFactory());

        var all = await queries.GetTotalsAsync(seeded.UserId, PeriodStart, PeriodEnd, CancellationToken.None);
        Assert.Equal(1000m + 3000m + 700m - 400m, all.NetWorth);
        Assert.Equal(4000m, all.TotalBalance);
        Assert.Equal(500m, all.PeriodIncome);
        Assert.Equal(330m, all.PeriodExpense);

        var personal = await queries.GetTotalsAsync(seeded.UserId, PeriodStart, PeriodEnd, AccountScope.Personal, CancellationToken.None);
        Assert.Equal(1000m, personal.NetWorth);
        Assert.Equal(1000m, personal.TotalBalance);
        Assert.Equal(0m, personal.TotalCardDebt);
        Assert.Equal(500m, personal.PeriodIncome);
        Assert.Equal(80m, personal.PeriodExpense);

        var business = await queries.GetTotalsAsync(seeded.UserId, PeriodStart, PeriodEnd, AccountScope.Business, CancellationToken.None);
        Assert.Equal(3000m - 400m, business.NetWorth);
        Assert.Equal(3000m, business.TotalBalance);
        Assert.Equal(400m, business.TotalCardDebt);
        Assert.Equal(0m, business.PeriodIncome);
        Assert.Equal(250m, business.PeriodExpense);
    }

    [Fact]
    public async Task CategorySpendAndIncomeExpense_FollowTheScope()
    {
        await using var db = TestDatabase.CreateContext();
        var seeded = await SeedAsync(db);
        var queries = new DashboardQueries(ConnectionFactory());

        var spendAll = Assert.Single(await queries.GetCategorySpendAsync(seeded.UserId, PeriodStart, PeriodEnd, CancellationToken.None));
        Assert.Equal(330m, spendAll.Amount);
        var spendPj = Assert.Single(await queries.GetCategorySpendAsync(seeded.UserId, PeriodStart, PeriodEnd, AccountScope.Business, CancellationToken.None));
        Assert.Equal(250m, spendPj.Amount);

        var monthPf = Assert.Single(await queries.GetIncomeExpenseByMonthAsync(seeded.UserId, PeriodStart, PeriodEnd, AccountScope.Personal, CancellationToken.None));
        Assert.Equal(500m, monthPf.Income);
        Assert.Equal(80m, monthPf.Expense);
    }

    [Fact]
    public async Task CashFlowAndCardStatements_FollowTheScope()
    {
        await using var db = TestDatabase.CreateContext();
        var seeded = await SeedAsync(db);
        var queries = new ReportQueries(ConnectionFactory());

        var flowAll = await queries.GetCashFlowByAccountAsync(seeded.UserId, PeriodStart, PeriodEnd, CancellationToken.None);
        Assert.Equal(3, flowAll.Count);
        var flowPf = Assert.Single(await queries.GetCashFlowByAccountAsync(seeded.UserId, PeriodStart, PeriodEnd, AccountScope.Personal, CancellationToken.None));
        Assert.Equal(seeded.Personal.Id, flowPf.AccountId);

        Assert.Single(await queries.GetCardStatementsByMonthAsync(seeded.UserId, PeriodStart, PeriodEnd, AccountScope.Business, CancellationToken.None));
        Assert.Empty(await queries.GetCardStatementsByMonthAsync(seeded.UserId, PeriodStart, PeriodEnd, AccountScope.Personal, CancellationToken.None));
    }
}
