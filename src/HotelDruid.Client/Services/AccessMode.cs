using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace HotelDruid.Client.Services;

public sealed class AccessMode
{
    public AccessMode(bool enforced)
    {
        Enforced = enforced;
    }

    public bool Enforced { get; }
}

/// <summary>
/// Used when Keycloak is not the front. The desk stays open and no role is required.
/// </summary>
public sealed class OpenDeskAuthenticationStateProvider : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync()
        => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
}
