using System.Net;
using System.Net.Http.Json;
using HotelDruid.Channels.Host;
using Xunit;

namespace HotelDruid.Channels.Host.Tests;

public class HostSecurePathTests
{
    [Fact]
    public async Task Booking_and_google_stay_closed_until_the_host_secure_path_is_on()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostSecurePath"] = "false");
        var booking = await host.Admin.PutAsJsonAsync("/api/host/admin/booking/hotel", new HostBookingTarget
        {
            ChannelId = "stand-in",
            BookingHotelId = "bdc-hotel-1",
            Enabled = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, booking.StatusCode);
        Assert.Contains("secure-path-required", await booking.Content.ReadAsStringAsync());

        var google = await host.Admin.PutAsJsonAsync("/api/host/admin/google/hotel", new HostGoogleAriTarget
        {
            ChannelId = "stand-in",
            GoogleHotelId = "google-hotel-1",
            PartnerId = "partner-1",
            LandingPageBaseUrl = "https://hotel.example/book",
            PropertyName = "Villa Annunziata",
            Enabled = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, google.StatusCode);
        Assert.Contains("secure-path-required", await google.Content.ReadAsStringAsync());
    }
}
