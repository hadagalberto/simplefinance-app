using Dapper;
using SimpleFinance.Domain.Enums;

namespace SimpleFinance.Infrastructure.Reporting;

public sealed record DashboardTotals(
    decimal NetWorth, decimal TotalBalance, decimal TotalCardDebt,
    decimal PeriodIncome, decimal PeriodExpense);

public sealed record CategorySpend(
    Guid? CategoryId, string? CategoryName, string? CategoryIcon, string? CategoryColor, decimal Amount);

public sealed record MonthlyIncomeExpense(int Year, int Month, decimal Income, decimal Expense);

public sealed record NetWorthPoint(DateTime Date, decimal NetWorth);

public sealed record NetWorthComposition(
    decimal AccountsBalance, decimal InvestmentsBalance, decimal CreditCardDebt,
    decimal ManualAssetsBalance, decimal ManualLiabilitiesBalance, decimal NetWorth);

/// <summary>
/// The single source of truth for "how do we sum money correctly" in Phase 5 — every hand-written
/// SQL aggregate every Dashboard/Budget endpoint reads from. Every income/expense/spend query
/// excludes IsTransfer=true and IsHidden=true transactions (05-CONTEXT.md's locked correctness
/// requirement), and every query is scoped by the caller's own UserId (T-05-05).
///
/// EF Core's global soft-delete query filter does NOT apply to Dapper's raw SQL — every query
/// here explicitly adds "DeletedAt" IS NULL on every soft-deletable table it touches.
///
/// periodStart/periodEnd and rangeStart/rangeEnd are always inclusive on both ends
/// ("Date" >= start AND "Date" <= end), matching 03-03-SUMMARY.md's TransactionsEndpoints filter
/// convention.
///
/// Every enum comparison is bound via a named parameter from the C#'s (int) cast — never a bare
/// numeric literal inlined into the SQL string — so the query stays correct if an enum's declared
/// order ever changes.
///
/// Amount aggregation always uses ABS(Amount) rather than trusting a signed convention, mirroring
/// 03-03-SUMMARY.md's documented "amountMin/amountMax always compare Math.Abs(Amount)... stays
/// agnostic of Pluggy's unverified sign convention" precedent — income/expense are distinguished
/// by Transaction.Type, never by the sign of Amount.
/// </summary>
public sealed class DashboardQueries(IDbConnectionFactory connectionFactory) : ICategorySpendReader, IPeriodTotalsReader
{
    private const string DebitTypeParam = "DebitType";
    private const string TxnCreditTypeParam = "TxnCreditType";
    private const string BankTypeParam = "BankType";
    private const string AcctCreditTypeParam = "AcctCreditType";

    public Task<DashboardTotals> GetTotalsAsync(
        Guid userId, DateTime periodStart, DateTime periodEnd, CancellationToken ct) =>
        GetTotalsAsync(userId, periodStart, periodEnd, scope: null, ct);

