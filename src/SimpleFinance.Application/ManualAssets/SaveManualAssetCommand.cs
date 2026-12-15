using FluentValidation;
using SimpleFinance.Domain.Enums;

namespace SimpleFinance.Application.ManualAssets;

/// <summary>
/// Body of POST /api/manual-assets and PUT /api/manual-assets/{id}. <see cref="Kind"/> and
/// <see cref="Category"/> are enum names (case-insensitive), validated here so an unknown value
/// is a 400 with a field error rather than a binding failure.
/// </summary>
public sealed record SaveManualAssetCommand(
    string Name,
    string Kind,
    string Category,
    decimal Value,
    DateTime? ValuedAt,
    string? Notes);

public sealed class SaveManualAssetValidator : AbstractValidator<SaveManualAssetCommand>
{
    // decimal(18,2): 16 digits before the point.
    private const decimal MaxValue = 9_999_999_999_999_999.99m;

    public SaveManualAssetValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(128);

        RuleFor(x => x.Kind)
            .Must(BeDefined<ManualAssetKind>)
            .WithMessage("kind must be one of: Asset, Liability.");

        RuleFor(x => x.Category)
            .Must(BeDefined<ManualAssetCategory>)
            .WithMessage($"category must be one of: {string.Join(", ", Enum.GetNames<ManualAssetCategory>())}.");

        RuleFor(x => x.Value)
            .GreaterThanOrEqualTo(0m)
            .LessThanOrEqualTo(MaxValue)
            .PrecisionScale(18, 2, ignoreTrailingZeros: true);

        RuleFor(x => x.ValuedAt)
            .Must(valuedAt => valuedAt is null || valuedAt.Value.ToUniversalTime().Date <= DateTime.UtcNow.Date.AddDays(1))
            .WithMessage("valuedAt cannot be in the future.");

        RuleFor(x => x.Notes).MaximumLength(512);
    }

    private static bool BeDefined<TEnum>(string? value) where TEnum : struct, Enum =>
        !string.IsNullOrWhiteSpace(value)
        && !char.IsDigit(value.Trim()[0])
        && value.Trim()[0] != '-'
        && Enum.TryParse<TEnum>(value, ignoreCase: true, out var parsed)
        && Enum.IsDefined(parsed);
}
