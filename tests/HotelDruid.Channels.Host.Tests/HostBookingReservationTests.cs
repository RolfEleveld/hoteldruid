using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostBookingReservationTests
{
    [Fact]
    public async Task Online_poll_forwards_to_the_hotel_and_acks_only_after_action()
    {
        await using var booking = await MockBooking.StartAsync();
        booking.ReservationXml = LiveReservationXml("Commit", "OTA_HotelResNotifRQ", "HotelReservation");
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var seen = new TaskCompletionSource<ChannelHostRequestPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hotelLoop = Task.Run(async () =>
        {
            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var envelope = await HostSocket.ReceiveAsync(socket, stop.Token);
                if (envelope.Type != ChannelHostEvents.ReservationRequested)
                    continue;
                var payload = ChannelHostJson.Payload<ChannelHostRequestPayload>(envelope)!;
                seen.TrySetResult(payload);
                await HostSocket.SendAsync(socket, ChannelHostEvents.ReservationProcessed, new ChannelHostActionResult
                {
                    RequestId = payload.RequestId,
                    Status = ChannelHostStatus.IncomingWaitingApproval,
                    ConfirmationCode = "ABC-DEF",
                    BookingReference = payload.BookingReference,
                    Arrival = payload.Arrival,
                    Departure = payload.Departure
                }, stop.Token);
            }
        }, stop.Token);

        var polled = host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        var payload = await seen.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Rossi", payload.LastName);
        Assert.Equal("381239012", payload.BookingReference);
        Assert.Equal("offer-1", payload.OfferId);
        Assert.Equal(ChannelLimits.EventNew, payload.Event);
        var response = await polled;
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.NotEmpty(booking.AckRequests);
        Assert.DoesNotContain("Rossi", host.DiskText());
        Assert.DoesNotContain("ada@example.test", host.DiskText());
        stop.Cancel();
        try { await hotelLoop; } catch (OperationCanceledException) { } catch (WebSocketException) { }
    }

    [Fact]
    public async Task Online_poll_does_not_ack_when_the_hotel_does_not_act()
    {
        await using var booking = await MockBooking.StartAsync();
        booking.ReservationXml = LiveReservationXml("Commit", "OTA_HotelResNotifRQ", "HotelReservation");
        await using var host = await HostTestContext.StartAsync(settings => settings["HostOnlineWait"] = "1");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        var polled = await host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        Assert.True(polled.IsSuccessStatusCode, await polled.Content.ReadAsStringAsync());
        Assert.Empty(booking.AckRequests);
        _ = socket;
    }

    [Fact]
    public async Task Offline_reservation_is_encrypted_then_acked()
    {
        await using var booking = await MockBooking.StartAsync();
        booking.ReservationXml = LiveReservationXml("Commit", "OTA_HotelResNotifRQ", "HotelReservation");
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        var polled = await host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        Assert.True(polled.IsSuccessStatusCode, await polled.Content.ReadAsStringAsync());
        Assert.NotEmpty(booking.AckRequests);
        var pending = Directory.GetFiles(Path.Combine(host.Root, "collections", "host_pending"), "*.json");
        Assert.Single(pending);
        var pendingJson = await File.ReadAllTextAsync(pending[0]);
        Assert.DoesNotContain("Rossi", pendingJson);
        Assert.DoesNotContain("ada@example.test", host.DiskText());
        var record = JsonSerializer.Deserialize<HostPendingRecord>(pendingJson, ChannelHostJson.Options)!;
        var opened = ChannelHostCrypto.Decrypt<ChannelHostRequestPayload>(host.HotelKey.PrivateKeyPem, record.Encrypted);
        Assert.Equal("Rossi", opened.LastName);
        Assert.Equal("381239012", opened.BookingReference);
    }

    [Fact]
    public async Task Offline_instant_booking_is_not_acked()
    {
        await using var booking = await MockBooking.StartAsync();
        booking.ReservationXml = LiveReservationXml("Commit", "OTA_HotelResNotifRQ", "HotelReservation");
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in", needsApproval: false);
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        var polled = await host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        Assert.True(polled.IsSuccessStatusCode, await polled.Content.ReadAsStringAsync());
        Assert.Empty(booking.AckRequests);
        Assert.False(Directory.Exists(Path.Combine(host.Root, "collections", "host_pending"))
            && Directory.GetFiles(Path.Combine(host.Root, "collections", "host_pending"), "*.json").Length > 0);
    }

    [Fact]
    public async Task Modification_and_cancellation_are_handed_off_and_duplicates_are_skipped()
    {
        await using var booking = await MockBooking.StartAsync();
        booking.ModifyXml = LiveReservationXml("Modify", "OTA_HotelResModifyNotifRQ", "HotelResModify");
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        var first = await host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        Assert.True(first.IsSuccessStatusCode, await first.Content.ReadAsStringAsync());
        Assert.Single(booking.AckRequests);

        var second = await host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        Assert.True(second.IsSuccessStatusCode, await second.Content.ReadAsStringAsync());
        Assert.Single(booking.AckRequests);

        booking.ModifyXml = LiveReservationXml("Cancel", "OTA_HotelResModifyNotifRQ", "HotelResModify");
        var cancelled = await host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        Assert.True(cancelled.IsSuccessStatusCode, await cancelled.Content.ReadAsStringAsync());
        Assert.Equal(2, booking.AckRequests.Count);
        Assert.DoesNotContain("Rossi", host.DiskText());
    }

    [Fact]
    public async Task Online_modification_is_forwarded_with_the_modified_event()
    {
        await using var booking = await MockBooking.StartAsync();
        booking.ModifyXml = LiveReservationXml("Modify", "OTA_HotelResModifyNotifRQ", "HotelResModify");
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var seen = new TaskCompletionSource<ChannelHostRequestPayload>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hotelLoop = Task.Run(async () =>
        {
            while (socket.State == WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var envelope = await HostSocket.ReceiveAsync(socket, stop.Token);
                if (envelope.Type != ChannelHostEvents.ReservationRequested)
                    continue;
                var payload = ChannelHostJson.Payload<ChannelHostRequestPayload>(envelope)!;
                seen.TrySetResult(payload);
                await HostSocket.SendAsync(socket, ChannelHostEvents.ReservationProcessed, new ChannelHostActionResult
                {
                    RequestId = payload.RequestId,
                    Status = ChannelHostStatus.IncomingWaitingApproval,
                    ConfirmationCode = "ABC-DEF",
                    BookingReference = payload.BookingReference,
                    Arrival = payload.Arrival,
                    Departure = payload.Departure
                }, stop.Token);
            }
        }, stop.Token);

        var polled = host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        var payload = await seen.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ChannelLimits.EventModified, payload.Event);
        Assert.Equal("381239012", payload.BookingReference);
        Assert.Equal(ChannelLimits.KindReservation, payload.RequestType);
        var response = await polled;
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.NotEmpty(booking.AckRequests);
        stop.Cancel();
        try { await hotelLoop; } catch (OperationCanceledException) { } catch (WebSocketException) { }
    }

    [Fact]
    public async Task Dry_run_poll_does_not_call_booking()
    {
        await using var booking = await MockBooking.StartAsync();
        booking.ReservationXml = LiveReservationXml("Commit", "OTA_HotelResNotifRQ", "HotelReservation");
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        var target = Target(booking.BaseUrl);
        target.DryRun = true;
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", target);

        var polled = await host.Admin.PostAsync("/api/host/admin/booking/hotel/poll", null);
        Assert.True(polled.IsSuccessStatusCode, await polled.Content.ReadAsStringAsync());
        Assert.Empty(booking.Requests);
        _ = hotel;
    }

    private static HostBookingTarget Target(string baseUrl) => new()
    {
        ChannelId = "stand-in",
        BookingHotelId = "bdc-hotel-1",
        Username = "machine-account",
        BaseUrl = baseUrl,
        SecureBaseUrl = baseUrl,
        CurrencyCode = "EUR",
        HorizonDays = 370,
        RoomTypeMap = new Dictionary<string, string> { ["type-1"] = "room-101" },
        RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "rate-202" },
        Enabled = true
    };

    private static string LiveReservationXml(string status, string root, string reservationElement)
    {
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var departure = arrival.AddDays(3);
        return HostBookingXmlTests.ReservationXml(status, root, reservationElement)
            .Replace("2026-07-01", arrival.ToString("yyyy-MM-dd"))
            .Replace("2026-07-04", departure.ToString("yyyy-MM-dd"));
    }
}
