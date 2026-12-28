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

public class HostGoogleAriPushTests
{
    [Fact]
    public async Task Hotel_socket_publishes_google_mapping_to_the_hosted_target()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await HostSocket.SendAsync(socket, ChannelHostEvents.GoogleMappingPublished, new ChannelGoogleMapping
        {
            HotelId = "hotel",
            ChannelId = "google",
            GoogleHotelId = "g-hotel-1",
            PartnerId = "partner-1",
            LandingPageBaseUrl = "https://channels.example/book?token=hdweb_test",
            PropertyName = "Villa Annunziata",
            Address = "Via Roma 1",
            City = "Positano",
            CountryCode = "IT",
            Latitude = 40.628,
            Longitude = 14.485,
            RoomTypeMap = new Dictionary<string, string> { ["type-1"] = "room-g1" },
            RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "rate-g1" },
            Enabled = false,
            DryRun = true
        }, stop.Token);

        HostGoogleAriView? view = null;
        for (var i = 0; i < 40 && view is null; i++)
        {
            var response = await host.Admin.GetAsync("/api/host/admin/google/hotel");
            if (response.IsSuccessStatusCode)
                view = await response.Content.ReadFromJsonAsync<HostGoogleAriView>(ChannelHostJson.Options);
            else
                await Task.Delay(50);
        }

        Assert.NotNull(view);
        Assert.Equal("google", view!.Target.ChannelId);
        Assert.Equal("g-hotel-1", view.Target.GoogleHotelId);
        Assert.Equal("room-g1", view.Target.RoomTypeMap["type-1"]);
        Assert.Equal("rate-g1", view.Target.RatePlanMap["offer-1"]);
        Assert.Equal("Villa Annunziata", view.Target.PropertyName);
        Assert.Equal(40.628, view.Target.Latitude);
        Assert.True(view.Target.DryRun);
        _ = socket;
    }

    [Fact]
    public async Task Admin_can_configure_read_and_delete_a_google_target()
    {
        await using var host = await HostTestContext.StartAsync();
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/google/hotel", Target("https://www.google.com"));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
        var view = await host.Admin.GetFromJsonAsync<HostGoogleAriView>("/api/host/admin/google/hotel", ChannelHostJson.Options);
        Assert.Equal("stand-in", view!.Target.ChannelId);
        Assert.Equal("g-hotel-1", view.Target.GoogleHotelId);
        Assert.True(File.Exists(Path.Combine(host.Root, "collections", "host_google_ari", "hotel.json")));

        var pages = await host.Admin.GetAsync("/api/host/google/landing-pages/hotel");
        Assert.Equal(HttpStatusCode.OK, pages.StatusCode);
        Assert.Contains("(CHECKINYEAR)-(CHECKINMONTH)-(CHECKINDAY)", await pages.Content.ReadAsStringAsync());

        var listings = await host.Admin.GetAsync("/api/host/admin/google/hotel/listings");
        Assert.Equal(HttpStatusCode.OK, listings.StatusCode);
        var listingXml = await listings.Content.ReadAsStringAsync();
        Assert.Contains("Villa Annunziata", listingXml);
        Assert.Contains("Positano", listingXml);

        var deleted = await host.Admin.DeleteAsync("/api/host/admin/google/hotel");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var missing = await host.Admin.GetAsync("/api/host/admin/google/hotel");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Admin_can_preview_google_ari_hotel_list_and_landing_pages()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", nights: 370);
        await host.PublishRatesAsync(hotel.Token, "stand-in", nights: 370);
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/google/hotel", Target("https://www.google.com"));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var preview = await host.Admin.GetFromJsonAsync<HostGoogleAriPreview>("/api/host/admin/google/hotel/preview", ChannelHostJson.Options);
        Assert.NotEmpty(preview!.Messages);
        Assert.Contains(preview.Messages, row => row.Xml.Contains("OTA_HotelInvCountNotifRQ"));
        Assert.Contains("Villa Annunziata", preview.HotelListXml);
        Assert.Contains("(CHECKINYEAR)-(CHECKINMONTH)-(CHECKINDAY)", preview.LandingPagesXml);
        Assert.False(string.IsNullOrWhiteSpace(preview.Hash));
    }

    [Fact]
    public async Task Changed_websocket_snapshot_pushes_and_identical_snapshot_is_skipped()
    {
        await using var google = await MockGoogle.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/google/hotel", Target(google.BaseUrl));

        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await HostSocket.SendAsync(socket, ChannelHostEvents.AvailabilityPublished, AvailabilityPublish(2), stop.Token);
        await HostSocket.SendAsync(socket, ChannelHostEvents.RatesPublished, RatesPublish(100), stop.Token);
        await google.WaitForAsync(4, stop.Token);
        var first = google.Requests.Count;
        Assert.True(first >= 4, "expected property, inventory, rates, and availability posts");
        Assert.All(google.Requests, row => Assert.Equal("application/xml; charset=utf-8", row.ContentType));

        var state = await WaitForPushedHashAsync(host, stop.Token);
        Assert.False(string.IsNullOrWhiteSpace(state.LastPushedHash));
        Assert.NotNull(state.LastSuccessUtc);

        await HostSocket.SendAsync(socket, ChannelHostEvents.AvailabilityPublished, AvailabilityPublish(2), stop.Token);
        await HostSocket.SendAsync(socket, ChannelHostEvents.RatesPublished, RatesPublish(100), stop.Token);
        await Task.Delay(400, stop.Token);
        Assert.Equal(first, google.Requests.Count);

        await HostSocket.SendAsync(socket, ChannelHostEvents.AvailabilityPublished, AvailabilityPublish(1), stop.Token);
        await google.WaitForAsync(first + 4, stop.Token);
        var changed = await WaitForPushedHashAsync(host, stop.Token, state.LastPushedHash);
        Assert.NotEqual(state.LastPushedHash, changed.LastPushedHash);
    }

    [Fact]
    public async Task Delivery_state_advances_only_after_clean_google_acceptance()
    {
        await using var google = await MockGoogle.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", published: 2, nights: 370);
        await host.PublishRatesAsync(hotel.Token, "stand-in", nights: 370);
        await host.Admin.PutAsJsonAsync("/api/host/admin/google/hotel", Target(google.BaseUrl));

        google.Mode = MockGoogleMode.XmlErrors;
        var failed = await host.Admin.PostAsync("/api/host/admin/google/hotel/push", null);
        Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
        var afterError = await ReadStateAsync(host);
        Assert.True(string.IsNullOrWhiteSpace(afterError.LastPushedHash));
        Assert.False(string.IsNullOrWhiteSpace(afterError.LastError));
        Assert.Null(afterError.LastSuccessUtc);

        google.Mode = MockGoogleMode.Http500;
        var boom = await host.Admin.PostAsync("/api/host/admin/google/hotel/push", null);
        Assert.Equal(HttpStatusCode.BadGateway, boom.StatusCode);
        var after500 = await ReadStateAsync(host);
        Assert.True(string.IsNullOrWhiteSpace(after500.LastPushedHash));

        google.Mode = MockGoogleMode.XmlIssues;
        var issues = await host.Admin.PostAsync("/api/host/admin/google/hotel/push", null);
        Assert.Equal(HttpStatusCode.BadGateway, issues.StatusCode);
        Assert.True(string.IsNullOrWhiteSpace((await ReadStateAsync(host)).LastPushedHash));

        google.Mode = MockGoogleMode.Success;
        var ok = await host.Admin.PostAsync("/api/host/admin/google/hotel/push", null);
        var body = await ok.Content.ReadAsStringAsync();
        Assert.True(ok.IsSuccessStatusCode, body);
        var accepted = await ReadStateAsync(host);
        Assert.False(string.IsNullOrWhiteSpace(accepted.LastPushedHash));
        Assert.NotNull(accepted.LastSuccessUtc);
        Assert.True(string.IsNullOrWhiteSpace(accepted.LastError));
    }

    [Fact]
    public async Task Missing_or_expired_snapshots_are_refused_and_never_pushed()
    {
        await using var google = await MockGoogle.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/google/hotel", Target(google.BaseUrl));

        var missing = await host.Admin.PostAsync("/api/host/admin/google/hotel/push", null);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Contains("missing", await missing.Content.ReadAsStringAsync());
        Assert.Empty(google.Requests);

        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        var shortHorizon = await host.Admin.PostAsync("/api/host/admin/google/hotel/push", null);
        Assert.Equal(HttpStatusCode.Conflict, shortHorizon.StatusCode);
        Assert.Contains("horizon-short", await shortHorizon.Content.ReadAsStringAsync());
        Assert.Empty(google.Requests);

        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", nights: 370);
        await host.PublishRatesAsync(hotel.Token, "stand-in", nights: 370);
        var pushed = google.Requests.Count;
        var hash = (await ReadStateAsync(host)).LastPushedHash;
        await ExpireCacheAsync(host, "host_availability", "stand-in");
        await ExpireCacheAsync(host, "host_rates", "stand-in");
        var expired = await host.Admin.PostAsync("/api/host/admin/google/hotel/push", null);
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        var expiredBody = await expired.Content.ReadAsStringAsync();
        Assert.True(expiredBody.Contains("expired", StringComparison.OrdinalIgnoreCase) || expiredBody.Contains("missing", StringComparison.OrdinalIgnoreCase), expiredBody);
        Assert.Equal(pushed, google.Requests.Count);
        Assert.Equal(hash, (await ReadStateAsync(host)).LastPushedHash);
    }

    [Fact]
    public async Task Horizon_of_365_nights_posts_messages_under_five_megabytes()
    {
        await using var google = await MockGoogle.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await PublishHorizonAsync(host, hotel.Token, 365);
        await host.Admin.PutAsJsonAsync("/api/host/admin/google/hotel", Target(google.BaseUrl));
        var pushed = await host.Admin.PostAsync("/api/host/admin/google/hotel/push", null);
        Assert.True(pushed.IsSuccessStatusCode, await pushed.Content.ReadAsStringAsync());
        Assert.NotEmpty(google.Requests);
        Assert.All(google.Requests, row => Assert.True(Encoding.UTF8.GetByteCount(row.Body) < HostGoogleAriXml.MaxMessageBytes));
    }

    private static HostGoogleAriTarget Target(string baseUrl) => new()
    {
        ChannelId = "stand-in",
        PartnerId = "partner-1",
        AccountId = "account-1",
        GoogleHotelId = "g-hotel-1",
        BaseUrl = baseUrl,
        LandingPageBaseUrl = "https://channels.example/book?token=hdweb_test",
        PropertyName = "Villa Annunziata",
        Address = "Via Roma 1",
        City = "Positano",
        CountryCode = "IT",
        CurrencyCode = "EUR",
        Enabled = true
    };

    private static async Task<HostGoogleAriState> WaitForPushedHashAsync(
        HostTestContext host,
        CancellationToken cancellationToken,
        string? previousHash = null)
    {
        HostGoogleAriState state = new();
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

    private static async Task<HostGoogleAriState> ReadStateAsync(HostTestContext host)
    {
        var view = await host.Admin.GetFromJsonAsync<HostGoogleAriView>("/api/host/admin/google/hotel", ChannelHostJson.Options);
        return view!.State;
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

    private static async Task PublishHorizonAsync(HostTestContext host, string hotelToken, int nights)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var snapshot = new ChannelAvailabilitySnapshot
        {
            ChannelId = "stand-in",
            From = today.ToString("yyyy-MM-dd"),
            To = today.AddDays(nights).ToString("yyyy-MM-dd"),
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
                            RoomTypeId = "type-1",
                            TariffId = "rack",
                            Nights = Enumerable.Range(0, nights).Select(offset => new ChannelNightAvailability
                            {
                                Date = today.AddDays(offset).ToString("yyyy-MM-dd"),
                                FreeRooms = 2,
                                Published = offset % 2 == 0 ? 2 : 1
                            }).ToList()
                        }
                    ]
                }
            ]
        };
        snapshot.Hash = ChannelSnapshotHash.Availability(snapshot);
        using var hotel = host.Client(hotelToken);
        var availability = await hotel.PostAsJsonAsync("/api/host/hotel/availability", new ChannelHostAvailabilityPublish
        {
            ChannelId = "stand-in",
            From = snapshot.From,
            To = snapshot.To,
            Hash = snapshot.Hash,
            Version = 1,
            Snapshot = snapshot
        });
        Assert.True(availability.IsSuccessStatusCode, await availability.Content.ReadAsStringAsync());
        await host.PublishRatesAsync(hotelToken, "stand-in", configure: publish =>
        {
            publish.OfferRates[0].Nights = Enumerable.Range(0, nights).Select(offset => new ChannelNightRate
            {
                Date = today.AddDays(offset).ToString("yyyy-MM-dd"),
                Price = 100 + (offset % 7)
            }).ToList();
        });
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

