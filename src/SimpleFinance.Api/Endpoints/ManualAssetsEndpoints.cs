using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SimpleFinance.Application.ManualAssets;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Domain.Enums;
using SimpleFinance.Infrastructure.Persistence;

namespace SimpleFinance.Api.Endpoints;

/// <summary>
/// GET/POST /api/manual-assets and PUT/DELETE /api/manual-assets/{id}: assets and liabilities
/// that Pluggy does not report (a home, a car, a private loan). Net worth adds the assets and
/// subtracts the liabilities (DashboardQueries.GetNetWorthCompositionAsync). Every query is
/// scoped by the caller's UserId, so another user's id answers 404 (IDOR). DELETE is a soft
/// delete, like every other user-owned row.
/// </summary>
public static class ManualAssetsEndpoints
{
    public static void MapManualAssetsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/manual-assets").RequireAuthorization();
        group.MapGet("", ListAsync);
        group.MapPost("", CreateAsync);
        group.MapPut("/{id:guid}", UpdateAsync);
        group.MapDelete("/{id:guid}", DeleteAsync);
    }

    private static async Task<IResult> ListAsync(
        SimpleFinanceDbContext db,
        ClaimsPrincipal principal,
        CancellationToken ct)
    {
        var userId = GetUserId(principal);
        if (userId is null)
        {
            return Results.Unauthorized();
        }

        var items = await db.ManualAssets
            .Where(a => a.UserId == userId.Value)
            .OrderBy(a => a.Kind)
            .ThenByDescending(a => a.Value)
            .ThenBy(a => a.Name)
            .ToListAsync(ct);

        return Results.Ok(items.Select(ToResponse));
    }

    private static async Task<IResult> CreateAsync(
        SaveManualAssetCommand command,
        IValidator<SaveManualAssetCommand> validator,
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

        var now = DateTime.UtcNow;
        var asset = new ManualAsset
        {
            Id = Guid.NewGuid(),
            UserId = userId.Value,
            CreatedAt = now,
        };
        Apply(asset, command, now);
        db.ManualAssets.Add(asset);
        await db.SaveChangesAsync(ct);

        return Results.Created($"/api/manual-assets/{asset.Id}", ToResponse(asset));
    }

    private static async Task<IResult> UpdateAsync(
        Guid id,
        SaveManualAssetCommand command,
        IValidator<SaveManualAssetCommand> validator,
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

        var asset = await db.ManualAssets.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId.Value, ct);
        if (asset is null)
        {
            return Results.NotFound();
        }

        Apply(asset, command, DateTime.UtcNow);
        await db.SaveChangesAsync(ct);

        return Results.Ok(ToResponse(asset));
    }

    private static async Task<IResult> DeleteAsync(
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

        var asset = await db.ManualAssets.FirstOrDefaultAsync(a => a.Id == id && a.UserId == userId.Value, ct);
        if (asset is null)
        {
            return Results.NotFound();
        }

        var now = DateTime.UtcNow;
        asset.DeletedAt = now;
        asset.UpdatedAt = now;
        await db.SaveChangesAsync(ct);

        return Results.NoContent();
    }

    private static void Apply(ManualAsset asset, SaveManualAssetCommand command, DateTime now)
    {
        asset.Name = command.Name.Trim();
        asset.Kind = Enum.Parse<ManualAssetKind>(command.Kind, ignoreCase: true);
        asset.Category = Enum.Parse<ManualAssetCategory>(command.Category, ignoreCase: true);
        asset.Value = command.Value;
        asset.ValuedAt = command.ValuedAt is { } valuedAt ? QueryDates.AsUtc(valuedAt) : now;
        asset.Notes = string.IsNullOrWhiteSpace(command.Notes) ? null : command.Notes.Trim();
        asset.UpdatedAt = now;
    }

    private static ManualAssetResponse ToResponse(ManualAsset asset) => new(
        asset.Id, asset.Name, asset.Kind, asset.Category, asset.Value, asset.ValuedAt, asset.Notes, asset.UpdatedAt);

    private static Guid? GetUserId(ClaimsPrincipal principal)
    {
        var subClaim = principal.FindFirst(JwtRegisteredClaimNames.Sub)?.Value;
        return subClaim is not null && Guid.TryParse(subClaim, out var userId) ? userId : null;
    }
}

public sealed record ManualAssetResponse(
    Guid Id,
    string Name,
    ManualAssetKind Kind,
    ManualAssetCategory Category,
    decimal Value,
    DateTime ValuedAt,
    string? Notes,
    DateTime UpdatedAt);