    /// <summary>
    /// Totals narrowed to one <see cref="AccountScope"/> (PF or PJ) when <paramref name="scope"/> is
    /// set: balances, card debt and period income/expense count only that scope's accounts. Investments
    /// and manual assets/liabilities have no account, so a scoped net worth leaves them out; they count
    /// only in the unscoped (everything) view.
    /// </summary>
    public async Task<DashboardTotals> GetTotalsAsync(
        Guid userId, DateTime periodStart, DateTime periodEnd, AccountScope? scope, CancellationToken ct)
    {
        const string sql = """
            SELECT
                COALESCE((SELECT SUM(a."Balance") FROM "Accounts" a
                          WHERE a."UserId" = @UserId AND a."IsHidden" = false AND a."DeletedAt" IS NULL
                            AND (@Scope IS NULL OR a."Scope" = @Scope)), 0)
                + COALESCE((SELECT SUM(i."Value") FROM "Investments" i
                            WHERE i."UserId" = @UserId AND i."DeletedAt" IS NULL AND @Scope IS NULL), 0)
                - COALESCE((SELECT SUM(COALESCE(ccd."LastStatementBalance", 0)) FROM "CreditCardDetails" ccd
                            INNER JOIN "Accounts" ca ON ca."Id" = ccd."AccountId"
                            WHERE ca."UserId" = @UserId AND ca."Type" = @AcctCreditType
                              AND ca."IsHidden" = false AND ca."DeletedAt" IS NULL
                              AND (@Scope IS NULL OR ca."Scope" = @Scope)), 0)
                + COALESCE((SELECT SUM(ma."Value") FROM "ManualAssets" ma
                            WHERE ma."UserId" = @UserId AND ma."Kind" = @AssetKind AND ma."DeletedAt" IS NULL
                              AND @Scope IS NULL), 0)
                - COALESCE((SELECT SUM(ml."Value") FROM "ManualAssets" ml
                            WHERE ml."UserId" = @UserId AND ml."Kind" = @LiabilityKind AND ml."DeletedAt" IS NULL
                              AND @Scope IS NULL), 0)
                    AS "NetWorth",

                COALESCE((SELECT SUM(ba."Balance") FROM "Accounts" ba
                          WHERE ba."UserId" = @UserId AND ba."Type" = @BankType
                            AND ba."IsHidden" = false AND ba."DeletedAt" IS NULL
                            AND (@Scope IS NULL OR ba."Scope" = @Scope)), 0)
                    AS "TotalBalance",

                COALESCE((SELECT SUM(COALESCE(dccd."LastStatementBalance", 0)) FROM "CreditCardDetails" dccd
                          INNER JOIN "Accounts" da ON da."Id" = dccd."AccountId"
                          WHERE da."UserId" = @UserId AND da."Type" = @AcctCreditType
                            AND da."IsHidden" = false AND da."DeletedAt" IS NULL
                            AND (@Scope IS NULL OR da."Scope" = @Scope)), 0)
                    AS "TotalCardDebt",

                COALESCE((SELECT SUM(ABS(ti."Amount")) FROM "Transactions" ti
                          WHERE ti."UserId" = @UserId AND ti."Date" >= @PeriodStart AND ti."Date" <= @PeriodEnd
                            AND ti."Type" = @TxnCreditType AND ti."IsTransfer" = false AND ti."IsHidden" = false
                            AND ti."DeletedAt" IS NULL
                            AND (@Scope IS NULL OR EXISTS (SELECT 1 FROM "Accounts" sti WHERE sti."Id" = ti."AccountId" AND sti."Scope" = @Scope))), 0)
                    AS "PeriodIncome",

                COALESCE((SELECT SUM(ABS(te."Amount")) FROM "Transactions" te
                          WHERE te."UserId" = @UserId AND te."Date" >= @PeriodStart AND te."Date" <= @PeriodEnd
                            AND te."Type" = @DebitType AND te."IsTransfer" = false AND te."IsHidden" = false
                            AND te."DeletedAt" IS NULL
                            AND (@Scope IS NULL OR EXISTS (SELECT 1 FROM "Accounts" ste WHERE ste."Id" = te."AccountId" AND ste."Scope" = @Scope))), 0)
                    AS "PeriodExpense";
            """;

        var parameters = new
        {
            UserId = userId,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            DebitType = (int)TransactionType.Debit,
            TxnCreditType = (int)TransactionType.Credit,
            BankType = (int)AccountType.Bank,
            AcctCreditType = (int)AccountType.Credit,
            AssetKind = (int)ManualAssetKind.Asset,
            LiabilityKind = (int)ManualAssetKind.Liability,
            Scope = (int?)scope,
        };

        using var connection = connectionFactory.CreateConnection();
        connection.Open();

        var command = new CommandDefinition(sql, parameters, cancellationToken: ct);
        return await connection.QueryFirstAsync<DashboardTotals>(command);
    }

    public Task<IReadOnlyList<CategorySpend>> GetCategorySpendAsync(
        Guid userId, DateTime periodStart, DateTime periodEnd, CancellationToken ct) =>
        GetCategorySpendAsync(userId, periodStart, periodEnd, scope: null, ct);

