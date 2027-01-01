using HotelDruid.Api.Models;
using HotelDruid.Pat;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed class PatFeatureSwitch(ISystemConfigurationStore configuration) : IPatFeatureSwitch
{
    public async Task<bool> AllowedAsync()
    {
        SystemConfiguration? config = await configuration.GetAsync();
        return config?.PersonalAccessTokensAllowed == true;
    }
}

public sealed class PatOwnerDirectory(
    AccessDirectory directory,
    IConfiguration configuration) : IPatOwnerDirectory
{
    public async Task<PatOwner?> GetByIdAsync(string ownerId)
    {
        if (string.Equals(ownerId, PatLimits.LocalOwnerId, StringComparison.Ordinal)
            && !DeskAccessGate.Enforced(configuration))
            return PatService.LocalOwner();

        var principal = await directory.GetAsync(ownerId);
        if (principal is null)
            return null;

        var resolved = await directory.GetResolvedAsync(principal.Issuer, principal.Subject);
        var roles = resolved?.Roles ?? principal.Roles;
        return new PatOwner
        {
            Id = principal.Id,
            Issuer = principal.Issuer,
            Subject = principal.Subject,
            Username = principal.Username,
            Kind = principal.Kind,
            Roles = roles.ToList()
        };
    }
}

public static class PatHost
{
    public static void Add(IServiceCollection services, string dataRoot)
    {
        services.AddSingleton(new PatFileStore(dataRoot));
        services.AddSingleton<IPatFeatureSwitch, PatFeatureSwitch>();
        services.AddSingleton<IPatOwnerDirectory, PatOwnerDirectory>();
        services.AddSingleton<PatService>();
        services.AddSingleton<IMcpToolContributor, PatMcpToolContributor>();
    }

    public static PatOwner? CurrentOwner(HttpContext context, IConfiguration configuration)
    {
        if (context.Items[PatLimits.UsedItem] is true)
            return null;

        if (!DeskAccessGate.Enforced(configuration))
            return PatService.LocalOwner();

        if (context.Items[DeskAccessMiddleware.ResolvedItem] is not ResolvedAccess resolved)
            return null;

        return new PatOwner
        {
            Id = resolved.Principal.Id,
            Issuer = resolved.Principal.Issuer,
            Subject = resolved.Principal.Subject,
            Username = resolved.Principal.Username,
            Kind = resolved.Principal.Kind,
            Roles = resolved.Roles.ToList()
        };
    }

    public static bool IsAdministrator(HttpContext context, IConfiguration configuration)
    {
        if (!DeskAccessGate.Enforced(configuration))
            return true;
        return context.Items[DeskAccessMiddleware.ResolvedItem] is ResolvedAccess resolved
            && resolved.IsAdministrator;
    }

    public static ResolvedAccess ToResolved(PatResolvedAccess pat) => new()
    {
        Principal = new AccessPrincipal
        {
            Id = pat.Owner.Id,
            Issuer = pat.Owner.Issuer,
            Subject = pat.Owner.Subject,
            Kind = pat.Owner.Kind,
            Username = pat.Owner.Username,
            Roles = pat.Roles.ToList()
        },
        Roles = pat.Roles.ToList(),
        Claims = pat.Claims.ToList(),
        Mask = pat.Mask,
        IsAdministrator = pat.IsAdministrator,
        Pending = pat.Roles.Count == 0
    };
}
