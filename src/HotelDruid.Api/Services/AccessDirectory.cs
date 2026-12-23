using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// Hotel-owned access directory. Roles live here, not in the identity token.
/// The request path reads an in-memory role mask. A role change replaces the entry at once.
/// </summary>
public sealed class AccessDirectory
{
    public const string Collection = "access_principals";
    private static readonly TimeSpan SeenThrottle = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions MarkerJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly IKeyValueStore _store;
    private readonly AccessAdmins _admins;
    private readonly string _dataRoot;
    private readonly ILogger<AccessDirectory> _logger;
    private readonly StandbyState? _standby;
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seenWrites = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _bootstrapLock = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public AccessDirectory(
        IKeyValueStore store,
        AccessAdmins admins,
        HotelDataRoot dataRoot,
        ILogger<AccessDirectory> logger,
        StandbyState? standby = null)
    {
        _store = store;
        _admins = admins;
        _dataRoot = dataRoot.Path;
        _logger = logger;
        _standby = standby;
    }

    public AccessAdmins Admins => _admins;

    public static string DocumentId(string issuer, string subject)
    {
        var material = issuer.Trim() + "|" + subject.Trim();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public async Task<ResolvedAccess> ObserveAsync(CallerIdentity identity, string path, string method, bool denied)
    {
        var id = DocumentId(identity.Issuer, identity.Subject);
        await _writeLock.WaitAsync();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var principal = await LoadAsync(id) ?? NewPrincipal(id, identity, now);
            ApplyIdentity(principal, identity);
            ApplyPendingRoles(principal);

            var envAdmin = _admins.Matches(identity);
            if (envAdmin)
            {
                principal.BootstrapSource = "env";
                if (!HasRole(principal, DeskAccess.Administrator))
                    principal.Roles.Add(DeskAccess.Administrator);
            }

            var recordSeen = _standby?.RecordLastSeen != false;
            var writeSeen = recordSeen && (denied
                || !_seenWrites.TryGetValue(id, out var lastWrite)
                || now - lastWrite >= SeenThrottle
                || principal.FirstSeenAt == principal.LastSeenAt && principal.LastSeenAt == default);

            if (recordSeen && (writeSeen || principal.FirstSeenAt == default))
            {
                if (principal.FirstSeenAt == default)
                    principal.FirstSeenAt = now;
                principal.LastSeenAt = now;
            }

            if (denied)
            {
                principal.LastDeniedAt = now;
                principal.LastDeniedPath = method.ToUpperInvariant() + " " + DeskAccess.Normalize(path);
            }

            if (recordSeen || denied)
                await SaveAsync(principal);
            if (writeSeen)
                _seenWrites[id] = now;

            var resolved = Resolve(principal, envAdmin);
            if (!envAdmin)
                resolved = await TryFirstUserAsync(identity, principal, resolved);
            else
                Cache(resolved);

            return resolved;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<ResolvedAccess?> GetResolvedAsync(string issuer, string subject)
    {
        var id = DocumentId(issuer, subject);
        if (_cache.TryGetValue(id, out var cached))
            return cached.Resolved;

        var principal = await LoadAsync(id);
        if (principal is null)
            return null;
        var envAdmin = _admins.Matches(ToIdentity(principal));
        var resolved = Resolve(principal, envAdmin);
        Cache(resolved);
        return resolved;
    }

    public DeskRoleMask MaskOf(string issuer, string subject)
    {
        var id = DocumentId(issuer, subject);
        return _cache.TryGetValue(id, out var cached) ? cached.Resolved.Mask : DeskRoleMask.None;
    }

    public async Task<IReadOnlyList<AccessPrincipal>> ListAsync()
    {
        var rows = await _store.ListAsync<AccessPrincipal>(Collection);
        return rows
            .Where(row => !string.IsNullOrWhiteSpace(row.Issuer)
                && !string.IsNullOrWhiteSpace(row.Subject)
                && row.FirstSeenAt != default)
            .Select(EnsureId)
            .OrderByDescending(row => row.LastSeenAt)
            .ToList();
    }

    public async Task<AccessPrincipal?> GetAsync(string id)
    {
        var row = await LoadAsync(id);
        return row is null ? null : EnsureId(row);
    }

    public async Task<(AccessPrincipal? Principal, string? Error)> ReplaceRolesAsync(
        string id,
        IEnumerable<string>? roles,
        string? changedBy)
    {
        await _writeLock.WaitAsync();
        try
        {
            var principal = await LoadAsync(id);
            if (principal is null)
                return (null, "not-found");

            var next = NormalizeRoles(roles);
            var identity = ToIdentity(principal);
            if (_admins.Matches(identity) && !next.Contains(DeskAccess.Administrator, StringComparer.OrdinalIgnoreCase))
                return (principal, "environment-admin");

            var currentlyAdmin = HasRole(principal, DeskAccess.Administrator)
                || string.Equals(principal.BootstrapSource, "env", StringComparison.OrdinalIgnoreCase)
                || string.Equals(principal.BootstrapSource, "first-user", StringComparison.OrdinalIgnoreCase);
            var staysAdmin = next.Contains(DeskAccess.Administrator, StringComparer.OrdinalIgnoreCase);
            if (currentlyAdmin && !staysAdmin && !_admins.IsConfigured)
            {
                var others = (await ListAsync()).Count(row =>
                    !string.Equals(row.Id, principal.Id, StringComparison.Ordinal)
                    && (HasRole(row, DeskAccess.Administrator)
                        || string.Equals(row.BootstrapSource, "env", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(row.BootstrapSource, "first-user", StringComparison.OrdinalIgnoreCase)));
                if (others == 0)
                    return (principal, "last-admin");
            }

            principal.Roles = next;
            principal.RolesChangedAt = DateTimeOffset.UtcNow;
            principal.RolesChangedBy = changedBy;
            if (!staysAdmin && string.Equals(principal.BootstrapSource, "first-user", StringComparison.OrdinalIgnoreCase))
                principal.BootstrapSource = null;
            await SaveAsync(principal);
            Cache(Resolve(principal, _admins.Matches(identity)));
            return (principal, null);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<(bool Deleted, string? Error)> ForgetAsync(string id)
    {
        await _writeLock.WaitAsync();
        try
        {
            var principal = await LoadAsync(id);
            if (principal is null)
                return (false, "not-found");
            if (principal.Roles.Count > 0)
                return (false, "has-roles");
            await _store.DeleteAsync(Collection, id);
            _cache.TryRemove(id, out _);
            _seenWrites.TryRemove(id, out _);
            return (true, null);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public bool BootstrapMarkerExists()
        => File.Exists(BootstrapPath());

    private async Task<ResolvedAccess> TryFirstUserAsync(CallerIdentity identity, AccessPrincipal principal, ResolvedAccess current)
    {
        if (current.IsAdministrator)
        {
            Cache(current);
            return current;
        }

        if (_admins.IsConfigured)
        {
            Cache(current);
            return current;
        }

        if (!string.Equals(identity.Kind, "person", StringComparison.OrdinalIgnoreCase))
        {
            Cache(current);
            return current;
        }

        await _bootstrapLock.WaitAsync();
        try
        {
            if (BootstrapMarkerExists())
            {
                Cache(current);
                return current;
            }

            var all = await ListAsync();
            if (all.Any(row => HasRole(row, DeskAccess.Administrator)
                || string.Equals(row.BootstrapSource, "first-user", StringComparison.OrdinalIgnoreCase)
                || string.Equals(row.BootstrapSource, "env", StringComparison.OrdinalIgnoreCase)))
            {
                Cache(current);
                return current;
            }

            principal.Roles = NormalizeRoles(principal.Roles.Append(DeskAccess.Administrator));
            principal.BootstrapSource = "first-user";
            principal.RolesChangedAt = DateTimeOffset.UtcNow;
            principal.RolesChangedBy = "first-user";
            await SaveAsync(principal);
            WriteBootstrapMarker(identity);
            var granted = Resolve(principal, envAdmin: false);
            Cache(granted);
            _logger.LogInformation("First signed-in person {Subject} is the hotel administrator.", identity.Subject);
            return granted;
        }
        finally
        {
            _bootstrapLock.Release();
        }
    }

    private ResolvedAccess Resolve(AccessPrincipal principal, bool envAdmin)
    {
        var roles = NormalizeRoles(principal.Roles);
        if (envAdmin && !roles.Contains(DeskAccess.Administrator, StringComparer.OrdinalIgnoreCase))
            roles.Add(DeskAccess.Administrator);

        var mask = DeskRoleMaskExtensions.ToMask(roles);
        var claims = DeskRoles.ClaimsOf(roles).ToList();
        var admin = (mask & DeskRoleMask.Administrator) != 0;
        return new ResolvedAccess
        {
            Principal = principal,
            Roles = roles,
            Claims = claims,
            Mask = mask,
            IsAdministrator = admin,
            Pending = roles.Count == 0
        };
    }

    private void Cache(ResolvedAccess resolved)
    {
        var id = string.IsNullOrWhiteSpace(resolved.Principal.Id)
            ? DocumentId(resolved.Principal.Issuer, resolved.Principal.Subject)
            : resolved.Principal.Id;
        resolved.Principal.Id = id;
        _cache[id] = new CacheEntry(resolved);
    }

    private async Task<AccessPrincipal?> LoadAsync(string id)
    {
        var row = await _store.GetAsync<AccessPrincipal>(Collection, id);
        return row is null ? null : EnsureId(row);
    }

    private async Task SaveAsync(AccessPrincipal principal)
    {
        EnsureId(principal);
        var indexKey = principal.Issuer + "|" + principal.Subject;
        await _store.PutAsync(Collection, principal.Id, principal, indexKey);
    }

    private static AccessPrincipal NewPrincipal(string id, CallerIdentity identity, DateTimeOffset now) => new()
    {
        Id = id,
        Issuer = identity.Issuer,
        Subject = identity.Subject,
        Kind = identity.Kind,
        Username = identity.Username,
        Email = identity.Email,
        EmailVerified = identity.EmailVerified,
        ClientId = identity.ClientId,
        FirstSeenAt = now,
        LastSeenAt = now,
        Roles = [],
        PendingRoles = []
    };

    private static void ApplyIdentity(AccessPrincipal principal, CallerIdentity identity)
    {
        principal.Kind = identity.Kind;
        principal.Username = identity.Username ?? principal.Username;
        principal.Email = identity.Email ?? principal.Email;
        principal.EmailVerified = identity.EmailVerified;
        principal.ClientId = identity.ClientId ?? principal.ClientId;
        principal.Issuer = identity.Issuer;
        principal.Subject = identity.Subject;
    }

    private static void ApplyPendingRoles(AccessPrincipal principal)
    {
        if (principal.PendingRoles.Count == 0)
            return;
        foreach (var role in NormalizeRoles(principal.PendingRoles))
        {
            if (!HasRole(principal, role))
                principal.Roles.Add(role);
        }
        principal.PendingRoles = [];
        principal.RolesChangedAt = DateTimeOffset.UtcNow;
        principal.RolesChangedBy ??= "pending";
    }

    private static List<string> NormalizeRoles(IEnumerable<string>? roles)
    {
        var next = new List<string>();
        if (roles is null)
            return next;
        foreach (var role in roles)
        {
            if (!DeskRoles.IsKnown(role))
                continue;
            var name = DeskRoles.Find(role)!.Name;
            if (!next.Contains(name, StringComparer.OrdinalIgnoreCase))
                next.Add(name);
        }
        return next;
    }

    private static bool HasRole(AccessPrincipal principal, string role)
        => principal.Roles.Any(value => string.Equals(value, role, StringComparison.OrdinalIgnoreCase));

    private static AccessPrincipal EnsureId(AccessPrincipal principal)
    {
        if (string.IsNullOrWhiteSpace(principal.Id))
            principal.Id = DocumentId(principal.Issuer, principal.Subject);
        principal.Roles ??= [];
        principal.PendingRoles ??= [];
        return principal;
    }

    private static CallerIdentity ToIdentity(AccessPrincipal principal) => new()
    {
        Issuer = principal.Issuer,
        Subject = principal.Subject,
        Kind = principal.Kind,
        Username = principal.Username,
        Email = principal.Email,
        EmailVerified = principal.EmailVerified,
        ClientId = principal.ClientId
    };

    private string BootstrapPath()
        => Path.Combine(_dataRoot, "collections", Collection, "_bootstrap.json");

    private void WriteBootstrapMarker(CallerIdentity identity)
    {
        var path = BootstrapPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var marker = new AccessBootstrapMarker
        {
            Issuer = identity.Issuer,
            Subject = identity.Subject,
            GrantedAt = DateTimeOffset.UtcNow
        };
        File.WriteAllText(path, JsonSerializer.Serialize(marker, MarkerJson));
    }

    private sealed record CacheEntry(ResolvedAccess Resolved);
}
