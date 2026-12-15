namespace SimpleFinance.Domain.Enums;

/// <summary>Whether a manual entry adds to net worth (an asset) or subtracts from it (a liability).</summary>
public enum ManualAssetKind
{
    Asset,
    Liability,
}

/// <summary>What a manual entry is. Asset and liability categories share one list.</summary>
public enum ManualAssetCategory
{
    RealEstate,
    Vehicle,
    Valuables,
    Receivable,
    Cash,
    Business,
    Loan,
    Financing,
    Other,
}
