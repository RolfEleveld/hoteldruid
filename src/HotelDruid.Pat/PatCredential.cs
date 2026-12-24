using System.Text;
using Microsoft.AspNetCore.Http;

namespace HotelDruid.Pat;

public sealed record PatPresented(string Scheme, string Secret);

public static class PatCredential
{
    public static PatPresented? Read(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (string.IsNullOrWhiteSpace(header))
            return null;

        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var secret = header["Bearer ".Length..].Trim();
            return string.IsNullOrWhiteSpace(secret) ? null : new PatPresented("Bearer", secret);
        }

        if (header.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            var encoded = header["Basic ".Length..].Trim();
            if (!TryDecodeBasic(encoded, out var user, out var secret))
                return null;
            if (!string.IsNullOrEmpty(user) || string.IsNullOrWhiteSpace(secret))
                return null;
            return new PatPresented("Basic", secret);
        }

        return null;
    }

    public static string BasicHeader(string pat)
        => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + pat));

    public static bool IsMcp(PathString path)
    {
        var value = path.Value ?? "";
        return value.Equals("/mcp", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("/mcp/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryDecodeBasic(string encoded, out string user, out string secret)
    {
        user = "";
        secret = "";
        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            var split = text.IndexOf(':');
            if (split < 0)
                return false;
            user = text[..split];
            secret = text[(split + 1)..];
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
