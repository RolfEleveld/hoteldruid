using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace HotelDruid.Channels.Host.Tests;

public class HostExpediaParityTests
{
    [Fact]
    public async Task Hotel_socket_publishes_expedia_mapping_to_the_hosted_target()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        using var socket = await host.ConnectHotelAsync(hotel.Token);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await HostSocket.SendAsync(socket, ChannelHostEvents.ExpediaMappingPublished, new ChannelExpediaMapping
        {
            HotelId = "hotel",
            ChannelId = "expedia",
            PropertyId = "exp-1",
            Username = "desk-override",
            RoomTypeMap = new Dictionary<string, string> { ["type-1"] = "room-e1" },
            RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "rate-e1" },
            Enabled = false,
            DryRun = true
        }, stop.Token);

        HostExpediaView? view = null;
        for (var i = 0; i < 40 && view is null; i++)
        {
            var response = await host.Admin.GetAsync("/api/host/admin/expedia/hotel");
            if (response.IsSuccessStatusCode)
                view = await response.Content.ReadFromJsonAsync<HostExpediaView>(ChannelHostJson.Options);
            else
                await Task.Delay(50);
        }

        Assert.NotNull(view);
        Assert.Equal("expedia", view!.Target.ChannelId);
        Assert.Equal("exp-1", view.Target.PropertyId);
        Assert.Equal("room-e1", view.Target.RoomTypeMap["type-1"]);
        Assert.Equal("rate-e1", view.Target.RatePlanMap["offer-1"]);
        Assert.True(view.Target.DryRun);
        Assert.True(view.CredentialsConfigured);
        Assert.DoesNotContain("expedia-secret", host.DiskText());
        _ = socket;
    }

    [Fact]
    public async Task Admin_can_preview_expedia_ari_without_posting()
    {
        await using var expedia = await MockExpedia.StartAsync();
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "expedia", nights: 370);
        await host.PublishRatesAsync(hotel.Token, "expedia", nights: 370);
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/expedia/hotel", Target(expedia.BaseUrl, dryRun: true));
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var preview = await host.Admin.GetFromJsonAsync<HostExpediaPreview>("/api/host/admin/expedia/hotel/preview", ChannelHostJson.Options);
        Assert.NotEmpty(preview!.Messages);
        Assert.Contains(preview.Messages, row => row.Xml.Contains("OTA_HotelInvCountNotifRQ"));
        Assert.False(string.IsNullOrWhiteSpace(preview.Hash));
        Assert.Empty(expedia.Requests);
        Assert.DoesNotContain("expedia-secret", host.DiskText());
    }

    [Fact]
    public async Task Dry_run_poll_does_not_call_expedia()
    {
        await using var expedia = await MockExpedia.StartAsync();
        expedia.ReservationXml = ReservationXml("Commit");
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/expedia/hotel", Target(expedia.BaseUrl, dryRun: true));

        var polled = await host.Admin.PostAsync("/api/host/admin/expedia/hotel/poll", null);
        Assert.True(polled.IsSuccessStatusCode, await polled.Content.ReadAsStringAsync());
        Assert.Empty(expedia.Requests);
        _ = hotel;
    }

    [Fact]
    public async Task Online_poll_forwards_to_the_hotel_and_acks_only_after_action()
    {
        await using var expedia = await MockExpedia.StartAsync();
        expedia.ReservationXml = ReservationXml("Commit");
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.Admin.PutAsJsonAsync("/api/host/admin/expedia/hotel", Target(expedia.BaseUrl, dryRun: false));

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
                    ConfirmationCode = "EXP-ABC",
                    BookingReference = payload.BookingReference,
                    Arrival = payload.Arrival,
                    Departure = payload.Departure
                }, stop.Token);
            }
        }, stop.Token);

        var polled = host.Admin.PostAsync("/api/host/admin/expedia/hotel/poll", null);
        var payload = await seen.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("Rossi", payload.LastName);
        Assert.Equal("EXP-1001", payload.BookingReference);
        Assert.Equal("type-1", payload.RoomTypeId);
        Assert.Equal("offer-1", payload.OfferId);
        Assert.Equal(ChannelLimits.EventNew, payload.Event);
        var response = await polled;
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        Assert.NotEmpty(expedia.AckRequests);
        Assert.DoesNotContain("Rossi", host.DiskText());
        Assert.DoesNotContain("ada@example.test", host.DiskText());
        Assert.DoesNotContain("expedia-secret", host.DiskText());
        stop.Cancel();
        try { await hotelLoop; } catch (OperationCanceledException) { } catch (WebSocketException) { }
    }

    private static HostExpediaTarget Target(string baseUrl, bool dryRun) => new()
    {
        ChannelId = "expedia",
        PropertyId = "exp-1",
        Username = "expedia-account",
        BaseUrl = baseUrl,
        CurrencyCode = "EUR",
        HorizonDays = 370,
        RoomTypeMap = new Dictionary<string, string> { ["type-1"] = "room-e1" },
        RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "rate-e1" },
        Enabled = true,
        DryRun = dryRun
    };

    private static string ReservationXml(string status)
    {
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var departure = arrival.AddDays(3);
        return $"""
            <OTA_HotelResNotifRQ>
              <HotelReservations>
                <HotelReservation ResStatus="{status}">
                  <UniqueID ID="EXP-1001"/>
                  <RoomStays>
                    <RoomStay>
                      <RoomTypes><RoomType RoomTypeCode="room-e1"/></RoomTypes>
                      <RatePlans><RatePlan RatePlanCode="rate-e1"/></RatePlans>
                      <GuestCounts><GuestCount Count="2"/></GuestCounts>
                      <TimeSpan Start="{arrival:yyyy-MM-dd}" End="{departure:yyyy-MM-dd}"/>
                    </RoomStay>
                  </RoomStays>
                  <ResGuests>
                    <ResGuest>
                      <Profiles>
                        <ProfileInfo>
                          <Profile>
                            <Customer>
                              <PersonName><GivenName>Ada</GivenName><Surname>Rossi</Surname></PersonName>
                              <Email>ada@example.test</Email>
                            </Customer>
                          </Profile>
                        </ProfileInfo>
                      </Profiles>
                    </ResGuest>
                  </ResGuests>
                </HotelReservation>
              </HotelReservations>
            </OTA_HotelResNotifRQ>
            """;
    }
}

