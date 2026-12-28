using System.Security.Claims;
using System.Text.Encodings.Web;
using HotelDruid.Api.Models;
using HotelDruid.Pat;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.Negotiate;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HotelDruid.Api.Services;

public static class DeskAccessGate
{
    public static readonly string[] OidcProviders =
    [
        "keycloak", "entra", "azuread", "azure-ad", "oidc", "ldap"
    ];

    public static bool Enforced(IConfiguration configuration)
    {
        if (WindowsEnforced(configuration))
            return true;

        var provider = configuration["Identity:Provider"]?.Trim();
        var issuer = configuration["Identity:Issuer"]?.Trim();
        return IsOidcProvider(provider) && !string.IsNullOrWhiteSpace(issuer);
    }

    public static bool WindowsEnforced(IConfiguration configuration)
    {
        var provider = configuration["Identity:Provider"]?.Trim();
        if (string.Equals(provider, "windows", StringComparison.OrdinalIgnoreCase))
            return true;
        return string.Equals(configuration["Identity:WindowsLocalhost"], "true", StringComparison.OrdinalIgnoreCase);
    }

    public static bool OidcEnforced(IConfiguration configuration)
    {
        var provider = configuration["Identity:Provider"]?.Trim();
        var issuer = configuration["Identity:Issuer"]?.Trim();
        return IsOidcProvider(provider) && !string.IsNullOrWhiteSpace(issuer);
    }

