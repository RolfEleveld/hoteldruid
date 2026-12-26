using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

public sealed class HostTokenService
{
    private readonly HostFileStore _store;

    public HostTokenService(HostFileStore store)
    {
        _store = store;
    }

    public async Task<(HostTokenCreated? Created, string? Error)> CreateAsync(HostTokenWrite incoming)
    {
        var role = (incoming.Role ?? "").Trim().ToLowerInvariant();
        if (role is not (ChannelHostRoles.Hotel or ChannelHostRoles.Ota or ChannelHostRoles.WebForm))
            return (null, "role-invalid");
        if (role is ChannelHostRoles.Ota or ChannelHostRoles.WebForm && string.IsNullOrWhiteSpace(incoming.ChannelId))
            return (null, "channel-required");

        var secret = HostTokenSecret.Create(role);
        var record = new HostTokenRecord
        {
            Id = Guid.NewGuid().ToString("N"),
            Hash = HostTokenSecret.Hash(secret),
            Role = role,
            Name = string.IsNullOrWhiteSpace(incoming.Name) ? role : incoming.Name.Trim(),
            HotelId = string.IsNullOrWhiteSpace(incoming.HotelId) ? "hotel" : incoming.HotelId.Trim(),
            ChannelId = string.IsNullOrWhiteSpace(incoming.ChannelId) ? null : incoming.ChannelId.Trim(),
            CreatedAt = DateTimeOffset.UtcNow,
            ExpiresAt = incoming.ExpiresAt
        };
        await _store.SaveAsync(HostCollections.Tokens, record.Id, record);
        return (new HostTokenCreated { Token = secret, Record = ToPublic(record) }, null);
    }

    public async Task<IReadOnlyList<HostTokenPublic>> ListAsync()
    {
        var rows = await _store.ListAsync<HostTokenRecord>(HostCollections.Tokens);
        return rows.OrderBy(row => row.CreatedAt).Select(ToPublic).ToList();
    }

    public async Task<(HostTokenPublic? Record, string? Error)> RevokeAsync(string id)
    {
        var record = await _store.GetAsync<HostTokenRecord>(HostCollections.Tokens, id);
        if (record is null)
            return (null, "token-missing");
        record.Revoked = true;
        record.RevokedAt = DateTimeOffset.UtcNow;
        await _store.SaveAsync(HostCollections.Tokens, record.Id, record);
        return (ToPublic(record), null);
    }

    public async Task<(HostTokenCreated? Created, string? Error)> ReplaceAsync(string id)
    {
        var existing = await _store.GetAsync<HostTokenRecord>(HostCollections.Tokens, id);
        if (existing is null)
            return (null, "token-missing");
        var (created, error) = await CreateAsync(new HostTokenWrite
        {
            Role = existing.Role,
            Name = existing.Name,
            HotelId = existing.HotelId,
            ChannelId = existing.ChannelId,
            ExpiresAt = existing.ExpiresAt
        });
        if (created is null)
            return (null, error);
        existing.Revoked = true;
        existing.RevokedAt = DateTimeOffset.UtcNow;
        existing.ReplacedBy = created.Record.Id;
        await _store.SaveAsync(HostCollections.Tokens, existing.Id, existing);
        return (created, null);
    }

    public async Task<HostTokenRecord?> ResolveAsync(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
            return null;
        var hash = HostTokenSecret.Hash(secret.Trim());
        var rows = await _store.ListAsync<HostTokenRecord>(HostCollections.Tokens);
        var match = rows.FirstOrDefault(row => string.Equals(row.Hash, hash, StringComparison.OrdinalIgnoreCase));
        if (match is null || match.Revoked)
            return null;
        if (match.ExpiresAt is { } expiry && expiry <= DateTimeOffset.UtcNow)
            return null;
        match.LastUsedAt = DateTimeOffset.UtcNow;
        await _store.SaveAsync(HostCollections.Tokens, match.Id, match);
        return match;
    }

    public static HostTokenPublic ToPublic(HostTokenRecord record) => new()
    {
        Id = record.Id,
        Role = record.Role,
        Name = record.Name,
        HotelId = record.HotelId,
        ChannelId = record.ChannelId,
        CreatedAt = record.CreatedAt,
        LastUsedAt = record.LastUsedAt,
        ExpiresAt = record.ExpiresAt,
        Revoked = record.Revoked
    };
}
