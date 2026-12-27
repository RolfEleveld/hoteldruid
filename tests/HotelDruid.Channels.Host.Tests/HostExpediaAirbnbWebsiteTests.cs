using System.Net;
using System.Net.Http.Json;
using System.Xml.Linq;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostExpediaAirbnbWebsiteTests
{
    [Fact]
    public void Expedia_xml_publishes_only_mapped_enabled_rate_plans()
    {
        var (availability, rates) = SampleSnapshots();
        rates.OfferRates.Add(new ChannelOfferRate
        {
            OfferId = "offer-2",
            OfferName = "Hidden Suite",
            RoomTypeId = "type-1",
            TariffId = "secret",
            PricePerNight = 200,
            Nights = rates.OfferRates[0].Nights.Select(night => new ChannelNightRate { Date = night.Date, Price = 200 }).ToList()
        });
        rates.Offers.Add(new ChannelOffer { Id = "offer-2", Name = "Hidden Suite", RoomTypeId = "type-1", TariffId = "secret", Enabled = true });

        var target = new HostExpediaTarget
        {
            ChannelId = "expedia",
            PropertyId = "exp-1",
            Enabled = true,
            RatePlanMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["offer-1"] = "BAR" }
        };
        var xml = HostExpediaXml.BuildRates(target, availability, rates, DateTimeOffset.UtcNow);
        Assert.True(HostExpediaXml.TryValidate(xml, out var error), error);
        var doc = XDocument.Parse(xml);
        var plans = doc.Descendants().Where(node => node.Name.LocalName == "StatusApplicationControl")
            .Select(node => (string?)node.Attribute("RatePlanCode"))
            .ToList();
        Assert.Contains("BAR", plans);
        Assert.DoesNotContain("offer-2", plans);
        Assert.DoesNotContain("secret", plans);
    }

    [Fact]
    public void Airbnb_calendar_publishes_only_channel_set_offers()
    {
        var (availability, rates) = SampleSnapshots();
        rates.OfferRates.Add(new ChannelOfferRate
        {
            OfferId = "offer-2",
            OfferName = "Hidden Suite",
            RoomTypeId = "type-1",
            TariffId = "secret",
            PricePerNight = 200,
            Nights = rates.OfferRates[0].Nights.Select(night => new ChannelNightRate { Date = night.Date, Price = 200 }).ToList()
        });
        var target = new HostAirbnbTarget { ChannelId = "airbnb", ListingId = "list-1", Enabled = true };
        var calendar = HostAirbnbJson.Build(target, availability, rates);
        Assert.Contains(calendar.Days, day => day.OfferId == "offer-1" && day.Available);
        Assert.DoesNotContain(calendar.Days, day => day.OfferId == "offer-2");
    }

    [Fact]
    public async Task Expedia_and_airbnb_admin_routes_store_mapping_and_dry_run_push()
    {
        await using var host = await HostTestContext.StartAsync();
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        await host.PublishAvailabilityAsync(hotel.Token, "expedia", published: 2, nights: 370);
        await host.PublishRatesAsync(hotel.Token, "expedia", nights: 370);
        await host.PublishAvailabilityAsync(hotel.Token, "airbnb", published: 2, nights: 370);
        await host.PublishRatesAsync(hotel.Token, "airbnb", nights: 370);

        var expedia = await host.Admin.PutAsJsonAsync("/api/host/admin/expedia/hotel", new HostExpediaTarget
        {
            ChannelId = "expedia",
            PropertyId = "exp-1",
            Enabled = true,
            DryRun = true,
            RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "BAR" }
        });
        Assert.True(expedia.IsSuccessStatusCode, await expedia.Content.ReadAsStringAsync());
        var expediaPush = await host.Admin.PostAsync("/api/host/admin/expedia/hotel/push", null);
        Assert.True(expediaPush.IsSuccessStatusCode, await expediaPush.Content.ReadAsStringAsync());
        var expediaResult = await expediaPush.Content.ReadFromJsonAsync<HostExpediaPushResult>(ChannelHostJson.Options);
        Assert.True(expediaResult!.DryRun);
        Assert.True(expediaResult.Accepted);

        var airbnb = await host.Admin.PutAsJsonAsync("/api/host/admin/airbnb/hotel", new HostAirbnbTarget
        {
            ChannelId = "airbnb",
            ListingId = "list-1",
            Enabled = true,
            DryRun = true
        });
        Assert.True(airbnb.IsSuccessStatusCode, await airbnb.Content.ReadAsStringAsync());
        var airbnbPush = await host.Admin.PostAsync("/api/host/admin/airbnb/hotel/push", null);
        Assert.True(airbnbPush.IsSuccessStatusCode, await airbnbPush.Content.ReadAsStringAsync());
        var airbnbResult = await airbnbPush.Content.ReadFromJsonAsync<HostAirbnbPushResult>(ChannelHostJson.Options);
        Assert.True(airbnbResult!.DryRun);
        Assert.True(airbnbResult.Accepted);
    }

    [Fact]
    public async Task Website_quotes_only_hotel_enabled_offers_and_tariffs()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostWebFormLimit"] = "20");
        var hotel = await host.CreateTokenAsync(ChannelHostRoles.Hotel);
        var web = await host.CreateTokenAsync(ChannelHostRoles.WebForm, "website");
        await host.PublishAvailabilityAsync(hotel.Token, "website", published: 2);
        await host.PublishRatesAsync(hotel.Token, "website");
        await PublishSecondWebsiteOfferAsync(host, hotel.Token);
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/website/hotel", new HostWebsiteTarget
        {
            ChannelId = "website",
            Enabled = true,
            EnabledOfferIds = ["offer-1"],
            EnabledTariffIds = ["rack"]
        });
        Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());

        var arrival = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(3);
        var departure = arrival.AddDays(2);
        using var client = host.Client(web.Token);
        var quote = await client.GetFromJsonAsync<HostQuoteResult>(
            $"/api/widget/quotes?arrival={arrival:yyyy-MM-dd}&departure={departure:yyyy-MM-dd}&guests=2",
            ChannelHostJson.Options);
        var offer = Assert.Single(quote!.Quotes);
        Assert.Equal("offer-1", offer.OfferId);
        Assert.Equal("rack", offer.TariffId);
    }

    [Fact]
    public async Task Website_stays_closed_until_the_secure_path_is_on()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostSecurePath"] = "false");
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/website/hotel", new HostWebsiteTarget
        {
            ChannelId = "website",
            Enabled = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode);
        Assert.Contains("secure-path-required", await saved.Content.ReadAsStringAsync());
    }

    private static async Task PublishSecondWebsiteOfferAsync(HostTestContext host, string hotelToken)
    {
        using var hotel = host.Client(hotelToken);
        var availability = await hotel.GetFromJsonAsync<HostCachedAvailability>("/api/host/availability?channelId=website", ChannelHostJson.Options);
        Assert.NotNull(availability);
        var first = availability!.Snapshot.Sets[0].Offers[0];
        availability.Snapshot.Sets[0].Offers.Add(new ChannelOfferAvailability
        {
            OfferId = "offer-2",
            OfferName = "Suite",
            RoomTypeId = "type-1",
            TariffId = "flex",
            Nights = first.Nights.Select(night => new ChannelNightAvailability
            {
                Date = night.Date,
                FreeRooms = night.FreeRooms,
                Published = night.Published
            }).ToList()
        });
        availability.Snapshot.Hash = ChannelSnapshotHash.Availability(availability.Snapshot);
        var published = await hotel.PostAsJsonAsync("/api/host/hotel/availability", new ChannelHostAvailabilityPublish
        {
            ChannelId = "website",
            From = availability.From,
            To = availability.To,
            Hash = availability.Snapshot.Hash,
            Version = availability.Version + 1,
            Snapshot = availability.Snapshot
        });
        Assert.True(published.IsSuccessStatusCode, await published.Content.ReadAsStringAsync());

        await host.PublishRatesAsync(hotelToken, "website", configure: rates =>
        {
            rates.Offers.Add(new ChannelOffer { Id = "offer-2", Name = "Suite", RoomTypeId = "type-1", TariffId = "flex", Enabled = true });
            rates.OfferRates.Add(new ChannelOfferRate
            {
                OfferId = "offer-2",
                OfferName = "Suite",
                RoomTypeId = "type-1",
                TariffId = "flex",
                PricePerNight = 180,
                PricePerPerson = 10,
                Nights = rates.OfferRates[0].Nights.Select(night => new ChannelNightRate { Date = night.Date, Price = 180 }).ToList()
            });
        });
    }

    private static (HostCachedAvailability Availability, HostCachedRates Rates) SampleSnapshots()
    {
        var from = new DateOnly(2026, 7, 1);
        var availability = new HostCachedAvailability
        {
            ChannelId = "expedia",
            From = from.ToString("yyyy-MM-dd"),
            To = from.AddDays(3).ToString("yyyy-MM-dd"),
            Snapshot = new ChannelAvailabilitySnapshot
            {
                ChannelId = "expedia",
                From = from.ToString("yyyy-MM-dd"),
                To = from.AddDays(3).ToString("yyyy-MM-dd"),
                Sets =
                [
                    new ChannelSetAvailability
                    {
                        SetId = "set-1",
                        ChannelId = "expedia",
                        Offers =
                        [
                            new ChannelOfferAvailability
                            {
                                OfferId = "offer-1",
                                OfferName = "Garden Double",
                                RoomTypeId = "type-1",
                                TariffId = "rack",
                                Nights = Enumerable.Range(0, 3).Select(offset => new ChannelNightAvailability
                                {
                                    Date = from.AddDays(offset).ToString("yyyy-MM-dd"),
                                    FreeRooms = 2,
                                    Published = 2
                                }).ToList()
                            }
                        ]
                    }
                ]
            }
        };
        var rates = new HostCachedRates
        {
            ChannelId = "expedia",
            Currency = "EUR",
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
                    PricePerNight = 100,
                    PricePerPerson = 10,
                    Nights = Enumerable.Range(0, 3).Select(offset => new ChannelNightRate
                    {
                        Date = from.AddDays(offset).ToString("yyyy-MM-dd"),
                        Price = 100
                    }).ToList()
                }
            ]
        };
        return (availability, rates);
    }
}
