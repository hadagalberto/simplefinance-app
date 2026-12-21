using FluentValidation;
using SimpleFinance.Domain.Enums;

namespace SimpleFinance.Application.Accounts.CreateManual;

/// <summary>
/// Body of POST /api/accounts/manual: an account for imported statements. Type is "Bank" or
/// "Credit". Balance is the starting balance; a card's debt is negative. Scope is "Personal" (the
/// default when omitted) or "Business".
/// </summary>
public sealed record CreateManualAccountCommand(string Name, string Type, decimal? Balance, string? Scope = null);

public sealed class CreateManualAccountValidator : AbstractValidator<CreateManualAccountCommand>
{
    public CreateManualAccountValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(256);

        RuleFor(x => x.Type)
            .Must(type => !string.IsNullOrWhiteSpace(type) && !char.IsDigit(type.Trim()[0])
                && Enum.TryParse<AccountType>(type, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
            .WithMessage("type must be one of: Bank, Credit.");

        RuleFor(x => x.Scope)
            .Must(scope => scope is null || SetScope.AccountScopeText.IsValid(scope))
            .WithMessage("scope must be one of: Personal, Business.");

        RuleFor(x => x.Balance)
            .Must(balance => balance is null || Math.Abs(balance.Value) <= 9_999_999_999_999_999.99m)
            .WithMessage("balance is out of range.");
    }
}
