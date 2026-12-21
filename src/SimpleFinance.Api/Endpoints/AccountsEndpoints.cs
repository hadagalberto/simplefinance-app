using System.IdentityModel.Tokens.Jwt;
using System.Linq.Expressions;
using System.Security.Claims;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SimpleFinance.Application.Accounts.ToggleHide;
using SimpleFinance.Application.Accounts.CreateManual;
using SimpleFinance.Application.Accounts.SetScope;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Import;
using SimpleFinance.Infrastructure.Persistence;

namespace SimpleFinance.Api.Endpoints;

/// <summary>
/// ACCT-01..03: the read surface for every Account (bank + credit card) Phase 2's sync already
/// writes, joined with CreditCardDetail (1:1, populated for Type=Credit accounts only) and
/// Connection.InstitutionName, plus the ACCT-03 hide-from-totals mutation. Single-user app
/// (T-03-02 precedent) -- every row already belongs to the sole authenticated user, so GET has no
/// cross-tenant leakage risk. Mirrors ConnectionsEndpoints.cs's exact structure (group +
/// RequireAuthorization + GetUserId helper).
/// </summary>
public static class AccountsEndpoints
{
    public static void MapAccountsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/accounts").RequireAuthorization();
        group.MapGet("", GetAccountsAsync);
        group.MapPatch("/{id:guid}/hide", ToggleAccountHideAsync);
        group.MapPatch("/{id:guid}/scope", SetAccountScopeAsync);
        group.MapPost("/manual", CreateManualAccountAsync);
        // Bearer-token API: no cookie auth on this route, so antiforgery tokens add nothing.
        group.MapPost("/{id:guid}/import", ImportStatementAsync).DisableAntiforgery();
        group.MapDelete("/{id:guid}", DeleteManualAccountAsync);
    }

    /// <summary>
    /// Creates an account that is not synced by Pluggy, for statements imported from OFX or CSV.
    /// It has no connection (ConnectionId is Guid.Empty) and a unique placeholder Pluggy id.
    /// </summary>
    private static async Task<IResult> CreateManualAccountAsync(
        CreateManualAccountCommand command,
        IValidator<CreateManualAccountCommand> validator,
        SimpleFinanceDbContext db,
        ClaimsPrincipal principal,
        CancellationToken ct)
    {
        var userId = GetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        await validator.ValidateAndThrowAsync(command, ct);

        var type = Enum.Parse<AccountType>(command.Type, ignoreCase: true);
        var now = DateTime.UtcNow;
        var account = new Account
        {
            Id = Guid.NewGuid(),
            UserId = userId.Value,
            ConnectionId = Guid.Empty,
            Type = type,
            Subtype = type == AccountType.Credit ? AccountSubtype.CreditCard : AccountSubtype.CheckingAccount,
            Name = command.Name.Trim(),
            Balance = command.Balance ?? 0m,
            CurrencyCode = "BRL",
            IsManual = true,
            Scope = command.Scope is not null && AccountScopeText.TryParse(command.Scope, out var scope)
                ? scope
                : AccountScope.Personal,
            CreatedAt = now,
            UpdatedAt = now,
        };
        account.PluggyAccountId = $"manual-{account.Id:N}";
        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);

        var response = await LoadAccountResponsesAsync(db, a => a.Id == account.Id, ct);
        return Results.Created($"/api/accounts/{account.Id}", response.Single());
    }

    /// <summary>
    /// Imports an OFX or CSV statement (multipart field "file") into a manual account. Lines
    /// already imported are skipped. "invertSigns=true" flips every amount, for card exports that
    /// list purchases as positive numbers.
    /// </summary>
    private static async Task<IResult> ImportStatementAsync(
        Guid id,
        HttpRequest request,
        StatementImportService importService,
        SimpleFinanceDbContext db,
        ClaimsPrincipal principal,
        CancellationToken ct)
    {
        var userId = GetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId.Value, ct);
        if (account is null)
        {
            return Results.NotFound();
        }

        if (!account.IsManual)
        {
            return ImportError("account_not_manual", "Extratos só podem ser importados em contas criadas para importação.");
        }

        if (!request.HasFormContentType)
        {
            return ImportError("file_required", "Envie o extrato como arquivo.");
        }

        var form = await request.ReadFormAsync(ct);
        var file = form.Files.GetFile("file");
        if (file is null || file.Length == 0)
        {
            return ImportError("file_required", "Envie o extrato como arquivo.");
        }

        if (file.Length > StatementImportService.MaxFileBytes)
        {
            return ImportError("file_too_large", "O arquivo passa de 5 MB.");
        }

        var invertSigns = bool.TryParse(form["invertSigns"], out var invert) && invert;

        byte[] content;
        await using (var stream = file.OpenReadStream())
        using (var buffer = new MemoryStream((int)file.Length))
        {
            await stream.CopyToAsync(buffer, ct);
            content = buffer.ToArray();
        }

        try
        {
            var statement = StatementImportService.Parse(content, file.FileName);
            var result = await importService.ImportAsync(account, statement, invertSigns, ct);
            return Results.Ok(result);
        }
        catch (StatementFormatException ex)
        {
            return ImportError(ex.Code, ex.Message);
        }
    }

    /// <summary>
    /// Removes a manual account and its imported transactions (soft delete). Accounts synced by
    /// Pluggy are removed with their connection instead, so they answer 400 here.
    /// </summary>
    private static async Task<IResult> DeleteManualAccountAsync(
        Guid id,
        SimpleFinanceDbContext db,
        ClaimsPrincipal principal,
        CancellationToken ct)
    {
        var userId = GetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId.Value, ct);
        if (account is null)
        {
            return Results.NotFound();
        }

        if (!account.IsManual)
        {
            return ImportError("account_not_manual", "Contas da Pluggy são removidas junto com a conexão.");
        }

        var now = DateTime.UtcNow;
        var transactions = await db.Transactions.Where(t => t.AccountId == account.Id).ToListAsync(ct);
        foreach (var transaction in transactions)
        {
            transaction.DeletedAt = now;
            transaction.UpdatedAt = now;
        }
        account.DeletedAt = now;
        account.UpdatedAt = now;
        await db.SaveChangesAsync(ct);

        return Results.NoContent();
    }

    private static IResult ImportError(string error, string message) =>
        Results.BadRequest(new { error, message });

    private static async Task<IResult> GetAccountsAsync(
        SimpleFinanceDbContext db,
        ClaimsPrincipal principal,
        CancellationToken ct)
    {
        var userId = GetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        // No query params/pagination -- single-user account counts are small; return the full
        // set every call. A hidden account is still returned here (hide only affects
        // totals/dashboard elsewhere, per 03-UI-SPEC.md's copywriting contract).
        var accounts = await LoadAccountResponsesAsync(db, a => a.UserId == userId.Value, ct);
        return Results.Ok(accounts);
    }

    private static async Task<IResult> ToggleAccountHideAsync(
        Guid id,
        ToggleAccountHideCommand command,
        IValidator<ToggleAccountHideCommand> validator,
        SimpleFinanceDbContext db,
        ClaimsPrincipal principal,
        CancellationToken ct)
    {
        await validator.ValidateAndThrowAsync(command, ct);

        var userId = GetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        // T-03-01: explicit UserId scoping in addition to the soft-delete query filter -- this is
        // a mutation, not a read, so defense-in-depth costs nothing.
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId.Value, ct);
        if (account is null)
        {
            return Results.NotFound();
        }

        account.IsHidden = command.IsHidden!.Value;
        account.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var response = await LoadAccountResponsesAsync(db, a => a.Id == account.Id, ct);
        return Results.Ok(response.Single());
    }

    /// <summary>
    /// Marks an account as personal (PF) or business (PJ). Works for synced and manual accounts;
    /// sync never overwrites it. Its transactions follow the account in every scoped view.
    /// </summary>
    private static async Task<IResult> SetAccountScopeAsync(
        Guid id,
        SetAccountScopeCommand command,
        IValidator<SetAccountScopeCommand> validator,
        SimpleFinanceDbContext db,
        ClaimsPrincipal principal,
        CancellationToken ct)
    {
        await validator.ValidateAndThrowAsync(command, ct);

        var userId = GetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId.Value, ct);
        if (account is null)
        {
            return Results.NotFound();
        }

        AccountScopeText.TryParse(command.Scope, out var scope);
        account.Scope = scope;
        account.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);

        var response = await LoadAccountResponsesAsync(db, a => a.Id == account.Id, ct);
        return Results.Ok(response.Single());
    }

    // Shared join+mapping helper so the list handler and the PATCH handler never duplicate the
    // CreditCardDetail/Connection join logic.
    private static async Task<List<AccountResponse>> LoadAccountResponsesAsync(
        SimpleFinanceDbContext db,
        Expression<Func<Account, bool>> predicate,
        CancellationToken ct)
    {
        var rows = await db.Accounts
            .Where(predicate)
            .GroupJoin(db.CreditCardDetails, a => a.Id, c => c.AccountId, (a, cards) => new { Account = a, Cards = cards })
            .SelectMany(x => x.Cards.DefaultIfEmpty(), (x, card) => new { x.Account, Card = card })
            .GroupJoin(db.Connections, x => x.Account.ConnectionId, conn => conn.Id, (x, conns) => new { x.Account, x.Card, Conns = conns })
            .SelectMany(x => x.Conns.DefaultIfEmpty(), (x, conn) => new { x.Account, x.Card, Connection = conn })
            .ToListAsync(ct);

        return rows.Select(r => ToResponse(r.Account, r.Card, r.Connection?.InstitutionName)).ToList();
    }

    private static AccountResponse ToResponse(Account a, CreditCardDetail? card, string? institutionName) => new(
        a.Id,
        a.ConnectionId,
        institutionName,
        a.Type.ToString(),
        a.Subtype.ToString(),
        a.Name,
        a.MarketingName,
        a.NumberMasked,
        a.Balance,
        a.CurrencyCode,
        a.IsHidden,
        a.IsManual,
        a.Scope.ToString(),
        card is null
            ? null
            : new CreditCardResponse(
                card.Brand,
                card.Level,
                card.BrandAdditionalInfo,
                card.CreditLimit,
                card.AvailableCredit,
                card.BalanceCloseDate,
                card.BalanceDueDate,
                card.MinimumPayment,
                card.LastStatementBalance,
                card.Status.ToString(),
                card.HolderType));

    private static Guid? GetUserId(ClaimsPrincipal principal)
    {
        var subClaim = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        return subClaim is not null && Guid.TryParse(subClaim, out var userId) ? userId : null;
    }

    private sealed record AccountResponse(
        Guid Id,
        Guid ConnectionId,
        string? InstitutionName,
        string Type,
        string Subtype,
        string Name,
        string? MarketingName,
        string? NumberMasked,
        decimal Balance,
        string CurrencyCode,
        bool IsHidden,
        bool IsManual,
        string Scope,
        CreditCardResponse? CreditCard);

    private sealed record CreditCardResponse(
        string? Brand,
        string? Level,
        string? BrandAdditionalInfo,
        decimal? CreditLimit,
        decimal? AvailableCredit,
        DateTime? BalanceCloseDate,
        DateTime? BalanceDueDate,
        decimal? MinimumPayment,
        decimal? LastStatementBalance,
        string Status,
        string? HolderType);
}
