using System.Security.Claims;
using System.Security.Principal;
using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

public static class CallerIdentityReader
{
    public const string WindowsIssuer = "windows-local";

    public static CallerIdentity? Read(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated != true)
            return null;

        if (IsWindows(user))
            return ReadWindows(user);

        var issuer = First(user, "iss") ?? "";
        var subject = First(user, "sub") ?? First(user, ClaimTypes.NameIdentifier) ?? "";
        if (string.IsNullOrWhiteSpace(subject))
            return null;

        var username = First(user, "preferred_username") ?? First(user, "name") ?? First(user, ClaimTypes.Name);
        var email = First(user, "email") ?? First(user, ClaimTypes.Email);
        var emailVerified = IsTrue(First(user, "email_verified"));
        var clientId = First(user, "azp") ?? First(user, "client_id");
        var kind = IsService(username, clientId) ? "service" : "person";

        return new CallerIdentity
        {
            Issuer = issuer.Trim(),
            Subject = subject.Trim(),
            Kind = kind,
            Username = TrimToNull(username),
            Email = TrimToNull(email),
            EmailVerified = emailVerified,
            ClientId = TrimToNull(clientId)
        };
    }

    public static bool IsWindows(ClaimsPrincipal user)
    {
        if (user.Identity is WindowsIdentity)
            return true;
        var issuer = First(user, "iss");
        if (string.Equals(issuer, WindowsIssuer, StringComparison.OrdinalIgnoreCase))
            return true;
        var authType = user.Identity?.AuthenticationType;
        return string.Equals(authType, "Negotiate", StringComparison.OrdinalIgnoreCase)
            || string.Equals(authType, "NTLM", StringComparison.OrdinalIgnoreCase)
            || string.Equals(authType, "Kerberos", StringComparison.OrdinalIgnoreCase)
            || string.Equals(authType, "Windows", StringComparison.OrdinalIgnoreCase);
    }

    private static CallerIdentity ReadWindows(ClaimsPrincipal user)
    {
        var name = user.Identity?.Name
            ?? First(user, ClaimTypes.Name)
            ?? First(user, "preferred_username")
            ?? First(user, ClaimTypes.PrimarySid)
            ?? "windows-user";
        var sid = First(user, ClaimTypes.PrimarySid) ?? First(user, "sub") ?? name;
        return new CallerIdentity
        {
            Issuer = WindowsIssuer,
            Subject = sid.Trim(),
            Kind = "person",
            Username = name.Trim(),
            Email = TrimToNull(First(user, ClaimTypes.Email) ?? First(user, "email")),
            EmailVerified = false,
            ClientId = "windows-local"
        };
    }

    private static bool IsService(string? username, string? clientId)
    {
        if (!string.IsNullOrWhiteSpace(username)
            && username.StartsWith("service-account-", StringComparison.OrdinalIgnoreCase))
            return true;
        return string.IsNullOrWhiteSpace(username) && !string.IsNullOrWhiteSpace(clientId);
    }

    private static string? First(ClaimsPrincipal user, string type)
        => user.FindFirst(type)?.Value;

    private static bool IsTrue(string? value)
        => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";

    private static string? TrimToNull(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
