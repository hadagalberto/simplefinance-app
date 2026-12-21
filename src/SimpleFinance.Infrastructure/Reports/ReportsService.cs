using Microsoft.EntityFrameworkCore;
using SimpleFinance.Application.Common;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Persistence;
using SimpleFinance.Infrastructure.Recurring;
using SimpleFinance.Infrastructure.Reporting;

namespace SimpleFinance.Infrastructure.Reports;

/// <summary>RPT-01: one row per category-scoped Budget for (year, month), joined to that same
/// period's real spend via DashboardQueries.GetCategorySpendAsync -- never a second, divergent
/// spend formula. The CategoryId=null global cap is excluded from this report per
/// 05-CONTEXT.md's "optional global monthly cap" semantics (this report only lists
/// category-scoped budgets).</summary>
public sealed record BudgetRealizedRow(
    Guid CategoryId, string CategoryName, decimal PlannedAmount, decimal RealizedAmount, decimal Variance);

/// <summary>
/// RPT-01/RPT-03: assembles all 7 reports (spending-by-category, income-vs-expense, cash flow by
/// account, net-worth evolution, card statements by month, recurring/subscriptions, budget
/// realized-vs-planned), reusing DashboardQueries/ReportQueries/RecurringService wherever a
/// suitable aggregate already exists. Every method is a thin assembly/mapping layer with zero SQL
/// of its own beyond what those already-tested Dapper/EF classes provide -- ReportsEndpoints.cs
/// is a thin HTTP wrapper over this class only, no business logic duplicated there.
/// </summary>
public sealed class ReportsService(
    SimpleFinanceDbContext db,
    DashboardQueries dashboardQueries,
    ReportQueries reportQueries,
    RecurringService recurringService)
{
    /// <summary>Reuses DashboardQueries.GetCategorySpendAsync verbatim.</summary>
    public Task<IReadOnlyList<CategorySpend>> GetSpendingByCategoryAsync(
        Guid userId, DateTime periodStart, DateTime periodEnd, CancellationToken ct, AccountScope? scope = null) =>
        dashboardQueries.GetCategorySpendAsync(userId, periodStart, periodEnd, scope, ct);

    /// <summary>Reuses DashboardQueries.GetIncomeExpenseByMonthAsync verbatim.</summary>
    public Task<IReadOnlyList<MonthlyIncomeExpense>> GetIncomeExpenseAsync(
        Guid userId, DateTime rangeStart, DateTime rangeEnd, CancellationToken ct, AccountScope? scope = null) =>
        dashboardQueries.GetIncomeExpenseByMonthAsync(userId, rangeStart, rangeEnd, scope, ct);

    /// <summary>Mirrors NetWorthService.GetEvolutionAsync's exact range computation
    /// (rangeStart = UtcNow - days), delegating directly to the already-existing
    /// DashboardQueries.GetNetWorthEvolutionAsync -- never duplicated or reimplemented.</summary>
    public Task<IReadOnlyList<NetWorthPoint>> GetNetWorthEvolutionAsync(Guid userId, int days, CancellationToken ct)
    {
        var rangeStart = DateTime.UtcNow.AddDays(-days);
        return dashboardQueries.GetNetWorthEvolutionAsync(userId, rangeStart, ct);
    }

    /// <summary>Reuses ReportQueries.GetCashFlowByAccountAsync verbatim (RPT-03).</summary>
    public Task<IReadOnlyList<CashFlowByAccountRow>> GetCashFlowByAccountAsync(
        Guid userId, DateTime periodStart, DateTime periodEnd, CancellationToken ct, AccountScope? scope = null) =>
        reportQueries.GetCashFlowByAccountAsync(userId, periodStart, periodEnd, scope, ct);

    /// <summary>Reuses ReportQueries.GetCardStatementsByMonthAsync verbatim (RPT-03).</summary>
    public Task<IReadOnlyList<CardStatementRow>> GetCardStatementsAsync(
        Guid userId, DateTime periodStart, DateTime periodEnd, CancellationToken ct, AccountScope? scope = null) =>
        reportQueries.GetCardStatementsByMonthAsync(userId, periodStart, periodEnd, scope, ct);

    /// <summary>Reuses RecurringService.GetRecurringAsync verbatim -- never re-queries
    /// RecurringTransactions directly.</summary>
    public Task<RecurringListResult> GetRecurringReportAsync(Guid userId, CancellationToken ct) =>
        recurringService.GetRecurringAsync(userId, ct);

    /// <summary>
    /// Loads the user's category-scoped Budget rows for (year, month) (CategoryId != null,
    /// excluding the global cap), computes the period's [start, end] via the same inclusive-range
    /// convention as the budget service, calls
    /// DashboardQueries.GetCategorySpendAsync once for that period, and joins each budget row to
    /// its matching spend row (0 when uncategorized-in-spend-but-budgeted).
    /// </summary>
    public async Task<IReadOnlyList<BudgetRealizedRow>> GetBudgetRealizedVsPlannedAsync(
        Guid userId, int year, int month, CancellationToken ct)
    {
        var budgets = await db.Budgets
            .Where(b => b.UserId == userId && b.Year == year && b.Month == month && b.CategoryId != null)
            .ToListAsync(ct);

        if (budgets.Count == 0)
        {
            return [];
        }

        var (periodStart, periodEnd) = UtcCalendar.MonthBounds(year, month);
        var spendRows = await dashboardQueries.GetCategorySpendAsync(userId, periodStart, periodEnd, ct);

        var categoryIds = budgets.Select(b => b.CategoryId!.Value).Distinct().ToList();
        var categoriesById = await db.Categories
            .Where(c => categoryIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);

        return budgets.Select(b => ComputeRow(b, spendRows, categoriesById)).ToList();
    }

    private static BudgetRealizedRow ComputeRow(
        Budget budget, IReadOnlyList<CategorySpend> spendRows, IReadOnlyDictionary<Guid, Category> categoriesById)
    {
        var categoryId = budget.CategoryId!.Value;
        var categoryName = categoriesById.TryGetValue(categoryId, out var category) ? category.Name : "Unknown";
        var realizedAmount = spendRows.FirstOrDefault(r => r.CategoryId == categoryId)?.Amount ?? 0m;
        var variance = budget.LimitAmount - realizedAmount;

        return new BudgetRealizedRow(categoryId, categoryName, budget.LimitAmount, realizedAmount, variance);
    }

}
