using HotelDruid.Shared;

namespace HotelDruid.Pat;

public interface IPatFeatureSwitch
{
    Task<bool> AllowedAsync();
}

public interface IPatOwnerDirectory
{
    Task<PatOwner?> GetByIdAsync(string ownerId);
}

public sealed class PatService
{
    private static readonly TimeSpan LastUseThrottle = TimeSpan.FromMinutes(1);
    private readonly PatFileStore _store;
    private readonly IPatFeatureSwitch _feature;
    private readonly IPatOwnerDirectory _owners;

    public PatService(PatFileStore store, IPatFeatureSwitch feature, IPatOwnerDirectory owners)
    {
        _store = store;
        _feature = feature;
        _owners = owners;
    }

    public PatFileStore Store => _store;

    public Task<bool> FeatureAllowedAsync() => _feature.AllowedAsync();

    public async Task<(PatCreated? Created, string? Error)> CreateAsync(PatOwner owner, PatWriteRequest request)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        var name = (request.Name ?? "").Trim();
        if (name.Length == 0)
            return (null, "name-required");
        var scopes = PatScopes.NormalizeAll(request.Scopes);
        if (scopes.Count == 0)
            return (null, "scopes-required");
        if (!PatScopes.Fits(scopes, owner.Roles))
            return (null, "scope-not-allowed");
        if (!TryExpiry(request.ExpiresAt, out var expires, out var expiryError))
            return (null, expiryError);

