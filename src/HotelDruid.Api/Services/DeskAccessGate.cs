using System.Security.Claims;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public static class DeskAccessGate
{
    public static bool Enforced(IConfiguration configuration)
    {
        var provider = configuration["Identity:Provider"]?.Trim();
        var issuer = configuration["Identity:Issuer"]?.Trim();
        return string.Equals(provider, "keycloak", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(issuer);
    }

    public static IReadOnlyCollection<string> RolesOf(ClaimsPrincipal? user)
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (user is null)
            return roles;

        foreach (var claim in user.FindAll("hoteldruid_roles"))
            Add(roles, claim.Value);

        return roles;
    }

    private static void Add(HashSet<string> roles, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;

        var text = value.Trim();
        if (text.StartsWith('['))
        {
            try
            {
                var items = JsonSerializer.Deserialize<string[]>(text);
                if (items is not null)
                {
                    foreach (var item in items)
                        Add(roles, item);
                    return;
                }
            }
            catch (JsonException)
            {
                // A single role can contain a bracket. Keep the raw value.
            }
        }

        roles.Add(text);
    }
}

/// <summary>
/// Keycloak advertises its public host. The API reaches the same realm on the private host.
/// Metadata and signing-key requests are rewritten onto that private host.
/// </summary>
public sealed class IssuerRewriteHandler : HttpClientHandler
{
    private readonly string _fromHost;
    private readonly int _fromPort;
    private readonly string _toScheme;
    private readonly string _toHost;
    private readonly int _toPort;

    public IssuerRewriteHandler(string browserIssuer, string internalIssuer)
    {
        var from = new Uri(browserIssuer);
        var to = new Uri(internalIssuer);
        _fromHost = from.Host;
        _fromPort = from.Port;
        _toScheme = to.Scheme;
        _toHost = to.Host;
        _toPort = to.Port;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri is not null
            && request.RequestUri.Host.Equals(_fromHost, StringComparison.OrdinalIgnoreCase)
            && request.RequestUri.Port == _fromPort)
        {
            var rewritten = new UriBuilder(request.RequestUri)
            {
                Scheme = _toScheme,
                Host = _toHost,
                Port = _toPort
            };
            request.RequestUri = rewritten.Uri;
        }

        return base.SendAsync(request, cancellationToken);
    }
}

public sealed class DeskAccessMiddleware
{
    private readonly RequestDelegate _next;

    public DeskAccessMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context, IConfiguration configuration)
    {
        if (!DeskAccessGate.Enforced(configuration) || DeskAccess.IsOpen(context.Request.Path))
        {
            await _next(context);
            return;
        }

        if (!DeskAccess.IsGuarded(context.Request.Path))
        {
            await _next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var roles = DeskAccessGate.RolesOf(context.User);
        if (!DeskAccess.Allows(context.Request.Path, context.Request.Method, roles))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await _next(context);
    }
}
