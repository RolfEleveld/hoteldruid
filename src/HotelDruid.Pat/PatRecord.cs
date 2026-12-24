namespace HotelDruid.Pat;

/// <summary>
/// One personal access token. The secret is never stored; only Hash is kept.
/// The owner is this record, not a name inside the token string.
/// </summary>
public sealed class PatRecord
{
    public string Id { get; set; } = "";
    public string Hash { get; set; } = "";
    public string OwnerId { get; set; } = "";
    public string OwnerIssuer { get; set; } = "";
    public string OwnerSubject { get; set; } = "";
    public string? OwnerUsername { get; set; }
    public string Name { get; set; } = "";
    public List<string> Scopes { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool Revoked { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? ExpiredReason { get; set; }
}

public sealed class PatPublic
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Scopes { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public bool Revoked { get; set; }
    public bool Expired { get; set; }
    public string? ExpiredReason { get; set; }
}

public sealed class PatCreated
{
    public string Token { get; set; } = "";
    public PatPublic Record { get; set; } = new();
}

public sealed class PatWriteRequest
{
    public string? Name { get; set; }
    public List<string>? Scopes { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
}

public sealed class PatOwner
{
    public string Id { get; set; } = "";
    public string Issuer { get; set; } = "";
    public string Subject { get; set; } = "";
    public string? Username { get; set; }
    public string Kind { get; set; } = "person";
    public List<string> Roles { get; set; } = [];
}

public static class PatLimits
{
    public const int DefaultDays = 90;
    public const int MaxDays = 365;
    public const string LocalOwnerId = "local-desk";
    public const string LocalIssuer = "hoteldruid-local";
    public const string LocalSubject = "local-desk";
    public const string Collection = "personal_access_tokens";
    public const string SecretItem = "HotelDruid.PatSecret";
    public const string UsedItem = "HotelDruid.PatUsed";
    public const string RecordItem = "HotelDruid.PatRecord";
}
