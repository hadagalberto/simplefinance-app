using SimpleFinance.Domain.Common;
using SimpleFinance.Domain.Enums;

namespace SimpleFinance.Domain.Entities;

/// <summary>
/// An asset or liability that Pluggy does not report, such as a home, a car or a private loan.
/// The user enters and updates its value by hand, and net worth adds assets and subtracts
/// liabilities alongside the synced accounts, investments and card debt (PRD RF-INV-003).
/// </summary>
public class ManualAsset : UserOwnedEntity
{
    public string Name { get; set; } = string.Empty;

    public ManualAssetKind Kind { get; set; }

    public ManualAssetCategory Category { get; set; }

    /// <summary>Current value. Always non-negative; <see cref="Kind"/> decides the sign in net worth.</summary>
    public decimal Value { get; set; }

    /// <summary>When the user last set <see cref="Value"/>.</summary>
    public DateTime ValuedAt { get; set; }

    public string? Notes { get; set; }
}