        var secret = PatSecret.Create();
        var record = new PatRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Hash = PatSecret.Hash(secret),
            OwnerId = owner.Id,
            OwnerIssuer = owner.Issuer,
            OwnerSubject = owner.Subject,
            OwnerUsername = owner.Username,
            Name = name,
            Scopes = scopes,
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = expires
        };
        await _store.SaveAsync(record);
        return (new PatCreated { Token = secret, Record = ToPublic(record) }, null);
    }

    public async Task<IReadOnlyList<PatPublic>> ListOwnAsync(string ownerId)
    {
        var rows = await _store.ListAsync();
        return rows
            .Where(row => string.Equals(row.OwnerId, ownerId, StringComparison.Ordinal))
            .OrderByDescending(row => row.CreatedAt)
            .Select(ToPublic)
            .ToList();
    }

    public async Task<(PatPublic? Record, string? Error)> UpdateOwnAsync(PatOwner owner, string id, PatWriteRequest request)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        var record = await _store.GetAsync(id);
        if (record is null || !string.Equals(record.OwnerId, owner.Id, StringComparison.Ordinal))
            return (null, "not-found");
        if (record.Revoked)
            return (null, "revoked");

        if (!string.IsNullOrWhiteSpace(request.Name))
            record.Name = request.Name.Trim();

        if (request.Scopes is not null)
        {
            var scopes = PatScopes.NormalizeAll(request.Scopes);
            if (scopes.Count == 0)
                return (null, "scopes-required");
            if (!PatScopes.Fits(scopes, owner.Roles))
                return (null, "scope-not-allowed");
            record.Scopes = scopes;
        }
        else if (!PatScopes.Fits(record.Scopes, owner.Roles))
        {
            return (null, "scope-not-allowed");
        }

        if (request.ExpiresAt is not null)
        {
            if (!TryExpiry(request.ExpiresAt, out var expires, out var expiryError))
                return (null, expiryError);
            record.ExpiresAt = expires;
        }

        if (record.ExpiresAt > DateTimeOffset.UtcNow && PatScopes.Fits(record.Scopes, owner.Roles))
            record.ExpiredReason = null;

        await _store.SaveAsync(record);
        return (ToPublic(record), null);
    }

    public async Task<(bool Ok, string? Error)> RevokeOwnAsync(string ownerId, string id)
    {
        var record = await _store.GetAsync(id);
        if (record is null || !string.Equals(record.OwnerId, ownerId, StringComparison.Ordinal))
            return (false, "not-found");
        await RevokeAsync(record);
        return (true, null);
    }

    public async Task<int> RevokeAllOwnAsync(string ownerId)
        => await RevokeAllAsync(ownerId, revoked: true);

    public async Task<int> ExpireAllAsync(string ownerId, string reason)
    {
        var rows = await _store.ListAsync();
        var count = 0;
        foreach (var row in rows.Where(item => string.Equals(item.OwnerId, ownerId, StringComparison.Ordinal)))
        {
            if (row.Revoked)
                continue;
            row.ExpiresAt = DateTimeOffset.UtcNow;
            row.ExpiredReason = reason;
            await _store.SaveAsync(row);
            count++;
        }
        return count;
    }

    public async Task<int> ExpireExceedingAsync(string ownerId, IEnumerable<string>? roles)
    {
        var rows = await _store.ListAsync();
        var count = 0;
        var now = DateTimeOffset.UtcNow;
        foreach (var row in rows.Where(item => string.Equals(item.OwnerId, ownerId, StringComparison.Ordinal)))
        {
            if (row.Revoked || row.ExpiresAt <= now)
                continue;
            if (PatScopes.Fits(row.Scopes, roles))
                continue;
            row.ExpiresAt = now;
            row.ExpiredReason = "roles-reduced";
            await _store.SaveAsync(row);
            count++;
        }
        return count;
    }

    public async Task<(PatRecord? Record, PatOwner? Owner, string? Error)> AuthenticateAsync(string secret)
    {
        if (!await _feature.AllowedAsync())
            return (null, null, "feature-off");
        if (string.IsNullOrWhiteSpace(secret))
            return (null, null, "invalid");

        var record = await _store.FindByHashAsync(PatSecret.Hash(secret));
        if (record is null)
            return (null, null, "invalid");
        if (record.Revoked)
            return (record, null, "revoked");
        if (record.ExpiresAt <= DateTimeOffset.UtcNow)
            return (record, null, "expired");

        var owner = await _owners.GetByIdAsync(record.OwnerId);
        if (owner is null)
            return (record, null, "owner-missing");
        if (!PatScopes.Fits(record.Scopes, owner.Roles))
            return (record, owner, "roles-reduced");

        await TouchAsync(record);
        return (record, owner, null);
    }

    public static PatPublic ToPublic(PatRecord record)
    {
        var expired = record.ExpiresAt <= DateTimeOffset.UtcNow;
        return new PatPublic
        {
            Id = record.Id,
            Name = record.Name,
            Scopes = record.Scopes.ToList(),
            CreatedAt = record.CreatedAt,
            LastUsedAt = record.LastUsedAt,
            ExpiresAt = record.ExpiresAt,
            Revoked = record.Revoked,
            Expired = expired,
            ExpiredReason = record.ExpiredReason
        };
    }

    public static PatOwner LocalOwner() => new()
    {
        Id = PatLimits.LocalOwnerId,
        Issuer = PatLimits.LocalIssuer,
        Subject = PatLimits.LocalSubject,
        Username = "local",
        Kind = "person",
        Roles = [DeskAccess.Administrator]
    };

    private async Task TouchAsync(PatRecord record)
    {
        var now = DateTimeOffset.UtcNow;
        if (record.LastUsedAt is not null && now - record.LastUsedAt < LastUseThrottle)
            return;
        record.LastUsedAt = now;
        await _store.SaveAsync(record);
    }

    private async Task RevokeAsync(PatRecord record)
    {
        if (record.Revoked)
            return;
        record.Revoked = true;
        record.RevokedAt = DateTimeOffset.UtcNow;
        await _store.SaveAsync(record);
    }

    private async Task<int> RevokeAllAsync(string ownerId, bool revoked)
    {
        var rows = await _store.ListAsync();
        var count = 0;
        foreach (var row in rows.Where(item => string.Equals(item.OwnerId, ownerId, StringComparison.Ordinal)))
        {
            if (row.Revoked)
                continue;
            if (revoked)
                await RevokeAsync(row);
            count++;
        }
        return count;
    }

    private static bool TryExpiry(DateTimeOffset? requested, out DateTimeOffset expires, out string? error)
    {
        var now = DateTimeOffset.UtcNow;
        expires = requested ?? now.AddDays(PatLimits.DefaultDays);
        error = null;
        if (expires <= now)
        {
            error = "expiry-past";
            return false;
        }
        if (expires > now.AddDays(PatLimits.MaxDays).AddMinutes(5))
        {
            error = "expiry-too-far";
            return false;
        }
        return true;
    }
}