internal sealed class MockExpedia : IAsyncDisposable
{
    private readonly WebApplication _app;
    public string BaseUrl { get; }
    public string ReservationXml { get; set; } = "<OTA_HotelResNotifRQ><HotelReservations/></OTA_HotelResNotifRQ>";
    public List<string> Requests { get; } = [];
    public List<string> AckRequests { get; } = [];

    private MockExpedia(WebApplication app, string baseUrl)
    {
        _app = app;
        BaseUrl = baseUrl;
    }

    public static async Task<MockExpedia> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        MockExpedia? mock = null;
        app.MapPost("/eqc/{**path}", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            mock!.Requests.Add(context.Request.Path + " " + body);
            if (context.Request.Path.StartsWithSegments("/eqc/br"))
                return Results.Content(mock.ReservationXml, "application/xml; charset=utf-8");
            if (context.Request.Path.StartsWithSegments("/eqc/bc"))
            {
                mock.AckRequests.Add(body);
                return Results.Content("<OTA_HotelResNotifRS><Success/></OTA_HotelResNotifRS>", "application/xml; charset=utf-8");
            }
            return Results.Content("<OTA_HotelInvCountNotifRS><Success/></OTA_HotelInvCountNotifRS>", "application/xml; charset=utf-8");
        });
        await app.StartAsync();
        var url = app.Urls.First().TrimEnd('/');
        mock = new MockExpedia(app, url);
        return mock;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
