using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using HotelDruid.Shared;

namespace HotelDruid.Client.Services;

/// <summary>Translates the stored anonymous-guest marker for display across all desk screens. Storage is unchanged.</summary>
public sealed class AnonymousGuestDisplayHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        if (language is not ("de" or "es" or "it"))
            return await base.SendAsync(request, cancellationToken);

        var response = await base.SendAsync(request, cancellationToken);
        var path = request.RequestUri?.AbsolutePath ?? "";
        // Data exports remain a faithful representation of stored data.
        if (path.StartsWith("/api/privacy/subjects/", StringComparison.OrdinalIgnoreCase)
            && path.EndsWith("/export", StringComparison.OrdinalIgnoreCase))
            return response;
        var type = response.Content?.Headers.ContentType;
        if (!response.IsSuccessStatusCode || type?.MediaType is null
            || !(type.MediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                 || type.MediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase))
            || response.Content!.Headers.ContentDisposition?.DispositionType == "attachment")
            return response;

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (bytes.AsSpan().IndexOf("Anonymous guest (ANON-"u8) < 0)
            return response;

        var replacement = new ByteArrayContent(Encoding.UTF8.GetBytes(AnonymousGuest.Localize(Encoding.UTF8.GetString(bytes), language)));
        foreach (var header in response.Content.Headers)
        {
            if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                && !header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        replacement.Headers.ContentType = new MediaTypeHeaderValue(type.MediaType) { CharSet = "utf-8" };
        response.Content.Dispose();
        response.Content = replacement;
        return response;
    }
}
