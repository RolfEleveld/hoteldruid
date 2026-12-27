using System.Net;
using System.Net.Http.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostBookingReportTests
{
    [Fact]
    public async Task Hotel_socket_no_show_is_reported_only_after_booking_accepts()
    {
        await using var booking = await MockBooking.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var processed = new TaskCompletionSource<ChannelHostBookingReportResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var hotelLoop = Task.Run(async () =>
        {
            while (socket.State == System.Net.WebSockets.WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var envelope = await HostSocket.ReceiveAsync(socket, stop.Token);
                if (envelope.Type != ChannelHostEvents.BookingReportProcessed)
                    continue;
                processed.TrySetResult(ChannelHostJson.Payload<ChannelHostBookingReportResult>(envelope)!);
            }
        }, stop.Token);

        await HostSocket.SendAsync(socket, ChannelHostEvents.BookingReportRequested, new ChannelHostBookingReport
        {
            Id = "stay-1",
            ChannelId = "stand-in",
            BookingReference = "381239012",
            RoomReservationId = "room-a",
            Kind = ChannelLimits.ReportNoShow
        }, stop.Token);

        var result = await processed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(ChannelLimits.ReportSent, result.Status);
        Assert.Single(booking.ReportRequests);
        Assert.Contains("is_no_show", booking.ReportRequests[0].Body);
        Assert.Contains("room-a", booking.ReportRequests[0].Body);
        Assert.DoesNotContain("4111111111111111", host.DiskText());
        stop.Cancel();
        try { await hotelLoop; } catch (OperationCanceledException) { } catch (System.Net.WebSockets.WebSocketException) { }
    }

    [Fact]
    public async Task Dry_run_no_show_builds_xml_and_does_not_post()
    {
        await using var booking = await MockBooking.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var target = Target(booking.BaseUrl);
        target.DryRun = true;
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", target);

        var posted = await host.Admin.PostAsJsonAsync("/api/host/admin/booking/hotel/report", new ChannelHostBookingReport
        {
            Id = "stay-2",
            ChannelId = "stand-in",
            BookingReference = "381239012",
            Kind = ChannelLimits.ReportNoShow
        });
        var body = await posted.Content.ReadAsStringAsync();
        Assert.True(posted.IsSuccessStatusCode, body);
        Assert.Contains("is_no_show", body);
        Assert.Empty(booking.ReportRequests);
    }

    [Fact]
    public async Task Invalid_card_report_stays_off_while_payment_details_are_locked()
    {
        await using var booking = await MockBooking.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl, exchangePaymentDetails: true));

        var view = await host.Admin.GetFromJsonAsync<HostBookingView>("/api/host/admin/booking/hotel", ChannelHostJson.Options);
        Assert.False(view!.Target.ExchangePaymentDetails);
        Assert.True(view.Target.ExchangePaymentDetailsLocked);

        var posted = await host.Admin.PostAsJsonAsync("/api/host/admin/booking/hotel/report", new ChannelHostBookingReport
        {
            Id = "stay-3",
            ChannelId = "stand-in",
            BookingReference = "381239012",
            Kind = ChannelLimits.ReportInvalidCard
        });
        Assert.Equal(HttpStatusCode.Conflict, posted.StatusCode);
        Assert.Contains("payment-details-off", await posted.Content.ReadAsStringAsync());
        Assert.Empty(booking.ReportRequests);
    }

    [Fact]
    public async Task Failed_no_show_report_is_not_marked_sent()
    {
        await using var booking = await MockBooking.StartAsync();
        booking.Mode = MockBookingMode.XmlErrors;
        await using var host = await HostTestContext.StartAsync();
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        var posted = await host.Admin.PostAsJsonAsync("/api/host/admin/booking/hotel/report", new ChannelHostBookingReport
        {
            Id = "stay-4",
            ChannelId = "stand-in",
            BookingReference = "381239012",
            Kind = ChannelLimits.ReportNoShow
        });
        Assert.Equal(HttpStatusCode.BadGateway, posted.StatusCode);
        Assert.Single(booking.ReportRequests);

        var view = await host.Admin.GetFromJsonAsync<HostBookingView>("/api/host/admin/booking/hotel", ChannelHostJson.Options);
        Assert.Equal(ChannelLimits.ReportFailed, view!.State.LastReportStatus);
        Assert.False(string.IsNullOrWhiteSpace(view.State.LastReportError));
    }

    [Fact]
    public async Task Hotel_socket_receives_the_latest_booking_delivery_state()
    {
        await using var booking = await MockBooking.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        ChannelBookingDeliveryState? state = null;
        var hotelLoop = Task.Run(async () =>
        {
            while (socket.State == System.Net.WebSockets.WebSocketState.Open && !stop.IsCancellationRequested)
            {
                var envelope = await HostSocket.ReceiveAsync(socket, stop.Token);
                if (envelope.Type != ChannelHostEvents.BookingStatePublished)
                    continue;
                var published = ChannelHostJson.Payload<ChannelBookingDeliveryState>(envelope);
                if (published is null || !string.Equals(published.LastReportStatus, ChannelLimits.ReportSent, StringComparison.OrdinalIgnoreCase))
                    continue;
                state = published;
                break;
            }
        }, stop.Token);

        await host.Admin.PostAsJsonAsync("/api/host/admin/booking/hotel/report", new ChannelHostBookingReport
        {
            Id = "stay-5",
            ChannelId = "stand-in",
            BookingReference = "381239012",
            Kind = ChannelLimits.ReportNoShow
        });

        await hotelLoop.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.NotNull(state);
        Assert.Equal("stand-in", state!.ChannelId);
        Assert.Equal(ChannelLimits.ReportSent, state.LastReportStatus);
        stop.Cancel();
    }

    private static HostBookingTarget Target(string baseUrl, bool exchangePaymentDetails = false) => new()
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
        Enabled = true,
        ExchangePaymentDetails = exchangePaymentDetails
    };
}
