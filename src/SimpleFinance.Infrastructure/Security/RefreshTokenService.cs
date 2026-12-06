using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SimpleFinance.Application.Auth;
using SimpleFinance.Domain.Entities;
using SimpleFinance.Infrastructure.Persistence;

namespace SimpleFinance.Infrastructure.Security;

/// <summary>
/// Opaque rotating refresh tokens against SimpleFinanceDbContext. Only SHA-256 hashes ever
/// cross into persistence — the plaintext is generated, returned, and forgotten in the same
/// call. Reuse-detection: a token is only ever revoked with ReplacedByTokenId set when it goes
/// through RotateAsync's happy path; presenting such a token again is therefore an unambiguous
/// replay signal and cascades a revoke across FamilyId. A token revoked any other way (e.g.
/// RevokeAllForUserAsync on logout/password-change) has ReplacedByTokenId == null and is
/// rejected as Invalid rather than treated as a reuse/replay event.
/// </summary>
public class RefreshTokenService : IRefreshTokenService
{
    private const int OpaqueTokenSizeBytes = 32;

    private readonly SimpleFinanceDbContext _db;
    private readonly JwtOptions _options;

    public RefreshTokenService(SimpleFinanceDbContext db, IOptions<JwtOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    public async Task<(string Plaintext, DateTime ExpiresAt)> IssueAsync(Guid userId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var plaintext = GenerateOpaqueToken();
        var expiresAt = now.AddDays(_options.RefreshTokenDays);

        var token = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = Hash(plaintext),
            ExpiresAt = expiresAt,
            CreatedAt = now,
            UpdatedAt = now,
        };
        token.FamilyId = token.Id;

        _db.RefreshTokens.Add(token);
        await _db.SaveChangesAsync(ct);

        return (plaintext, expiresAt);
    }

    public async Task<RefreshRotationResult> RotateAsync(string presentedPlaintext, CancellationToken ct = default)
    {
        var presentedHash = Hash(presentedPlaintext);
        var token = await _db.RefreshTokens.SingleOrDefaultAsync(rt => rt.TokenHash == presentedHash, ct);

        if (token is null)
        {
            return RefreshRotationResult.Invalid;
        }

        try
        {
            return await RotateTokenAsync(token, ct);
        }
        catch (DbUpdateConcurrencyException ex) when (ex.Entries.Count == 1 && ex.Entries[0].Entity == token)
        {
            var entry = _db.Entry(token);
            await entry.ReloadAsync(ct);
            return entry.State == EntityState.Detached
                ? RefreshRotationResult.Invalid
                : await RotateTokenAsync(token, ct);
        }
    }

    private async Task<RefreshRotationResult> RotateTokenAsync(RefreshToken token, CancellationToken ct)
    {
        var now = DateTime.UtcNow;

        if (token.RevokedAt is not null)
        {
            if (token.ReplacedByTokenId is not null)
            {
                // The presented token was already rotated once; being presented again is a
                // reuse/replay signal — cascade-revoke the whole rotation family.
                await RevokeFamilyAsync(token.FamilyId, now, ct);
                return RefreshRotationResult.ReusedAndFamilyRevoked;
            }

            // Revoked some other way (logout, password change) — reject, but not a reuse event.
            return RefreshRotationResult.Invalid;
        }

        if (token.ExpiresAt <= now)
        {
            return RefreshRotationResult.Expired;
        }

        var newPlaintext = GenerateOpaqueToken();
        var newExpiresAt = now.AddDays(_options.RefreshTokenDays);

        var newToken = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = token.UserId,
            TokenHash = Hash(newPlaintext),
            ExpiresAt = newExpiresAt,
            FamilyId = token.FamilyId,
            CreatedAt = now,
            UpdatedAt = now,
        };

        token.RevokedAt = now;
        token.ReplacedByTokenId = newToken.Id;
        token.UpdatedAt = now;

        _db.RefreshTokens.Add(newToken);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // SaveChanges rolls back the replacement insert on relational providers.
            _db.Entry(newToken).State = EntityState.Detached;
            throw;
        }

        return RefreshRotationResult.Succeeded(newPlaintext, newExpiresAt, token.UserId);
    }

    public async Task RevokeAsync(string presentedPlaintext, CancellationToken ct = default)
    {
        var hash = Hash(presentedPlaintext);
        var token = await _db.RefreshTokens.SingleOrDefaultAsync(rt => rt.TokenHash == hash, ct);

        if (token is null || token.RevokedAt is not null)
        {
            // Logout is idempotent — an unknown or already-revoked token is a no-op, not an error.
            return;
        }

        await RevokeActiveTokensAsync(_db.RefreshTokens.Where(rt => rt.Id == token.Id), DateTime.UtcNow, ct);
    }

    public Task RevokeAllForUserAsync(Guid userId, CancellationToken ct = default) =>
        RevokeActiveTokensAsync(_db.RefreshTokens.Where(rt => rt.UserId == userId), DateTime.UtcNow, ct);

    private Task RevokeFamilyAsync(Guid familyId, DateTime now, CancellationToken ct) =>
        RevokeActiveTokensAsync(_db.RefreshTokens.Where(rt => rt.FamilyId == familyId), now, ct);

    private async Task RevokeActiveTokensAsync(IQueryable<RefreshToken> tokens, DateTime now, CancellationToken ct)
    {
        while (true)
        {
            var active = await tokens.Where(rt => rt.RevokedAt == null).ToListAsync(ct);
            foreach (var token in active)
            {
                token.RevokedAt = now;
                token.UpdatedAt = now;
            }

            try
            {
                await _db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException ex) when (ex.Entries.All(e => e.Entity is RefreshToken token && active.Contains(token)))
            {
                // A token rotated after our read. Read the family again to include its successor.
                foreach (var token in active)
                {
                    _db.Entry(token).State = EntityState.Detached;
                }
            }
        }
    }

    private static string GenerateOpaqueToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(OpaqueTokenSizeBytes));

    private static string Hash(string plaintext) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(plaintext)));
}
