using FluentValidation;
using SimpleFinance.Domain.Enums;

namespace SimpleFinance.Application.Accounts.SetScope;

/// <summary>
/// Body of PATCH /api/accounts/{id}/scope: marks an account as personal (PF) or business (PJ).
/// <see cref="Scope"/> is "Personal" or "Business", case-insensitive.
/// </summary>
public sealed record SetAccountScopeCommand(string? Scope);

public sealed class SetAccountScopeValidator : AbstractValidator<SetAccountScopeCommand>
{
    public SetAccountScopeValidator()
    {
        RuleFor(x => x.Scope)
            .Must(AccountScopeText.IsValid)
            .WithMessage("scope must be one of: Personal, Business.");
    }
}

/// <summary>Parses the "Personal" / "Business" wire text, rejecting numbers and unknown names.</summary>
public static class AccountScopeText
{
    public static bool IsValid(string? text) => TryParse(text, out _);

    public static bool TryParse(string? text, out AccountScope scope)
    {
        scope = AccountScope.Personal;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        return !char.IsDigit(value[0]) && value[0] != '-'
            && Enum.TryParse(value, ignoreCase: true, out scope)
            && Enum.IsDefined(scope);
    }
}
