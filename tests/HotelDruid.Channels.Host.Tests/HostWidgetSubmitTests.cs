using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostWidgetSubmitTests
{
    [Fact]
    public async Task Online_widget_booking_returns_confirmation_after_hotel_ack()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in", needsApproval: false);

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var hotelLoop = Task.Run(async () =>
        {
            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var envelope = await HostSocket.ReceiveAsync(socket, stop.Token);
                if (envelope.Type != ChannelHostEvents.ReservationRequested)
                    continue;
                var payload = ChannelHostJson.Payload<ChannelHostRequestPayload>(envelope)!;
                Assert.Equal("Rossi", payload.LastName);
                Assert.Equal("Late arrival", payload.Notes);
                await HostSocket.SendAsync(socket, ChannelHostEvents.ReservationProcessed, new ChannelHostActionResult
                {
                    RequestId = payload.RequestId,
                    Status = ChannelHostStatus.Confirmed,
                    ConfirmationCode = "ABC-DEF",
                    BookingReference = payload.BookingReference,
                    Arrival = payload.Arrival,
                    Departure = payload.Departure,
                    BookingId = "stay-widget"
                }, stop.Token);
            }
        }, stop.Token);

        using var client = host.Client(web.Token);
        var posted = await client.PostAsJsonAsync("/api/widget/requests", Request("booking", "WG-ON"));
        var body = await posted.Content.ReadAsStringAsync();
        Assert.True(posted.IsSuccessStatusCode, body);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(ChannelHostStatus.Confirmed, doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("ABC-DEF", doc.RootElement.GetProperty("confirmationCode").GetString());
        Assert.DoesNotContain("Rossi", host.DiskText());
        Assert.DoesNotContain("ada@example.test", host.DiskText());
        stop.Cancel();
        try { await hotelLoop; } catch (OperationCanceledException) { } catch (WebSocketException) { }
    }

    [Fact]
    public async Task Offline_reservation_is_encrypted_and_instant_booking_is_rejected()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in", needsApproval: true);

        using var client = host.Client(web.Token);
        var reserved = await client.PostAsJsonAsync("/api/host/widget/requests", Request("reservation", "WG-OFF"));
        Assert.Equal(HttpStatusCode.Accepted, reserved.StatusCode);
        using var accepted = JsonDocument.Parse(await reserved.Content.ReadAsStringAsync());
        Assert.Equal(ChannelHostStatus.PendingAtAgent, accepted.RootElement.GetProperty("status").GetString());
        var requestId = accepted.RootElement.GetProperty("requestId").GetString()!;
        var pendingPath = Path.Combine(host.Root, "collections", "host_pending", requestId + ".json");
        Assert.True(File.Exists(pendingPath));
        Assert.DoesNotContain("Rossi", host.DiskText());
        Assert.DoesNotContain("ada@example.test", host.DiskText());
        Assert.DoesNotContain("555-0100", host.DiskText());
        Assert.DoesNotContain("Late arrival", host.DiskText());

        var pending = JsonSerializer.Deserialize<HostPendingRecord>(await File.ReadAllTextAsync(pendingPath), ChannelHostJson.Options)!;
        var opened = ChannelHostCrypto.Decrypt<ChannelHostRequestPayload>(host.HotelKey.PrivateKeyPem, pending.Encrypted);
        Assert.Equal("Rossi", opened.LastName);
        Assert.Equal("Late arrival", opened.Notes);

        await host.PublishRatesAsync(hotel.Token, "stand-in", needsApproval: false);
        var instant = await client.PostAsJsonAsync("/api/widget/requests", Request("booking", "WG-BK"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, instant.StatusCode);
        Assert.Contains("hotel_offline", await instant.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Web_form_token_is_rate_limited_and_revoked_tokens_are_refused()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd");
        var departure = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(4).ToString("yyyy-MM-dd");

        using var client = host.Client(web.Token);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/widget/quotes?arrival={arrival}&departure={departure}&guests=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/widget/quotes?arrival={arrival}&departure={departure}&guests=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/widget/quotes?arrival={arrival}&departure={departure}&guests=1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.GetAsync($"/api/widget/quotes?arrival={arrival}&departure={departure}&guests=1")).StatusCode);

        var revoked = await host.Admin.PostAsync("/api/host/admin/tokens/" + web.Record.Id + "/revoke", null);
        Assert.True(revoked.IsSuccessStatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/widget/quotes?arrival={arrival}&departure={departure}&guests=1")).StatusCode);
        var posted = await client.PostAsJsonAsync("/api/widget/requests", Request("reservation", "WG-REV"));
        Assert.Equal(HttpStatusCode.Unauthorized, posted.StatusCode);
    }

    private static object Request(string type, string reference) => new
    {
        requestType = type,
        bookingReference = reference,
        arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd"),
        departure = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(4).ToString("yyyy-MM-dd"),
        lastName = "Rossi",
        firstName = "Ada",
        email = "ada@example.test",
        phone = "555-0100",
        notes = "Late arrival",
        guests = 2,
        offerId = "offer-1",
        roomTypeId = "type-1"
    };
}
