using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

namespace HotelDruid.Channels.Host.Tests;

internal sealed class HostTestContext : IAsyncDisposable
{
    public const string AdminToken = "host-admin-secret";
    public string Root { get; }
    public WebApplicationFactory<Program> Factory { get; }
    public HttpClient Admin { get; }
    public ChannelHotelKey HotelKey { get; }

    private HostTestContext(string root, WebApplicationFactory<Program> factory, HttpClient admin, ChannelHotelKey key)
    {
        Root = root;
        Factory = factory;
        Admin = admin;
        HotelKey = key;
    }

    public static async Task<HostTestContext> StartAsync(Action<IDictionary<string, string?>>? configure = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "host-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var settings = new Dictionary<string, string?>
        {
            ["HostData"] = root,
            ["HostAdminToken"] = AdminToken,
            ["HostOnlineWait"] = "8",
            ["HostPendingHours"] = "48",
            ["HostWebFormLimit"] = "3",
            ["HostBookingUsername"] = "machine-account",
            ["HostBookingPassword"] = "machine-secret",
            ["HostBookingPollSeconds"] = "0",
            ["HostExpediaUsername"] = "expedia-account",
            ["HostExpediaPassword"] = "expedia-secret",
            ["HostExpediaPollSeconds"] = "0",
            ["HostAirbnbClientId"] = "airbnb-client",
            ["HostAirbnbToken"] = "airbnb-secret",
            ["HostAirbnbPollSeconds"] = "0",
            ["HostSecurePath"] = "true"
        };
        configure?.Invoke(settings);

        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            foreach (var pair in settings)
                builder.UseSetting(pair.Key, pair.Value);
        });
        var admin = factory.CreateClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", AdminToken);
        var key = ChannelKeys.Create();
        var saved = await admin.PutAsJsonAsync("/api/host/admin/hotels/hotel/public-key", new { publicKeyPem = key.PublicKeyPem });
        saved.EnsureSuccessStatusCode();
        return new HostTestContext(root, factory, admin, key);
    }

    public HttpClient Client(string token)
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    public async Task<HostTokenCreated> CreateTokenAsync(string role, string? channelId = null, string? name = null)
    {
        var response = await Admin.PostAsJsonAsync("/api/host/admin/tokens", new
        {
            role,
            channelId,
            name = name ?? role
        });
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonSerializer.Deserialize<HostTokenCreated>(body, ChannelHostJson.Options)!;
    }

    public async Task<WebSocket> ConnectHotelAsync(string hotelToken)
    {
        var client = Factory.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers["Authorization"] = "Bearer " + hotelToken;
        return await client.ConnectAsync(new Uri(Factory.Server.BaseAddress, "/ws/hotel"), CancellationToken.None);
    }

    public async Task PublishAvailabilityAsync(string hotelToken, string channelId, int published = 2, int nights = 90)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var snapshot = new ChannelAvailabilitySnapshot
        {
            ChannelId = channelId,
            From = today.ToString("yyyy-MM-dd"),
            To = today.AddDays(nights).ToString("yyyy-MM-dd"),
            ComputedAt = DateTimeOffset.UtcNow,
            Sets =
            [
                new ChannelSetAvailability
                {
                    SetId = "set-1",
                    ChannelId = channelId,
                    Offers =
                    [
                        new ChannelOfferAvailability
                        {
                            OfferId = "offer-1",
                            OfferName = "Garden Double",
                            RoomTypeId = "type-1",
                            TariffId = "rack",
                            Nights = Enumerable.Range(0, nights).Select(offset => new ChannelNightAvailability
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
        snapshot.Version = 1;
        using var hotel = Client(hotelToken);
        var response = await hotel.PostAsJsonAsync("/api/host/hotel/availability", new ChannelHostAvailabilityPublish
        {
            ChannelId = channelId,
            From = snapshot.From,
            To = snapshot.To,
            Hash = snapshot.Hash,
            Version = snapshot.Version,
            Snapshot = snapshot
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    public async Task PublishRatesAsync(
        string hotelToken,
        string channelId,
        double pricePerNight = 100,
        double? pricePerPerson = 10,
        int? maxGuests = 3,
        bool needsApproval = true,
        string currency = "EUR",
        Action<ChannelHostRatesPublish>? configure = null,
        int nights = 90)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var publish = new ChannelHostRatesPublish
        {
            ChannelId = channelId,
            Version = 1,
            Currency = currency,
            NeedsApproval = needsApproval,
            Offers =
            [
                new ChannelOffer { Id = "offer-1", Name = "Garden Double", RoomTypeId = "type-1", TariffId = "rack", Enabled = true }
            ],
            RoomTypes =
            [
                new ChannelRoomType { Id = "type-1", Name = "Double", MaxGuests = maxGuests, RoomIds = ["r1"], Enabled = true }
            ],
            OfferRates =
            [
                new ChannelOfferRate
                {
                    OfferId = "offer-1",
                    OfferName = "Garden Double",
                    RoomTypeId = "type-1",
                    TariffId = "rack",
                    PricePerNight = pricePerNight,
                    PricePerPerson = pricePerPerson,
                    Nights = Enumerable.Range(0, nights).Select(offset => new ChannelNightRate
                    {
                        Date = today.AddDays(offset).ToString("yyyy-MM-dd"),
                        Price = pricePerNight
                    }).ToList()
                }
            ]
        };
        configure?.Invoke(publish);
        publish.Hash = ChannelSnapshotHash.Rates(
            publish.ChannelId,
            publish.Offers,
            publish.RatePlans,
            publish.Currency,
            publish.NeedsApproval,
            publish.RoomTypes,
            publish.OfferRates);
        using var hotel = Client(hotelToken);
        var response = await hotel.PostAsJsonAsync("/api/host/hotel/rates", publish);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    public string DiskText()
    {
        var files = Directory.Exists(Root)
            ? Directory.GetFiles(Root, "*.json", SearchOption.AllDirectories)
            : [];
        return string.Join('\n', files.Select(File.ReadAllText));
    }

    public async ValueTask DisposeAsync()
    {
        Admin.Dispose();
        await Factory.DisposeAsync();
        try { Directory.Delete(Root, recursive: true); } catch { }
    }
}

internal static class HostSocket
{
    public static async Task<ChannelHostEnvelope> ReceiveAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        var buffer = new byte[64 * 1024];
        using var stream = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer, cancellationToken);
            stream.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
                break;
        }

        return ChannelHostJson.Deserialize(Encoding.UTF8.GetString(stream.ToArray()))!;
    }

    public static async Task SendAsync(WebSocket socket, string type, object payload, CancellationToken cancellationToken)
    {
        var json = ChannelHostJson.Serialize(ChannelHostJson.Envelope(type, payload));
        var bytes = Encoding.UTF8.GetBytes(json);
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, cancellationToken);
    }
}
