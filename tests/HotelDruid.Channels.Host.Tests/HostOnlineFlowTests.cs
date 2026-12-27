using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostOnlineFlowTests
{
    [Fact]
    public async Task Availability_publish_is_idempotent_and_stays_until_changed()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var ota = await host.CreateTokenAsync(ChannelHostRoles.Ota, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", published: 2);

        using var hotelClient = host.Client(hotel.Token);
        using var otaClient = host.Client(ota.Token);
        var first = await otaClient.GetFromJsonAsync<HostCachedAvailability>("/api/host/availability?channelId=stand-in");
        Assert.Equal(1, first!.Version);
        var path = Path.Combine(host.Root, "collections", "host_availability", "stand-in.json");
        var written = File.GetLastWriteTimeUtc(path);

        await Task.Delay(20);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", published: 2);
        var second = await otaClient.GetFromJsonAsync<HostCachedAvailability>("/api/host/availability?channelId=stand-in");
        Assert.Equal(first.Hash, second!.Hash);
        Assert.Equal(first.Version, second.Version);
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));

        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", published: 1);
        var changed = await otaClient.GetFromJsonAsync<HostCachedAvailability>("/api/host/availability?channelId=stand-in");
        Assert.NotEqual(first.Hash, changed!.Hash);
    }

    [Fact]
    public async Task Online_request_changes_state_only_after_hotel_action()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var ota = await host.CreateTokenAsync(ChannelHostRoles.Ota, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var seenForwarded = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hotelLoop = Task.Run(async () =>
        {
            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var envelope = await HostSocket.ReceiveAsync(socket, stop.Token);
                if (envelope.Type == ChannelHostEvents.Heartbeat)
                    continue;
                if (envelope.Type != ChannelHostEvents.ReservationRequested)
                    continue;
                var payload = ChannelHostJson.Payload<ChannelHostRequestPayload>(envelope)!;
                Assert.Equal("Rossi", payload.LastName);
                var delivery = await WaitForDeliveryAsync(host, payload.RequestId, ChannelHostStatus.Forwarded);
                seenForwarded.TrySetResult(delivery.Status);
                await Task.Delay(150, stop.Token);
                var still = await ReadDeliveryAsync(host, payload.RequestId);
                Assert.Equal(ChannelHostStatus.Forwarded, still!.Status);
                await HostSocket.SendAsync(socket, ChannelHostEvents.ReservationProcessed, new ChannelHostActionResult
                {
                    RequestId = payload.RequestId,
                    Status = ChannelHostStatus.IncomingWaitingApproval,
                    ConfirmationCode = "ABC-DEF",
                    BookingReference = payload.BookingReference,
                    Arrival = payload.Arrival,
                    Departure = payload.Departure,
                    BookingId = "stay-1"
                }, stop.Token);
            }
        }, stop.Token);

        using var otaClient = host.Client(ota.Token);
        var posted = otaClient.PostAsJsonAsync("/api/host/requests", new
        {
            channelId = "stand-in",
            requestType = "reservation",
            bookingReference = "ON-1",
            arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3).ToString("yyyy-MM-dd"),
            departure = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(5).ToString("yyyy-MM-dd"),
            lastName = "Rossi",
            firstName = "Ada",
            email = "ada@example.test",
            phone = "555-0100",
            guests = 2,
            offerId = "offer-1"
        });

        try
        {
            Assert.Equal(ChannelHostStatus.Forwarded, await seenForwarded.Task.WaitAsync(TimeSpan.FromSeconds(15)));
        }
        catch (TimeoutException)
        {
            if (hotelLoop.IsFaulted)
                await hotelLoop;
            throw;
        }
        var response = await posted;
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(ChannelHostStatus.IncomingWaitingApproval, doc.RootElement.GetProperty("delivery").GetProperty("status").GetString());
        Assert.Equal("ABC-DEF", doc.RootElement.GetProperty("result").GetProperty("confirmationCode").GetString());

        var disk = host.DiskText();
        Assert.DoesNotContain("Rossi", disk);
        Assert.DoesNotContain("ada@example.test", disk);
        Assert.DoesNotContain("555-0100", disk);
        stop.Cancel();
        try { await hotelLoop; } catch (OperationCanceledException) { } catch (WebSocketException) { }
    }

    private static async Task<HostDeliveryRecord> WaitForDeliveryAsync(HostTestContext host, string requestId, string status)
    {
        for (var i = 0; i < 40; i++)
        {
            var delivery = await ReadDeliveryAsync(host, requestId);
            if (delivery is not null && delivery.Status == status)
                return delivery;
            await Task.Delay(50);
        }

        throw new InvalidOperationException("delivery " + requestId + " did not reach " + status);
    }

    private static async Task<HostDeliveryRecord?> ReadDeliveryAsync(HostTestContext host, string requestId)
    {
        var path = Path.Combine(host.Root, "collections", "host_deliveries", requestId + ".json");
        if (!File.Exists(path))
            return null;
        return JsonSerializer.Deserialize<HostDeliveryRecord>(await File.ReadAllTextAsync(path), ChannelHostJson.Options);
    }
}
