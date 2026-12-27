using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Api;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class ChannelComponentApiTests
{
    [Fact]
    public async Task Plain_hotel_lists_components_as_not_added_and_still_serves_status()
    {
        await using var host = await OpenHostAsync();
        var status = await host.Client.GetFromJsonAsync<JsonElement>("/api/status");
        Assert.False(string.IsNullOrWhiteSpace(Text(status, "Version")));

        var catalog = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/components");
        Assert.Empty(catalog.GetProperty(Name(catalog, "Installed")).EnumerateArray());
        Assert.Contains(catalog.GetProperty(Name(catalog, "Components")).EnumerateArray(), row =>
            Text(row, "Id") == "tls" && Text(row, "Kind") == "extension" && Flag(row, "Tested"));

        var channels = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/status");
        Assert.False(Flag(channels, "Allowed"));
    }

    [Fact]
    public async Task Adding_booking_com_then_google_reuses_shared_components()
    {
        await using var host = await OpenHostAsync();
        var booking = await host.Client.PostAsync("/api/channels/recipes/booking.com", null);
        Assert.True(booking.IsSuccessStatusCode, await booking.Content.ReadAsStringAsync());
        var bookingBody = await booking.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(bookingBody.GetProperty(Name(bookingBody, "Added")).EnumerateArray(), row => row.GetString() == "booking-com");

        var google = await host.Client.PostAsync("/api/channels/recipes/google", null);
        Assert.True(google.IsSuccessStatusCode, await google.Content.ReadAsStringAsync());
        var googleBody = await google.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(googleBody.GetProperty(Name(googleBody, "Added")).EnumerateArray(), row => row.GetString() == "google");
        Assert.Contains(googleBody.GetProperty(Name(googleBody, "AlreadyPresent")).EnumerateArray(), row => row.GetString() == "channels");
        Assert.DoesNotContain(googleBody.GetProperty(Name(googleBody, "Added")).EnumerateArray(), row => row.GetString() == "channels");

        var channels = await host.Client.GetFromJsonAsync<JsonElement>("/api/channels/status");
        Assert.True(Flag(channels, "Allowed"));
        Assert.Contains(channels.GetProperty(Name(channels, "Channels")).EnumerateArray(), row => Text(row, "Connector") == "booking.com");
        Assert.Contains(channels.GetProperty(Name(channels, "Channels")).EnumerateArray(), row => Text(row, "Connector") == "google");
    }

    private static async Task<OpenHost> OpenHostAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "api-components-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", root));
        var host = new OpenHost(factory, root);
        await Task.CompletedTask;
        return host;
    }

    private static string Name(JsonElement element, string pascal)
        => element.TryGetProperty(pascal, out _) ? pascal : char.ToLowerInvariant(pascal[0]) + pascal[1..];

    private static string? Text(JsonElement element, string pascal)
    {
        var name = Name(element, pascal);
        return element.TryGetProperty(name, out var value) ? value.GetString() : null;
    }

    private static bool Flag(JsonElement element, string pascal)
    {
        var name = Name(element, pascal);
        return element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
    }

    private sealed class OpenHost(WebApplicationFactory<Program> factory, string root) : IAsyncDisposable
    {
        public HttpClient Client { get; } = factory.CreateClient();
        public string Root { get; } = root;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await factory.DisposeAsync();
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }
}