internal enum MockGoogleMode
{
    Success,
    XmlErrors,
    XmlIssues,
    Http500
}

internal sealed class MockGoogle : IAsyncDisposable
{
    private readonly WebApplication _app;
    public string BaseUrl { get; }
    public List<MockGoogleRequest> Requests { get; } = [];
    public MockGoogleMode Mode { get; set; } = MockGoogleMode.Success;

    private MockGoogle(WebApplication app, string baseUrl)
    {
        _app = app;
        BaseUrl = baseUrl;
    }

    public static async Task<MockGoogle> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        MockGoogle? mock = null;
        app.MapPost("/travel/hotels/uploads/{**path}", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            mock!.Requests.Add(new MockGoogleRequest(context.Request.Path, context.Request.ContentType ?? "", body));
            return mock.Mode switch
            {
                MockGoogleMode.Http500 => Results.Text("<fail/>", "application/xml", statusCode: 500),
                MockGoogleMode.XmlErrors => Results.Content("<OTA_HotelInvCountNotifRS><Errors><Error>rejected</Error></Errors></OTA_HotelInvCountNotifRS>", "application/xml; charset=utf-8"),
                MockGoogleMode.XmlIssues => Results.Content("<TransactionResponse><Issues><Issue>rejected</Issue></Issues></TransactionResponse>", "application/xml; charset=utf-8"),
                _ => Results.Content("<OTA_HotelInvCountNotifRS><Success/></OTA_HotelInvCountNotifRS>", "application/xml; charset=utf-8")
            };
        });
        await app.StartAsync();
        var url = app.Urls.First().TrimEnd('/');
        mock = new MockGoogle(app, url);
        return mock;
    }

    public async Task WaitForAsync(int count, CancellationToken cancellationToken)
    {
        while (Requests.Count < count && !cancellationToken.IsCancellationRequested)
            await Task.Delay(50, cancellationToken);
        Assert.True(Requests.Count >= count, "Google mock received " + Requests.Count + " posts");
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}

internal sealed record MockGoogleRequest(string Path, string ContentType, string Body);
