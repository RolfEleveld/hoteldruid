using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostWidgetQuoteTests
{
    [Fact]
    public async Task Multi_night_quote_uses_cached_daily_rates_and_leaves_departure_morning_free()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "stand-in");
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", published: 2);
        await host.PublishRatesAsync(hotel.Token, "stand-in", pricePerNight: 100, pricePerPerson: 10);

        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var departure = arrival.AddDays(3);
        using var client = host.Client(web.Token);
        var response = await client.GetAsync($"/api/widget/quotes?arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}&guests=2");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        var quote = JsonSerializer.Deserialize<HostQuoteResult>(body, ChannelHostJson.Options)!;
        var offer = Assert.Single(quote.Quotes);
        Assert.Equal(3, offer.Nights.Count);
        Assert.Equal(arrival.ToString("yyyy-MM-dd"), offer.Nights[0].Date);
        Assert.Equal(arrival.AddDays(2).ToString("yyyy-MM-dd"), offer.Nights[2].Date);
        Assert.DoesNotContain(offer.Nights, night => night.Date == departure.ToString("yyyy-MM-dd"));
        Assert.Equal(330, offer.Total);
        Assert.Equal("EUR", quote.Currency);
        Assert.Equal(ChannelLimits.KindReservation, quote.RequestType);
        Assert.False(quote.HotelOnline);
        Assert.Equal(3, offer.MaxGuests);
    }

    [Fact]
    public async Task Closed_or_stop_sell_nights_are_excluded_and_guest_capacity_is_enforced()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "stand-in");
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(4);
        var departure = arrival.AddDays(2);
        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", published: 1);
        await CloseNightAsync(host, hotel.Token, arrival.AddDays(1));
        await host.PublishRatesAsync(hotel.Token, "stand-in", maxGuests: 2);

        using var client = host.Client(web.Token);
        var closed = await client.GetFromJsonAsync<HostQuoteResult>(
            $"/api/host/widget/quotes?checkin={arrival:yyyy-MM-dd}&checkout={departure:yyyy-MM-dd}&adults=2",
            ChannelHostJson.Options);
        Assert.Empty(closed!.Quotes);

        await host.PublishAvailabilityAsync(hotel.Token, "stand-in", published: 1);
        var over = await client.GetFromJsonAsync<HostQuoteResult>(
            $"/api/widget/quotes?arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}&guests=3",
            ChannelHostJson.Options);
        Assert.Empty(over!.Quotes);

        var open = await client.GetFromJsonAsync<HostQuoteResult>(
            $"/api/widget/quotes?arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}&guests=2",
            ChannelHostJson.Options);
        Assert.Single(open!.Quotes);
    }

    [Fact]
    public async Task Missing_or_expired_snapshots_are_refused()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "stand-in");
        using var client = host.Client(web.Token);
        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        var departure = arrival.AddDays(2);
        var missing = await client.GetAsync($"/api/widget/quotes?arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}&guests=1");
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Contains("availability-missing", await missing.Content.ReadAsStringAsync());

        await host.PublishAvailabilityAsync(hotel.Token, "stand-in");
        await host.PublishRatesAsync(hotel.Token, "stand-in");
        await ExpireCacheAsync(host, "host_availability", "stand-in");
        await ExpireCacheAsync(host, "host_rates", "stand-in");
        var expired = await client.GetAsync($"/api/widget/quotes?arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}&guests=1");
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        var expiredBody = await expired.Content.ReadAsStringAsync();
        Assert.True(
            expiredBody.Contains("expired", StringComparison.OrdinalIgnoreCase)
            || expiredBody.Contains("missing", StringComparison.OrdinalIgnoreCase),
            expiredBody);
    }

    private static async Task CloseNightAsync(HostTestContext host, string hotelToken, DateOnly night)
    {
        using var hotel = host.Client(hotelToken);
        var cache = await hotel.GetFromJsonAsync<HostCachedAvailability>("/api/host/availability?channelId=stand-in", ChannelHostJson.Options);
        var key = night.ToString("yyyy-MM-dd");
        foreach (var offer in cache!.Snapshot.Sets.SelectMany(set => set.Offers))
        {
            foreach (var row in offer.Nights.Where(item => item.Date == key))
            {
                row.Published = 0;
                row.FreeRooms = 0;
            }
        }

        cache.Snapshot.Hash = ChannelSnapshotHash.Availability(cache.Snapshot);
        var response = await hotel.PostAsJsonAsync("/api/host/hotel/availability", new ChannelHostAvailabilityPublish
        {
            ChannelId = "stand-in",
            From = cache.From,
            To = cache.To,
            Hash = cache.Snapshot.Hash,
            Version = cache.Version + 1,
            Snapshot = cache.Snapshot
        });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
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
