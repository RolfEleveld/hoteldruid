using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace HotelDruid.Channels.Host.Tests;

public class HostAirbnbParityTests
{
    [Fact]
    public async Task Hotel_socket_publishes_airbnb_mapping_to_the_hosted_target()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await HostSocket.SendAsync(socket, ChannelHostEvents.AirbnbMappingPublished, new ChannelAirbnbMapping
        {
            HotelId = "hotel",
            ChannelId = "airbnb",
            ListingId = "list-1",
            ClientId = "desk-override",
            RoomTypeMap = new Dictionary<string, string> { ["type-1"] = "list-room-1" },
            RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "rate-a1" },
            Enabled = false,
            DryRun = true
        }, stop.Token);

        HostAirbnbView? view = null;
        for (var i = 0; i < 40 && view is null; i++)
        {
            var response = await host.Admin.GetAsync("/api/host/admin/airbnb/hotel");
            if (response.IsSuccessStatusCode)
                view = await response.Content.ReadFromJsonAsync<HostAirbnbView>(ChannelHostJson.Options);
            else
                await Task.Delay(50);
        }

        Assert.NotNull(view);
        Assert.Equal("airbnb", view!.Target.ChannelId);
        Assert.Equal("list-1", view.Target.ListingId);
        Assert.Equal("list-room-1", view.Target.RoomTypeMap["type-1"]);
        Assert.Equal("rate-a1", view.Target.RatePlanMap["offer-1"]);
        Assert.True(view.Target.DryRun);
        Assert.True(view.CredentialsConfigured);
        Assert.DoesNotContain("airbnb-secret", host.DiskText());
        _ = socket;
    }

    [Fact]
    public async Task Admin_can_preview_airbnb_calendar_without_posting()
    {
        await using var airbnb = await MockAirbnb.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "airbnb", nights: 370);
        await host.PublishRatesAsync(hotel.Token, "airbnb", nights: 370);
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/airbnb/hotel", Target(airbnb.BaseUrl, dryRun: true));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var preview = await host.Admin.GetFromJsonAsync<HostAirbnbPreview>("/api/host/admin/airbnb/hotel/preview", ChannelHostJson.Options);
        Assert.NotEmpty(preview!.Calendar.Days);
        Assert.False(string.IsNullOrWhiteSpace(preview.Hash));
        Assert.Empty(airbnb.Requests);
        Assert.DoesNotContain("airbnb-secret", host.DiskText());
    }

    [Fact]
    public async Task Dry_run_poll_does_not_call_airbnb()
    {
        await using var airbnb = await MockAirbnb.StartAsync();
        airbnb.ReservationJson = ReservationJson();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/airbnb/hotel", Target(airbnb.BaseUrl, dryRun: true));

        var polled = await host.Admin.PostAsync("/api/host/admin/airbnb/hotel/poll", null);
        Assert.True(polled.IsSuccessStatusCode, await polled.Content.ReadAsStringAsync());
        Assert.Empty(airbnb.Requests);
        _ = hotel;
    }

    [Fact]
    public async Task Online_poll_forwards_to_the_hotel_and_acks_only_after_action()
    {
        await using var airbnb = await MockAirbnb.StartAsync();
        airbnb.ReservationJson = ReservationJson();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/airbnb/hotel", Target(airbnb.BaseUrl, dryRun: false));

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
                    ConfirmationCode = "HM-ABC",
                    BookingReference = payload.BookingReference,
                    Arrival = payload.Arrival,
                    Departure = payload.Departure
                }, stop.Token);
            }
        }, stop.Token);

        var polled = host.Admin.PostAsync("/api/host/admin/airbnb/hotel/poll", null);
        var payload = await seen.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Rossi", payload.LastName);
        Assert.Equal("HM1001", payload.BookingReference);
        Assert.Equal("type-1", payload.RoomTypeId);
        Assert.Equal("offer-1", payload.OfferId);
        Assert.Equal(ChannelLimits.EventNew, payload.Event);
        var response = await polled;
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.NotEmpty(airbnb.AckRequests);
        Assert.DoesNotContain("Rossi", host.DiskText());
        Assert.DoesNotContain("ada@example.test", host.DiskText());
        Assert.DoesNotContain("airbnb-secret", host.DiskText());
        stop.Cancel();
        try { await hotelLoop; } catch (OperationCanceledException) { } catch (WebSocketException) { }
    }

    private static HostAirbnbTarget Target(string baseUrl, bool dryRun) => new()
    {
        ChannelId = "airbnb",
        ListingId = "list-1",
        ClientId = "airbnb-client",
        BaseUrl = baseUrl,
        CurrencyCode = "EUR",
        HorizonDays = 370,
        RoomTypeMap = new Dictionary<string, string> { ["type-1"] = "list-room-1" },
        RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "rate-a1" },
        Enabled = true,
        DryRun = dryRun
    };

    private static string ReservationJson()
    {
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var departure = arrival.AddDays(3);
        return $$"""
            {"reservations":[{"confirmation_code":"HM1001","status":"accept","start_date":"{{arrival:yyyy-MM-dd}}","end_date":"{{departure:yyyy-MM-dd}}","guest_count":2,"listing_id":"list-room-1","rate_plan_id":"rate-a1","guest_first_name":"Ada","guest_last_name":"Rossi","guest_email":"ada@example.test"}]}
            """;
    }
}

internal sealed class MockAirbnb : IAsyncDisposable
{
    private readonly WebApplication _app;
    public string BaseUrl { get; }
    public string ReservationJson { get; set; } = "{\"reservations\":[]}";
    public List<string> Requests { get; } = [];
    public List<string> AckRequests { get; } = [];

    private MockAirbnb(WebApplication app, string baseUrl)
    {
        _app = app;
        BaseUrl = baseUrl;
    }

    public static async Task<MockAirbnb> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        MockAirbnb? mock = null;
        app.MapGet("/v2/reservations", (HttpContext context) =>
        {
            mock!.Requests.Add(context.Request.Path + context.Request.QueryString);
            return Results.Content(mock.ReservationJson, "application/json; charset=utf-8");
        });
        app.MapPost("/v2/reservations/{code}/confirm", async (HttpContext context, string code) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            mock!.Requests.Add(context.Request.Path + " " + body);
            mock.AckRequests.Add(code);
            return Results.Content("{\"ok\":true}", "application/json; charset=utf-8");
        });
        app.MapPost("/v2/calendar", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            mock!.Requests.Add(await reader.ReadToEndAsync());
            return Results.Content("{\"ok\":true}", "application/json; charset=utf-8");
        });
        await app.StartAsync();
        var url = app.Urls.First().TrimEnd('/');
        mock = new MockAirbnb(app, url);
        return mock;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
