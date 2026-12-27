using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace HotelDruid.Channels.Host.Tests;

public class HostBookingPushTests
{
    [Fact]
    public async Task Admin_can_configure_read_preview_and_delete_a_booking_target()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", nights: 370);
        await host.PublishRatesAsync(hotel.Token, "stand-in", nights: 370);
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target("https://supply-xml.booking.com"));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var view = await host.Admin.GetFromJsonAsync<HostBookingView>("/api/host/admin/booking/hotel", ChannelHostJson.Options);
        Assert.Equal("stand-in", view!.Target.ChannelId);
        Assert.Equal("bdc-hotel-1", view.Target.BookingHotelId);
        Assert.True(view.CredentialsConfigured);
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "host_booking", "hotel.json")));
        Assert.DoesNotContain("machine-secret", host.DiskText());

        var preview = await host.Admin.GetFromJsonAsync<HostBookingPreview>("/api/host/admin/booking/hotel/preview", ChannelHostJson.Options);
        Assert.NotEmpty(preview!.Messages);
        Assert.Contains(preview.Messages, row => row.Xml.Contains("OTA_HotelInvCountNotifRQ"));

        var deleted = await host.Admin.DeleteAsync("/api/host/admin/booking/hotel");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var missing = await host.Admin.GetAsync("/api/host/admin/booking/hotel");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Hotel_socket_publishes_booking_mapping_to_the_hosted_target()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await HostSocket.SendAsync(socket, ChannelHostEvents.BookingMappingPublished, new ChannelBookingMapping
        {
            HotelId = "hotel",
            ChannelId = "stand-in",
            BookingHotelId = "bdc-hotel-1",
            CurrencyCode = "EUR",
            RoomTypeMap = new Dictionary<string, string> { ["type-1"] = "room-101" },
            RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "rate-202" },
            Enabled = false,
            DryRun = true
        }, stop.Token);

        HostBookingView? view = null;
        for (var i = 0; i < 40 && view is null; i++)
        {
            var response = await host.Admin.GetAsync("/api/host/admin/booking/hotel");
            if (response.IsSuccessStatusCode)
                view = await response.Content.ReadFromJsonAsync<HostBookingView>(ChannelHostJson.Options);
            else
                await Task.Delay(50);
        }

        Assert.NotNull(view);
        Assert.Equal("stand-in", view!.Target.ChannelId);
        Assert.Equal("bdc-hotel-1", view.Target.BookingHotelId);
        Assert.Equal("room-101", view.Target.RoomTypeMap["type-1"]);
        Assert.Equal("rate-202", view.Target.RatePlanMap["offer-1"]);
        Assert.True(view.Target.DryRun);
        _ = socket;
    }

    [Fact]
    public async Task Changed_snapshot_pushes_and_identical_payload_is_skipped()
    {
        await using var booking = await MockBooking.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await HostSocket.SendAsync(socket, ChannelHostEvents.AvailabilityPublished, AvailabilityPublish(2), stop.Token);
        await HostSocket.SendAsync(socket, ChannelHostEvents.RatesPublished, RatesPublish(100), stop.Token);
        await booking.WaitForAriAsync(3, stop.Token);
        var first = booking.AriRequests.Count;
        Assert.True(first >= 3, "expected inventory, rates, and availability posts");
        Assert.All(booking.AriRequests, row => Assert.Equal("application/xml; charset=utf-8", row.ContentType));
        Assert.All(booking.AriRequests, row => Assert.StartsWith("Basic ", row.Authorization));

        var state = await WaitForPushedHashAsync(host, stop.Token);
        Assert.False(string.IsNullOrWhiteSpace(state.LastPushedHash));
        Assert.NotNull(state.LastSuccessUtc);

        await HostSocket.SendAsync(socket, ChannelHostEvents.AvailabilityPublished, AvailabilityPublish(2), stop.Token);
        await HostSocket.SendAsync(socket, ChannelHostEvents.RatesPublished, RatesPublish(100), stop.Token);
        await Task.Delay(400, stop.Token);
        Assert.Equal(first, booking.AriRequests.Count);

        await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        await Task.Delay(200, stop.Token);
        Assert.True(booking.AriRequests.Count > first);

        await HostSocket.SendAsync(socket, ChannelHostEvents.AvailabilityPublished, AvailabilityPublish(1), stop.Token);
        await booking.WaitForAriAsync(booking.AriRequests.Count + 1, stop.Token);
        var changed = await WaitForPushedHashAsync(host, stop.Token, state.LastPushedHash);
        Assert.NotEqual(state.LastPushedHash, changed.LastPushedHash);
    }

    [Fact]
    public async Task Delivery_state_advances_only_after_clean_booking_acceptance()
    {
        await using var booking = await MockBooking.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", nights: 370);
        await host.PublishRatesAsync(hotel.Token, "stand-in", nights: 370);
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        booking.Mode = MockBookingMode.XmlErrors;
        var failed = await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        var afterError = await ReadStateAsync(host);
        Assert.True(string.IsNullOrWhiteSpace(afterError.LastPushedHash));
        Assert.False(string.IsNullOrWhiteSpace(afterError.LastError));
        Assert.Null(afterError.LastSuccessUtc);

        booking.Mode = MockBookingMode.Fault;
        var fault = await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        Assert.Equal(HttpStatusCode.BadGateway, fault.StatusCode);
        Assert.True(string.IsNullOrWhiteSpace((await ReadStateAsync(host)).LastPushedHash));
        Assert.Null((await ReadStateAsync(host)).LastSuccessUtc);

        booking.Mode = MockBookingMode.Http500;
        var boom = await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        Assert.Equal(HttpStatusCode.BadGateway, boom.StatusCode);
        Assert.True(string.IsNullOrWhiteSpace((await ReadStateAsync(host)).LastPushedHash));

        booking.Mode = MockBookingMode.Success;
        var ok = await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        Assert.True(ok.IsSuccessStatusCode, await ok.Content.ReadAsStringAsync());
        var accepted = await ReadStateAsync(host);
        Assert.False(string.IsNullOrWhiteSpace(accepted.LastPushedHash));
        Assert.NotNull(accepted.LastSuccessUtc);
        Assert.True(string.IsNullOrWhiteSpace(accepted.LastError));
    }

    [Fact]
    public async Task Dry_run_builds_xml_and_does_not_post()
    {
        await using var booking = await MockBooking.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", nights: 370);
        await host.PublishRatesAsync(hotel.Token, "stand-in", nights: 370);
        var target = Target(booking.BaseUrl);
        target.DryRun = true;
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", target);

        var pushed = await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        var body = await pushed.Content.ReadAsStringAsync();
        Assert.True(pushed.IsSuccessStatusCode, body);
        Assert.Contains("\"dryRun\":true", body.Replace(" ", ""));
        Assert.Empty(booking.AriRequests);
        var state = await ReadStateAsync(host);
        Assert.True(state.LastDryRun);
        Assert.True(string.IsNullOrWhiteSpace(state.LastPushedHash));
        Assert.Null(state.LastSuccessUtc);
    }

    [Fact]
    public async Task Missing_or_expired_snapshots_are_refused_and_never_pushed()
    {
        await using var booking = await MockBooking.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", Target(booking.BaseUrl));

        var missing = await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Empty(booking.AriRequests);

        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        var shortHorizon = await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        Assert.Equal(HttpStatusCode.Conflict, shortHorizon.StatusCode);
        Assert.Contains("horizon-short", await shortHorizon.Content.ReadAsStringAsync());
        Assert.Empty(booking.AriRequests);

        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", nights: 370);
        await host.PublishRatesAsync(hotel.Token, "stand-in", nights: 370);
        var pushed = booking.AriRequests.Count;
        var hash = (await ReadStateAsync(host)).LastPushedHash;
        await ExpireCacheAsync(host, "host_availability", "stand-in");
        await ExpireCacheAsync(host, "host_rates", "stand-in");
        var expired = await host.Admin.PostAsync("/api/host/admin/booking/hotel/push", null);
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal(pushed, booking.AriRequests.Count);
        Assert.Equal(hash, (await ReadStateAsync(host)).LastPushedHash);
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

    private static async Task<HostBookingState> ReadStateAsync(HostTestContext host)
    {
        var view = await host.Admin.GetFromJsonAsync<HostBookingView>("/api/host/admin/booking/hotel", ChannelHostJson.Options);
        return view!.State;
    }

    private static async Task<HostBookingState> WaitForPushedHashAsync(
        HostTestContext host,
        CancellationToken cancellationToken,
        string? previousHash = null)
    {
        HostBookingState state = new();
        for (var i = 0; i < 40; i++)
        {
            state = await ReadStateAsync(host);
            if (!string.IsNullOrWhiteSpace(state.LastPushedHash)
                && (previousHash is null || !string.Equals(state.LastPushedHash, previousHash, StringComparison.OrdinalIgnoreCase)))
                return state;
            await Task.Delay(50, cancellationToken);
        }

        return state;
    }

    private static ChannelHostAvailabilityPublish AvailabilityPublish(int published)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var snapshot = new ChannelAvailabilitySnapshot
        {
            ChannelId = "stand-in",
            From = today.ToString("yyyy-MM-dd"),
            To = today.AddDays(370).ToString("yyyy-MM-dd"),
            ComputedAt = DateTimeOffset.UtcNow,
            Sets =
            [
                new ChannelSetAvailability
                {
                    SetId = "set-1",
                    ChannelId = "stand-in",
                    Offers =
                    [
                        new ChannelOfferAvailability
                        {
                            OfferId = "offer-1",
                            OfferName = "Garden Double",
                            RoomTypeId = "type-1",
                            TariffId = "rack",
                            Nights = Enumerable.Range(0, 370).Select(offset => new ChannelNightAvailability
                            {
                                Date = today.AddDays(offset).ToString("yyyy-MM-dd"),
                                FreeRooms = published,
                                Published = published
                            }).ToList()
                        }
                    ]
                }
            ]
        };
        snapshot.Hash = ChannelSnapshotHash.Availability(snapshot);
        snapshot.Version = published;
        return new ChannelHostAvailabilityPublish
        {
            ChannelId = "stand-in",
            From = snapshot.From,
            To = snapshot.To,
            Hash = snapshot.Hash,
            Version = snapshot.Version,
            Snapshot = snapshot
        };
    }

    private static ChannelHostRatesPublish RatesPublish(double price)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var publish = new ChannelHostRatesPublish
        {
            ChannelId = "stand-in",
            Version = 1,
            Currency = "EUR",
            NeedsApproval = true,
            Offers = [new ChannelOffer { Id = "offer-1", Name = "Garden Double", RoomTypeId = "type-1", TariffId = "rack", Enabled = true }],
            RoomTypes = [new ChannelRoomType { Id = "type-1", Name = "Double", MaxGuests = 3, Enabled = true }],
            OfferRates =
            [
                new ChannelOfferRate
                {
                    OfferId = "offer-1",
                    OfferName = "Garden Double",
                    RoomTypeId = "type-1",
                    TariffId = "rack",
                    PricePerNight = price,
                    PricePerPerson = 10,
                    Nights = Enumerable.Range(0, 370).Select(offset => new ChannelNightRate
                    {
                        Date = today.AddDays(offset).ToString("yyyy-MM-dd"),
                        Price = price
                    }).ToList()
                }
            ]
        };
        publish.Hash = ChannelSnapshotHash.Rates(publish.ChannelId, publish.Offers, publish.RatePlans, publish.Currency, publish.NeedsApproval, publish.RoomTypes, publish.OfferRates);
        return publish;
    }

    private static async Task ExpireCacheAsync(HostTestContext host, string collection, string id)
    {
        var path = Path.Combine(host.Root, "collections", collection, id + ".json");
        var json = await File.ReadAllTextAsync(path);
        using var doc = JsonDocument.Parse(json);
        var rewritten = json.Replace(doc.RootElement.GetProperty("expiresAtUtc").GetString()!, DateTimeOffset.UtcNow.AddHours(-1).ToString("O"));
        await File.WriteAllTextAsync(path, rewritten);
    }
}