    /// <summary>Category spend, optionally only for the accounts of one <see cref="AccountScope"/>.</summary>
    public async Task<IReadOnlyList<CategorySpend>> GetCategorySpendAsync(
        Guid userId, DateTime periodStart, DateTime periodEnd, AccountScope? scope, CancellationToken ct)
    {
        const string sql = """
            SELECT
                t."CategoryId" AS "CategoryId",
                c."Name" AS "CategoryName",
                c."Icon" AS "CategoryIcon",
                c."Color" AS "CategoryColor",
                SUM(ABS(t."Amount")) AS "Amount"
            FROM "Transactions" t
            LEFT JOIN "Categories" c ON c."Id" = t."CategoryId"
            WHERE t."UserId" = @UserId
              AND t."Date" >= @PeriodStart AND t."Date" <= @PeriodEnd
              AND t."Type" = @DebitType
              AND t."IsTransfer" = false
              AND t."IsHidden" = false
              AND t."DeletedAt" IS NULL
              AND (@Scope IS NULL OR EXISTS (SELECT 1 FROM "Accounts" st WHERE st."Id" = t."AccountId" AND st."Scope" = @Scope))
            GROUP BY t."CategoryId", c."Name", c."Icon", c."Color"
            ORDER BY "Amount" DESC;
            """;

        var parameters = new
        {
            UserId = userId,
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            DebitType = (int)TransactionType.Debit,
            Scope = (int?)scope,
        };

        using var connection = connectionFactory.CreateConnection();
        connection.Open();

        var command = new CommandDefinition(sql, parameters, cancellationToken: ct);
        var rows = await connection.QueryAsync<CategorySpend>(command);
        return rows.ToList();
    }

    public Task<IReadOnlyList<MonthlyIncomeExpense>> GetIncomeExpenseByMonthAsync(
        Guid userId, DateTime rangeStart, DateTime rangeEnd, CancellationToken ct) =>
        GetIncomeExpenseByMonthAsync(userId, rangeStart, rangeEnd, scope: null, ct);

    /// <summary>Monthly income/expense, optionally only for the accounts of one <see cref="AccountScope"/>.</summary>
    public async Task<IReadOnlyList<MonthlyIncomeExpense>> GetIncomeExpenseByMonthAsync(
        Guid userId, DateTime rangeStart, DateTime rangeEnd, AccountScope? scope, CancellationToken ct)
    {
        // A month with zero matching transactions is simply absent from the result — gap-filling
        // (e.g. producing a zero row for every month in the requested range) is the caller's
        // responsibility, not this method's.
        const string sql = """
            SELECT
                EXTRACT(YEAR FROM t."Date")::int AS "Year",
                EXTRACT(MONTH FROM t."Date")::int AS "Month",
                COALESCE(SUM(ABS(t."Amount")) FILTER (WHERE t."Type" = @TxnCreditType), 0) AS "Income",
                COALESCE(SUM(ABS(t."Amount")) FILTER (WHERE t."Type" = @DebitType), 0) AS "Expense"
            FROM "Transactions" t
            WHERE t."UserId" = @UserId
              AND t."Date" >= @RangeStart AND t."Date" <= @RangeEnd
              AND t."IsTransfer" = false
              AND t."IsHidden" = false
              AND t."DeletedAt" IS NULL
              AND (@Scope IS NULL OR EXISTS (SELECT 1 FROM "Accounts" st WHERE st."Id" = t."AccountId" AND st."Scope" = @Scope))
            GROUP BY EXTRACT(YEAR FROM t."Date"), EXTRACT(MONTH FROM t."Date")
            ORDER BY "Year", "Month";
            """;

        var parameters = new
        {
            UserId = userId,
            RangeStart = rangeStart,
            RangeEnd = rangeEnd,
            DebitType = (int)TransactionType.Debit,
            TxnCreditType = (int)TransactionType.Credit,
            Scope = (int?)scope,
        };

        using var connection = connectionFactory.CreateConnection();
        connection.Open();

        var command = new CommandDefinition(sql, parameters, cancellationToken: ct);
        var rows = await connection.QueryAsync<MonthlyIncomeExpense>(command);
        return rows.ToList();
    }

    public async Task<IReadOnlyList<NetWorthPoint>> GetNetWorthEvolutionAsync(
        Guid userId, DateTime rangeStart, CancellationToken ct)
    {
        // Plain SELECT from the (currently empty) NetWorthSnapshot table — safe to call before
        // Phase 6's INV-04 job ever runs; returns an empty list rather than throwing.
        const string sql = """
            SELECT n."Date" AS "Date", n."NetWorth" AS "NetWorth"
            FROM "NetWorthSnapshots" n
            WHERE n."UserId" = @UserId
              AND n."Date" >= @RangeStart
              AND n."Date" <= @Now
              AND n."DeletedAt" IS NULL
            ORDER BY n."Date" ASC;
            """;

        var parameters = new
        {
            UserId = userId,
            RangeStart = rangeStart,
            Now = DateTime.UtcNow,
        };

        using var connection = connectionFactory.CreateConnection();
        connection.Open();

        var command = new CommandDefinition(sql, parameters, cancellationToken: ct);
        var rows = await connection.QueryAsync<NetWorthPoint>(command);
        return rows.ToList();
    }

