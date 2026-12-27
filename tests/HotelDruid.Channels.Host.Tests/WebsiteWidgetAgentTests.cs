using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;
using HotelDruid.Channels.Website;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Channels.Host.Tests;

public class WebsiteWidgetAgentTests
{
    [Fact]
    public async Task Website_widget_serves_the_booking_page_and_posts_quotes_to_the_hosted_agent()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "website");
        await host.PublishAvailabilityAsync(hotel.Token, "website", published: 2);
        await host.PublishRatesAsync(hotel.Token, "website");
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/website/hotel", new HostWebsiteTarget
        {
            ChannelId = "website",
            Enabled = true
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        await using var widget = StartWidget(host, web.Token);
        using var client = widget.CreateClient();
        var page = await client.GetAsync("/book?checkin=2026-07-01&checkout=2026-07-04&adults=2&lang=en");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("Book your stay", html);
        Assert.Contains("/api/widget/quotes?", html);

        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var departure = arrival.AddDays(2);
        var quoteResponse = await client.GetAsync($"/api/widget/quotes?arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}&guests=2");
        var quoteBody = await quoteResponse.Content.ReadAsStringAsync();
        Assert.True(quoteResponse.IsSuccessStatusCode, quoteBody);
        var quote = JsonSerializer.Deserialize<HostQuoteResult>(quoteBody, ChannelHostJson.Options)!;
        Assert.Equal("website", quote.ChannelId);
        Assert.NotEmpty(quote.Quotes);
    }

    [Fact]
    public async Task Website_widget_posts_a_stay_request_to_the_hosted_agent()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "website");
        await host.PublishAvailabilityAsync(hotel.Token, "website");
        await host.PublishRatesAsync(hotel.Token, "website", needsApproval: true);
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/website/hotel", new HostWebsiteTarget
        {
            ChannelId = "website",
            Enabled = true
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        await using var widget = StartWidget(host, web.Token);
        using var client = widget.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", web.Token);
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var posted = await client.PostAsJsonAsync("/api/widget/requests", new ChannelHostRequestPayload
        {
            Arrival = arrival.ToString("yyyy-MM-dd"),
            Departure = arrival.AddDays(2).ToString("yyyy-MM-dd"),
            Guests = 2,
            RequestType = ChannelLimits.KindReservation,
            BookingReference = "WEB-WIDGET",
            FirstName = "Ada",
            LastName = "Rossi",
            Email = "ada@example.test",
            Phone = "555-0100",
            Notes = "Late arrival"
        });
        var body = await posted.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal(ChannelHostStatus.PendingAtAgent, doc.RootElement.GetProperty("status").GetString());
        Assert.DoesNotContain("Rossi", host.DiskText());
        Assert.DoesNotContain("ada@example.test", host.DiskText());
    }

    [Fact]
    public async Task Website_host_client_quotes_and_posts_directly_to_the_hosted_agent()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "website");
        await host.PublishAvailabilityAsync(hotel.Token, "website", published: 2);
        await host.PublishRatesAsync(hotel.Token, "website");
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/website/hotel", new HostWebsiteTarget
        {
            ChannelId = "website",
            Enabled = true
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        using var http = host.Factory.CreateClient();
        using var client = new WebsiteHostClient(http, web.Token);
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var departure = arrival.AddDays(2);
        var quote = await client.QuoteAsync($"arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}&guests=2", null);
        Assert.Equal(200, quote.Status);
        Assert.Contains("website", quote.Body);

        var posted = await client.RequestAsync(JsonSerializer.Serialize(new ChannelHostRequestPayload
        {
            Arrival = arrival.ToString("yyyy-MM-dd"),
            Departure = departure.ToString("yyyy-MM-dd"),
            Guests = 2,
            RequestType = ChannelLimits.KindReservation,
            BookingReference = "WEB-CLIENT",
            LastName = "Rossi",
            FirstName = "Ada"
        }, ChannelHostJson.Options), null);
        Assert.Equal(202, posted.Status);
        Assert.Contains(ChannelHostStatus.PendingAtAgent, posted.Body);
    }

    private static WebApplicationFactory<WebsiteProgram> StartWidget(HostTestContext host, string token)
        => new WebApplicationFactory<WebsiteProgram>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("HostedUrl", "http://localhost");
            builder.UseSetting("WebsiteToken", token);
            builder.UseSetting("Urls", "");
            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton(new WebsiteHostClient(host.Factory.CreateClient(), token));
            });
        });
}
