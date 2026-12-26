using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostOfflineFlowTests
{
    [Fact]
    public async Task Instant_booking_is_rejected_while_the_hotel_is_offline()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var ota = await host.CreateTokenAsync(ChannelHostRoles.Ota, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");

        using var otaClient = host.Client(ota.Token);
        var posted = await otaClient.PostAsJsonAsync("/api/host/requests", Request("booking", "BK-1"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, posted.StatusCode);
        var body = await posted.Content.ReadAsStringAsync();
        Assert.Contains("hotel_offline", body);
        Assert.Contains("not bookable", body);
    }

    [Fact]
    public async Task Offline_reservation_is_encrypted_and_deleted_only_after_ack()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var ota = await host.CreateTokenAsync(ChannelHostRoles.Ota, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");

        using var otaClient = host.Client(ota.Token);
        var posted = await otaClient.PostAsJsonAsync("/api/host/requests", Request("reservation", "OFF-1"));
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        using var accepted = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        var requestId = accepted.RootElement.GetProperty("delivery").GetProperty("requestId").GetString()!;
        Assert.Equal(ChannelHostStatus.PendingAtAgent, accepted.RootElement.GetProperty("delivery").GetProperty("status").GetString());

        var pendingPath = Path.Combine(host.Root, "collections", "host_pending", requestId + ".json");
        Assert.True(File.Exists(pendingPath));
        var pendingJson = await File.ReadAllTextAsync(pendingPath);
        Assert.DoesNotContain("Rossi", pendingJson);
        Assert.DoesNotContain("ada@example.test", pendingJson);
        Assert.DoesNotContain("555-0100", pendingJson);
        Assert.DoesNotContain("Rossi", host.DiskText());

        var pending = JsonSerializer.Deserialize<HostPendingRecord>(pendingJson, ChannelHostJson.Options)!;
        var decrypted = ChannelHostCrypto.Decrypt<ChannelHostRequestPayload>(host.HotelKey.PrivateKeyPem, pending.Encrypted);
        Assert.Equal("Rossi", decrypted.LastName);
        Assert.Equal("ada@example.test", decrypted.Email);

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ChannelHostPendingPickup? pickup = null;
        while (pickup is null && !stop.IsCancellationRequested)
        {
            var envelope = await HostSocket.ReceiveAsync(socket, stop.Token);
            if (envelope.Type == ChannelHostEvents.PendingPickup)
                pickup = ChannelHostJson.Payload<ChannelHostPendingPickup>(envelope);
        }

        Assert.NotNull(pickup);
        Assert.Equal(requestId, pickup!.RequestId);
        Assert.True(File.Exists(pendingPath));
        var still = JsonSerializer.Deserialize<HostDeliveryRecord>(
            await File.ReadAllTextAsync(Path.Combine(host.Root, "collections", "host_deliveries", requestId + ".json")),
            ChannelHostJson.Options);
        Assert.Equal(ChannelHostStatus.PendingAtAgent, still!.Status);

        var opened = ChannelHostCrypto.Decrypt<ChannelHostRequestPayload>(host.HotelKey.PrivateKeyPem, pickup.Encrypted);
        Assert.Equal("OFF-1", opened.BookingReference);
        await HostSocket.SendAsync(socket, ChannelHostEvents.PendingAcked, new ChannelHostActionResult
        {
            RequestId = requestId,
            Status = ChannelHostStatus.IncomingWaitingApproval,
            ConfirmationCode = "XYZ-123",
            BookingReference = opened.BookingReference,
            Arrival = opened.Arrival,
            Departure = opened.Departure
        }, stop.Token);

        for (var i = 0; i < 40 && File.Exists(pendingPath); i++)
            await Task.Delay(50);
        Assert.False(File.Exists(pendingPath));
        var done = JsonSerializer.Deserialize<HostDeliveryRecord>(
            await File.ReadAllTextAsync(Path.Combine(host.Root, "collections", "host_deliveries", requestId + ".json")),
            ChannelHostJson.Options);
        Assert.Equal(ChannelHostStatus.IncomingWaitingApproval, done!.Status);
        Assert.Equal("XYZ-123", done.ConfirmationCode);
    }

    [Fact]
    public async Task Expired_pending_requests_are_purged()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostPendingSeconds"] = "1");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var ota = await host.CreateTokenAsync(ChannelHostRoles.Ota, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");

        using var otaClient = host.Client(ota.Token);
        var posted = await otaClient.PostAsJsonAsync("/api/host/requests", Request("reservation", "EXP-1"));
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        using var accepted = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        var requestId = accepted.RootElement.GetProperty("delivery").GetProperty("requestId").GetString()!;
        var pendingPath = Path.Combine(host.Root, "collections", "host_pending", requestId + ".json");
        Assert.True(File.Exists(pendingPath));

        await Task.Delay(1200);
        var availability = await otaClient.GetAsync("/api/host/availability?channelId=stand-in");
        Assert.Equal(HttpStatusCode.OK, availability.StatusCode);
        Assert.False(File.Exists(pendingPath));
    }

    private static object Request(string type, string reference) => new
    {
        channelId = "stand-in",
        requestType = type,
        bookingReference = reference,
        arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd"),
        departure = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(4).ToString("yyyy-MM-dd"),
        lastName = "Rossi",
        firstName = "Ada",
        email = "ada@example.test",
        phone = "555-0100",
        guests = 2,
        offerId = "offer-1"
    };
}
