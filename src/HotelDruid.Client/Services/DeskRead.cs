using System.Net;
using System.Net.Http.Json;

namespace HotelDruid.Client.Services;

public enum DeskReadOutcome
{
    Ok,
    Refused,
    Unavailable
}

public readonly record struct DeskRead<T>(DeskReadOutcome Outcome, T? Value)
{
    public static DeskRead<T> Ok(T? value) => new(DeskReadOutcome.Ok, value);
    public static DeskRead<T> Refused() => new(DeskReadOutcome.Refused, default);
    public static DeskRead<T> Unavailable() => new(DeskReadOutcome.Unavailable, default);
}

/// <summary>
/// One read of a hotel address. A refusal or a missing hotel leaves the page in place.
/// </summary>
public static class DeskRead
{
    public static async Task<DeskRead<T>> GetAsync<T>(HttpClient http, string uri, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.GetAsync(uri, cancellationToken);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return DeskRead<T>.Refused();
            if (!response.IsSuccessStatusCode)
                return DeskRead<T>.Unavailable();

            var value = await response.Content.ReadFromJsonAsync<T>(cancellationToken);
            return DeskRead<T>.Ok(value);
        }
        catch (Exception)
        {
            return DeskRead<T>.Unavailable();
        }
    }
}
