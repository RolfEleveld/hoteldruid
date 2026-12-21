using System.Net.Http.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace HotelDruid.Client.Services;

public sealed class AccessMode
{
    public AccessMode(bool enforced, bool windows = false)
    {
        Enforced = enforced;
        Windows = windows;
    }

    public bool Enforced { get; }
    public bool Windows { get; }
}

/// <summary>
/// Used when Keycloak is not the front. The desk stays open and no role is required.
/// </summary>
public sealed class OpenDeskAuthenticationStateProvider : AuthenticationStateProvider
{
    public override Task<AuthenticationState> GetAuthenticationStateAsync()
        => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
}

/// <summary>
/// Localhost Windows accounts. The browser sends Negotiate; the API maps the account.
/// </summary>
public sealed class WindowsDeskAuthenticationStateProvider : AuthenticationStateProvider
{
    private readonly HttpClient _http;

    public WindowsDeskAuthenticationStateProvider(HttpClient http)
    {
        _http = http;
    }

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        try
        {
            var me = await _http.GetFromJsonAsync<HotelDruid.Shared.MeProfile>("/api/me");
            if (me?.Enforced == true && !string.IsNullOrWhiteSpace(me.Subject))
            {
                var claims = new List<Claim>
                {
                    new("sub", me.Subject),
                    new("iss", me.Issuer ?? "windows-local"),
                    new(ClaimTypes.Name, me.Username ?? me.Subject)
                };
                return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(claims, "Negotiate")));
            }
        }
        catch
        {
        }

        return new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity()));
    }
}