internal enum MockBookingMode
{
    Success,
    XmlErrors,
    Fault,
    Http500
}

internal sealed class MockBooking : IAsyncDisposable
{
    private readonly WebApplication _app;
    public string BaseUrl { get; }
    public List<MockBookingRequest> Requests { get; } = [];
    public List<MockBookingRequest> AriRequests => Requests.Where(row => row.Path.Contains("InvCount") || row.Path.Contains("RateAmount") || row.Path.Contains("AvailNotif")).ToList();
    public List<MockBookingRequest> AckRequests => Requests.Where(row => row.Body.Contains("OTA_HotelResNotifRS") || row.Body.Contains("OTA_HotelResModifyNotifRS")).ToList();
    public List<MockBookingRequest> ReportRequests => Requests.Where(row => row.Path.Contains("reporting")).ToList();
    public MockBookingMode Mode { get; set; } = MockBookingMode.Success;
    public string ReservationXml { get; set; } = "";
    public string ModifyXml { get; set; } = "";
    public bool FailHandoffAcks { get; set; }

    private MockBooking(WebApplication app, string baseUrl)
    {
        _app = app;
        BaseUrl = baseUrl;
    }

    public static async Task<MockBooking> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        MockBooking? mock = null;
        app.MapPost("/hotels/xml/reporting", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            mock!.Requests.Add(new MockBookingRequest(context.Request.Path, context.Request.ContentType ?? "", context.Request.Headers.Authorization.ToString(), body));
            if (mock.Mode == MockBookingMode.Http500)
                return Results.Text("<fail/>", "application/xml", statusCode: 500);
            if (mock.Mode == MockBookingMode.XmlErrors)
                return Results.Content("<reporting><Errors><Error>rejected</Error></Errors></reporting>", "application/xml; charset=utf-8");
            if (mock.Mode == MockBookingMode.Fault)
                return Results.Content("<fault><faultstring>denied</faultstring></fault>", "application/xml; charset=utf-8");
            return Results.Content("<reporting><status>enqueued</status></reporting>", "application/xml; charset=utf-8");
        });
        app.MapPost("/hotels/ota/{**path}", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            mock!.Requests.Add(new MockBookingRequest(context.Request.Path, context.Request.ContentType ?? "", context.Request.Headers.Authorization.ToString(), body));
            if (mock.Mode == MockBookingMode.Http500)
                return Results.Text("<fail/>", "application/xml", statusCode: 500);
            if (mock.Mode == MockBookingMode.XmlErrors)
                return Results.Content("<OTA_HotelInvCountNotifRS><Errors><Error>rejected</Error></Errors></OTA_HotelInvCountNotifRS>", "application/xml; charset=utf-8");
            if (mock.Mode == MockBookingMode.Fault)
                return Results.Content("<fault><faultstring>denied</faultstring></fault>", "application/xml; charset=utf-8");

            if (body.Contains("OTA_HotelResNotifRS") || body.Contains("OTA_HotelResModifyNotifRS"))
                return Results.Content("<OTA_HotelResNotifRS><Success/></OTA_HotelResNotifRS>", "application/xml; charset=utf-8");
            if (body.Contains("OTA_HotelResModifyNotifRQ"))
                return Results.Content(string.IsNullOrWhiteSpace(mock.ModifyXml) ? "<OTA_HotelResModifyNotifRQ><HotelResModifies/></OTA_HotelResModifyNotifRQ>" : mock.ModifyXml, "application/xml; charset=utf-8");
            if (body.Contains("OTA_HotelResNotifRQ"))
                return Results.Content(string.IsNullOrWhiteSpace(mock.ReservationXml) ? "<OTA_HotelResNotifRQ><HotelReservations/></OTA_HotelResNotifRQ>" : mock.ReservationXml, "application/xml; charset=utf-8");
            return Results.Content("<OTA_HotelInvCountNotifRS><Success/></OTA_HotelInvCountNotifRS>", "application/xml; charset=utf-8");
        });
        await app.StartAsync();
        var url = app.Urls.First().TrimEnd('/');
        mock = new MockBooking(app, url);
        return mock;
    }

    public async Task WaitForAriAsync(int count, CancellationToken cancellationToken)
    {
        while (AriRequests.Count < count && !cancellationToken.IsCancellationRequested)
            await Task.Delay(50, cancellationToken);
        Assert.True(AriRequests.Count >= count, "Booking.com mock received " + AriRequests.Count + " ARI posts");
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

internal sealed record MockBookingRequest(string Path, string ContentType, string Authorization, string Body);
