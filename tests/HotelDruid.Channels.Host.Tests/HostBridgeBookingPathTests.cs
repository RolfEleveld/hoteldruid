using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Channels.Host.Tests;

public class HostBridgeBookingPathTests
{
    [Fact]
    public async Task Bridge_decrypts_pending_pickup_and_posts_the_shared_booking_path()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotelToken = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var ota = await host.CreateTokenAsync(ChannelHostRoles.Ota, "stand-in");
        await host.PublishAvailabilityAsync(hotelToken.Token, "stand-in");

        using var otaClient = host.Client(ota.Token);
        var posted = await otaClient.PostAsJsonAsync("/api/host/requests", new
        {
            channelId = "stand-in",
            requestType = "reservation",
            bookingReference = "BR-1",
            arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2).ToString("yyyy-MM-dd"),
            departure = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(4).ToString("yyyy-MM-dd"),
            lastName = "Rossi",
            email = "ada@example.test",
            guests = 2,
            offerId = "offer-1"
        });
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        using var accepted = JsonDocument.Parse(await posted.Content.ReadAsStringAsync());
        var requestId = accepted.RootElement.GetProperty("delivery").GetProperty("requestId").GetString()!;

        var hotelRoot = Path.Combine(Path.GetTempPath(), "hotel-bridge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(hotelRoot);
        var store = new ChannelFileStore(hotelRoot);
        await store.SaveAsync(ChannelLimits.KeysCollection, ChannelLimits.HotelKeyId, host.HotelKey);
        var seen = new List<ChannelIncomingReservation>();
        var hotelUrl = await StartHotelStubAsync(seen);

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var settings = new ChannelAgentSettings
            {
                AuthMode = ChannelLimits.AuthServiceAccount,
                HotelUrl = hotelUrl
            };
            var client = new ChannelAgentClient(http, store);
            await using var hosted = await StartHostKestrelAsync(host);
            var hostedUrl = hosted.Urls.First();
            var bridge = new ChannelHostedBridge(client, store, settings, hostedUrl, hotelToken.Token);
            Assert.StartsWith("ws://", ChannelHostedBridge.BridgeUri(hostedUrl).ToString());

            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            var session = bridge.RunSessionAsync(stop.Token);
            for (var i = 0; i < 50 && seen.Count == 0; i++)
                await Task.Delay(100);
            Assert.Single(seen);
            Assert.Equal("Rossi", seen[0].LastName);
            Assert.Equal("BR-1", seen[0].BookingReference);

            var pendingPath = Path.Combine(host.Root, "collections", "host_pending", requestId + ".json");
            for (var i = 0; i < 40 && File.Exists(pendingPath); i++)
                await Task.Delay(50);
            Assert.False(File.Exists(pendingPath));
            stop.Cancel();
            try { await session; } catch (OperationCanceledException) { } catch (Exception) { }
        }
        finally
        {
            try { Directory.Delete(hotelRoot, recursive: true); } catch { }
        }
    }

    private static async Task<WebApplication> StartHostKestrelAsync(HostTestContext host)
    {
        var app = HostApp.Build([], new HostOptions
        {
            DataRoot = host.Root,
            AdminToken = HostTestContext.AdminToken,
            OnlineWaitSeconds = 8
        });
        app.Urls.Clear();
        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync();
        return app;
    }

    private static async Task<string> StartHotelStubAsync(List<ChannelIncomingReservation> seen)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.MapGet("/api/channels/availability/snapshots", () => Results.Ok(Array.Empty<ChannelAvailabilitySnapshot>()));
        app.MapGet("/api/channels/offers", () => Results.Ok(Array.Empty<ChannelOffer>()));
        app.MapGet("/api/channels/rate-plans", () => Results.Ok(Array.Empty<ChannelRoomRatePlans>()));
        app.MapPost("/api/channels/reservations", async (ChannelIncomingReservation reservation) =>
        {
            seen.Add(reservation);
            return Results.Ok(new ChannelDelivery
            {
                Id = reservation.Id ?? "",
                ChannelId = reservation.ChannelId,
                BookingReference = reservation.BookingReference,
                Arrival = reservation.Arrival,
                Departure = reservation.Departure,
                LastName = reservation.LastName,
                Status = ChannelLimits.StatusWaiting,
                ConfirmationCode = "BRG-001",
                BookingId = "stay-bridge"
            });
        });
        await app.StartAsync();
        return app.Urls.First();
    }
}
