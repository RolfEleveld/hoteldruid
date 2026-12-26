using System.Net;
using System.Net.Http.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostTokenTests
{
    [Fact]
    public async Task Tokens_are_hashed_revocable_and_replaceable()
    {
        await using var host = await HostTestContext.StartAsync();
        var created = await host.CreateTokenAsync(ChannelHostRoles.Hotel, name: "desk");
        Assert.StartsWith("hdhotel_", created.Token);
        var listed = await host.Admin.GetFromJsonAsync<List<HostTokenPublic>>("/api/host/admin/tokens");
        Assert.Contains(listed!, row => row.Id == created.Record.Id && row.Role == ChannelHostRoles.Hotel);
        Assert.DoesNotContain(host.DiskText(), created.Token);
        Assert.Contains(HostTokenSecret.Hash(created.Token), host.DiskText());

        using var hotel = host.Client(created.Token);
        var key = await hotel.PutAsJsonAsync("/api/host/hotel/public-key", new { publicKeyPem = host.HotelKey.PublicKeyPem });
        Assert.Equal(HttpStatusCode.OK, key.StatusCode);

        var replaced = await host.Admin.PostAsync("/api/host/admin/tokens/" + created.Record.Id + "/replace", null);
        var next = await replaced.Content.ReadFromJsonAsync<HostTokenCreated>();
        Assert.True(replaced.IsSuccessStatusCode);
        Assert.NotEqual(created.Token, next!.Token);

        var old = await hotel.PutAsJsonAsync("/api/host/hotel/public-key", new { publicKeyPem = host.HotelKey.PublicKeyPem });
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);

        using var fresh = host.Client(next.Token);
        var again = await fresh.PutAsJsonAsync("/api/host/hotel/public-key", new { publicKeyPem = host.HotelKey.PublicKeyPem });
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);

        var revoked = await host.Admin.PostAsync("/api/host/admin/tokens/" + next.Record.Id + "/revoke", null);
        Assert.True(revoked.IsSuccessStatusCode);
        var after = await fresh.PutAsJsonAsync("/api/host/hotel/public-key", new { publicKeyPem = host.HotelKey.PublicKeyPem });
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
    }

    [Fact]
    public async Task Roles_are_scoped_and_web_form_is_rate_limited()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var ota = await host.CreateTokenAsync(ChannelHostRoles.Ota, "stand-in");
        var other = await host.CreateTokenAsync(ChannelHostRoles.Ota, "other");
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");

        using var otaClient = host.Client(ota.Token);
        var read = await otaClient.GetAsync("/api/host/availability?channelId=stand-in");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var crossed = await otaClient.GetAsync("/api/host/availability?channelId=other");
        Assert.Equal(HttpStatusCode.Forbidden, crossed.StatusCode);

        using var otherClient = host.Client(other.Token);
        var wrong = await otherClient.PostAsJsonAsync("/api/host/requests", Request("stand-in", "reservation"));
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);

        using var hotelClient = host.Client(hotel.Token);
        var hotelSubmit = await hotelClient.PostAsJsonAsync("/api/host/requests", Request("stand-in", "reservation"));
        Assert.Equal(HttpStatusCode.Forbidden, hotelSubmit.StatusCode);

        using var webClient = host.Client(web.Token);
        var first = await webClient.PostAsJsonAsync("/api/host/requests", Request("stand-in", "reservation", "WEB-1"));
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var second = await webClient.PostAsJsonAsync("/api/host/requests", Request("stand-in", "reservation", "WEB-2"));
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var third = await webClient.PostAsJsonAsync("/api/host/requests", Request("stand-in", "reservation", "WEB-3"));
        Assert.Equal(HttpStatusCode.Accepted, third.StatusCode);
        var fourth = await webClient.PostAsJsonAsync("/api/host/requests", Request("stand-in", "reservation", "WEB-4"));
        Assert.Equal(HttpStatusCode.TooManyRequests, fourth.StatusCode);

        var status = await webClient.GetAsync("/api/host/requests/none");
        Assert.Equal(HttpStatusCode.Forbidden, status.StatusCode);
    }

    private static object Request(string channelId, string type, string? reference = null) => new
    {
        channelId,
        requestType = type,
        bookingReference = reference ?? Guid.NewGuid().ToString("N")[..8],
        arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd"),
        departure = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(4).ToString("yyyy-MM-dd"),
        lastName = "Rossi",
        email = "ada@example.test",
        guests = 2,
        offerId = "offer-1"
    };
}