    /// <summary>
    /// INV-04: the exact same net-worth figure GetTotalsAsync's "NetWorth" column already computes
    /// (accounts non-hidden Balance, ALL types, + investments Value − non-hidden Credit accounts'
    /// CreditCardDetail.LastStatementBalance), split into the 3 named composition columns
    /// NetWorthSnapshotJob upserts plus the same combined NetWorth as a 4th column computed in the
    /// same SELECT -- never a second, divergent formula.
    /// </summary>
    public async Task<NetWorthComposition> GetNetWorthCompositionAsync(Guid userId, CancellationToken ct)
    {
        const string sql = """
            SELECT
                COALESCE((SELECT SUM(a."Balance") FROM "Accounts" a
                          WHERE a."UserId" = @UserId AND a."IsHidden" = false AND a."DeletedAt" IS NULL), 0)
                    AS "AccountsBalance",

                COALESCE((SELECT SUM(i."Value") FROM "Investments" i
                          WHERE i."UserId" = @UserId AND i."DeletedAt" IS NULL), 0)
                    AS "InvestmentsBalance",

                COALESCE((SELECT SUM(COALESCE(ccd."LastStatementBalance", 0)) FROM "CreditCardDetails" ccd
                          INNER JOIN "Accounts" ca ON ca."Id" = ccd."AccountId"
                          WHERE ca."UserId" = @UserId AND ca."Type" = @AcctCreditType
                            AND ca."IsHidden" = false AND ca."DeletedAt" IS NULL), 0)
                    AS "CreditCardDebt",

                COALESCE((SELECT SUM(ma."Value") FROM "ManualAssets" ma
                            WHERE ma."UserId" = @UserId AND ma."Kind" = @AssetKind AND ma."DeletedAt" IS NULL), 0)
                    AS "ManualAssetsBalance",

                COALESCE((SELECT SUM(ml."Value") FROM "ManualAssets" ml
                            WHERE ml."UserId" = @UserId AND ml."Kind" = @LiabilityKind AND ml."DeletedAt" IS NULL), 0)
                    AS "ManualLiabilitiesBalance",

                COALESCE((SELECT SUM(a2."Balance") FROM "Accounts" a2
                          WHERE a2."UserId" = @UserId AND a2."IsHidden" = false AND a2."DeletedAt" IS NULL), 0)
                + COALESCE((SELECT SUM(i2."Value") FROM "Investments" i2
                            WHERE i2."UserId" = @UserId AND i2."DeletedAt" IS NULL), 0)
                - COALESCE((SELECT SUM(COALESCE(ccd2."LastStatementBalance", 0)) FROM "CreditCardDetails" ccd2
                            INNER JOIN "Accounts" ca2 ON ca2."Id" = ccd2."AccountId"
                            WHERE ca2."UserId" = @UserId AND ca2."Type" = @AcctCreditType
                              AND ca2."IsHidden" = false AND ca2."DeletedAt" IS NULL), 0)
                + COALESCE((SELECT SUM(ma2."Value") FROM "ManualAssets" ma2
                            WHERE ma2."UserId" = @UserId AND ma2."Kind" = @AssetKind AND ma2."DeletedAt" IS NULL), 0)
                - COALESCE((SELECT SUM(ml2."Value") FROM "ManualAssets" ml2
                            WHERE ml2."UserId" = @UserId AND ml2."Kind" = @LiabilityKind AND ml2."DeletedAt" IS NULL), 0)
                    AS "NetWorth";
            """;

        var parameters = new
        {
            UserId = userId,
            AcctCreditType = (int)AccountType.Credit,
            AssetKind = (int)ManualAssetKind.Asset,
            LiabilityKind = (int)ManualAssetKind.Liability,
        };

        using var connection = connectionFactory.CreateConnection();
        connection.Open();

        var command = new CommandDefinition(sql, parameters, cancellationToken: ct);
        return await connection.QueryFirstAsync<NetWorthComposition>(command);
    }
}