    public static bool IsOidcProvider(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider))
            return false;
        foreach (var name in OidcProviders)
        {
            if (string.Equals(provider, name, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    public static void AddDeskAuthentication(WebApplicationBuilder builder)
    {
        var windows = WindowsEnforced(builder.Configuration);
        var oidc = OidcEnforced(builder.Configuration);
        if (!windows && !oidc)
            return;

        if (oidc && windows)
        {
            builder.Services.AddAuthentication(options =>
                {
                    options.DefaultScheme = "HotelDruid";
                    options.DefaultChallengeScheme = "HotelDruid";
                })
                .AddPolicyScheme("HotelDruid", "HotelDruid", options =>
                {
                    options.ForwardDefaultSelector = context =>
                        HasBearer(context) ? JwtBearerDefaults.AuthenticationScheme : WindowsSchemeName(builder.Configuration);
                })
                .AddJwtBearer(options => ConfigureJwt(options, builder.Configuration));
            AddWindows(builder.Services.AddAuthentication(), builder.Configuration);
            return;
        }

        if (oidc)
        {
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options => ConfigureJwt(options, builder.Configuration));
            return;
        }

        var auth = builder.Services.AddAuthentication(WindowsSchemeName(builder.Configuration));
        AddWindows(auth, builder.Configuration);
    }

    public const string WindowsScheme = "WindowsLocal";

    public static string WindowsSchemeName(IConfiguration? configuration = null)
        => UseNegotiate(configuration) ? NegotiateDefaults.AuthenticationScheme : WindowsScheme;

    private static bool UseNegotiate(IConfiguration? configuration)
        => OperatingSystem.IsWindows()
            && !string.Equals(configuration?["Identity:WindowsHandler"], "test", StringComparison.OrdinalIgnoreCase);

    private static void AddWindows(AuthenticationBuilder auth, IConfiguration configuration)
    {
        if (UseNegotiate(configuration))
            auth.AddNegotiate();
        else
            auth.AddScheme<AuthenticationSchemeOptions, LinuxWindowsAuthenticationHandler>(WindowsScheme, _ => { });
    }

    public static void ConfigureJwt(JwtBearerOptions options, IConfiguration configuration)
    {
        var internalIssuer = configuration["Identity:Issuer"]!.Trim().TrimEnd('/');
        var browserIssuer = configuration["Identity:BrowserIssuer"]?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(browserIssuer))
            browserIssuer = internalIssuer;

        options.Authority = browserIssuer;
        options.RequireHttpsMetadata = browserIssuer.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
        options.MapInboundClaims = false;
        options.TokenValidationParameters.ValidateAudience = false;
        options.TokenValidationParameters.ValidIssuer = browserIssuer;
        options.TokenValidationParameters.NameClaimType = "preferred_username";
        if (!string.Equals(browserIssuer, internalIssuer, StringComparison.OrdinalIgnoreCase))
            options.Backchannel = new HttpClient(new IssuerRewriteHandler(browserIssuer, internalIssuer));
    }

    private static bool HasBearer(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase);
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
    public const string ResolvedItem = "HotelDruid.ResolvedAccess";
    public const string ClaimsItem = "HotelDruid.AccessClaims";
    public const string RolesItem = "HotelDruid.AccessRoles";

    private readonly RequestDelegate _next;

    public DeskAccessMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(
        HttpContext context,
        IConfiguration configuration,
        AccessDirectory directory)
    {
        if (DeskAccess.IsOpen(context.Request.Path) || !DeskAccess.IsGuarded(context.Request.Path))
        {
            await _next(context);
            return;
        }

        if (context.Items[PatLimits.UsedItem] is true)
        {
            await ContinuePatAsync(context);
            return;
        }

        if (IsLocalChannelAgent(context))
        {
            await _next(context);
            return;
        }

        if (!DeskAccessGate.Enforced(configuration))
        {
            await _next(context);
            return;
        }

        if (context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var identity = CallerIdentityReader.Read(context.User);
        if (identity is null)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var path = context.Request.Path.Value;
        var method = context.Request.Method;
        var resolved = await directory.ObserveAsync(identity, path ?? "/", method, denied: false);
        context.Items[ResolvedItem] = resolved;
        context.Items[ClaimsItem] = resolved.Claims;
        context.Items[RolesItem] = resolved.Roles;

        var required = RequiredMask(context, path, method);
        if (resolved.Mask.Allows(required))
        {
            await _next(context);
            return;
        }

        await directory.ObserveAsync(identity, path ?? "/", method, denied: true);
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            error = "access-denied",
            required = DeskAccess.RequiredLabel(path, method)
        });
    }

    private async Task ContinuePatAsync(HttpContext context)
    {
        if (context.Items[PatAccessMiddleware.ResolvedItem] is not PatResolvedAccess pat)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        var resolved = PatHost.ToResolved(pat);
        context.Items[ResolvedItem] = resolved;
        context.Items[ClaimsItem] = resolved.Claims;
        context.Items[RolesItem] = resolved.Roles;

        var path = context.Request.Path.Value;
        var method = context.Request.Method;
        if (!PatScopes.AllowsRequest(pat.Scopes, path, method))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new
            {
                error = "pat-scope",
                required = PatScopes.AreaOf(path)
            });
            return;
        }

        var required = RequiredMask(context, path, method);
        if (resolved.Mask.Allows(required))
        {
            await _next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            error = "access-denied",
            required = DeskAccess.RequiredLabel(path, method)
        });
    }

    private static DeskRoleMask RequiredMask(HttpContext context, string? path, string method)
    {
        var metadata = context.GetEndpoint()?.Metadata.GetMetadata<HasRoleMetadata>();
        if (metadata is not null)
            return metadata.Mask;
        return DeskAccess.RequiredMask(path, method);
    }

    /// <summary>
    /// The local channel agent calls loopback as the service account. The header
    /// marks that caller. A PAT, when presented, still goes through the PAT gate.
    /// </summary>
    private static bool IsLocalChannelAgent(HttpContext context)
    {
        var path = DeskAccess.Normalize(context.Request.Path);
        if (!IsChannelAgentPath(path))
            return false;
        if (!CertificateBinding.IsLoopback(context))
            return false;
        var header = context.Request.Headers[HotelDruid.Channels.ChannelLimits.AgentHeader].ToString();
        return string.Equals(header, HotelDruid.Channels.ChannelLimits.AgentHeaderValue, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsChannelAgentPath(string path)
    {
        if (path.StartsWith("/api/channels/agent", StringComparison.OrdinalIgnoreCase))
            return true;
        return path.Equals("/api/channels", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/reservations", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/availability", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/availability/snapshots", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/rate-plans", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/offers", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/offer-rates", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/room-types", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/booking-mapping", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/booking-status", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/google-mapping", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/google-status", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/booking-reports", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/channels/booking-reports/", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/channels/public-key", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Negotiate is a Windows feature. On Linux the hotel still compiles and starts;
/// a test host can replace this scheme with a Windows principal.
/// </summary>
public sealed class LinuxWindowsAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public LinuxWindowsAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        => Task.FromResult(AuthenticateResult.NoResult());
}
