using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>
/// IDENTITY_ADMINS / Identity:Admins. ASP.NET Core binds Identity__Admins.
/// IDENTITY_ADMINS is read directly when the configuration key is empty.
/// </summary>
public sealed class AccessAdmins
{
    private readonly Entry[] _entries;

    private AccessAdmins(Entry[] entries)
    {
        _entries = entries;
    }

    public bool IsConfigured => _entries.Length > 0;

    public static AccessAdmins Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return new AccessAdmins([]);

        var entries = new List<Entry>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.StartsWith("sub:", StringComparison.OrdinalIgnoreCase))
                entries.Add(new Entry(MatchKind.Subject, part[4..].Trim()));
            else if (part.StartsWith("user:", StringComparison.OrdinalIgnoreCase))
                entries.Add(new Entry(MatchKind.Username, part[5..].Trim()));
            else if (part.StartsWith("email:", StringComparison.OrdinalIgnoreCase))
                entries.Add(new Entry(MatchKind.Email, part[6..].Trim()));
            else
                entries.Add(new Entry(MatchKind.Any, part));
        }

        return new AccessAdmins(entries.Where(entry => entry.Value.Length > 0).ToArray());
    }

    public static AccessAdmins From(IConfiguration configuration)
    {
        var admins = configuration["Identity:Admins"];
        if (string.IsNullOrWhiteSpace(admins))
            admins = Environment.GetEnvironmentVariable("IDENTITY_ADMINS");
        return Parse(admins);
    }

    public bool Matches(CallerIdentity identity)
    {
        foreach (var entry in _entries)
        {
            if (Matches(entry, identity))
                return true;
        }
        return false;
    }

    private static bool Matches(Entry entry, CallerIdentity identity)
    {
        return entry.Kind switch
        {
            MatchKind.Subject => EqualsExact(identity.Subject, entry.Value),
            MatchKind.Username => EqualsInsensitive(identity.Username, entry.Value),
            MatchKind.Email => identity.EmailVerified && EqualsInsensitive(identity.Email, entry.Value),
            _ => EqualsExact(identity.Subject, entry.Value)
                || EqualsInsensitive(identity.Username, entry.Value)
                || (identity.EmailVerified && EqualsInsensitive(identity.Email, entry.Value))
        };
    }

    private static bool EqualsExact(string? left, string right)
        => !string.IsNullOrWhiteSpace(left) && string.Equals(left.Trim(), right, StringComparison.Ordinal);

    private static bool EqualsInsensitive(string? left, string right)
        => !string.IsNullOrWhiteSpace(left) && string.Equals(left.Trim(), right, StringComparison.OrdinalIgnoreCase);

    private enum MatchKind { Any, Subject, Username, Email }

    private readonly record struct Entry(MatchKind Kind, string Value);
}

public sealed class HotelDataRoot
{
    public HotelDataRoot(string path) => Path = path;
    public string Path { get; }
}
