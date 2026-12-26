using System.Xml.Linq;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostGoogleAriXmlTests
{
    [Fact]
    public void Property_data_transaction_lists_room_types_and_offers()
    {
        var (target, availability, rates) = Sample();
        var xml = HostGoogleAriXml.BuildPropertyData(target, rates, DateTimeOffset.UtcNow);
        AssertWellFormed(xml);
        var doc = XDocument.Parse(xml);
        Assert.Equal("Transaction", doc.Root!.Name.LocalName);
        Assert.Equal("UTF-8", doc.Declaration!.Encoding);
        Assert.Contains(doc.Descendants("RoomData"), row => (string?)row.Element("RoomID") == "type-1");
        Assert.Contains(doc.Descendants("PackageData"), row => (string?)row.Element("PackageID") == "offer-1");
        Assert.Contains(doc.Descendants("Text"), row => (string?)row.Attribute("language") == "en" && (string?)row.Attribute("text") == "Double");
        Assert.Contains("Villa Annunziata", xml);
        _ = availability;
    }

    [Fact]
    public void Inventory_coalesces_consecutive_identical_nights()
    {
        var (target, availability, _) = Sample();
        var xml = HostGoogleAriXml.BuildInventory(target, availability, DateTimeOffset.UtcNow);
        AssertWellFormed(xml);
        var doc = XDocument.Parse(xml);
        Assert.Equal("OTA_HotelInvCountNotifRQ", doc.Root!.Name.LocalName);
        var inventories = doc.Descendants().Where(node => node.Name.LocalName == "Inventory").ToList();
        Assert.Single(inventories);
        var control = inventories[0].Descendants().First(node => node.Name.LocalName == "StatusApplicationControl");
        Assert.Equal(availability.From, (string?)control.Attribute("Start"));
        Assert.Equal(DateOnly.Parse(availability.From).AddDays(2).ToString("yyyy-MM-dd"), (string?)control.Attribute("End"));
        Assert.Equal("type-1", (string?)control.Attribute("InvTypeCode"));
        var count = inventories[0].Descendants().First(node => node.Name.LocalName == "InvCount");
        Assert.Equal("2", (string?)count.Attribute("Count"));
        Assert.Equal("2", (string?)count.Attribute("CountType"));
    }

    [Fact]
    public void Rates_match_host_quote_nightly_amounts()
    {
        var (target, _, rates) = Sample();
        var xml = HostGoogleAriXml.BuildRates(target, rates, DateTimeOffset.UtcNow);
        AssertWellFormed(xml);
        var doc = XDocument.Parse(xml);
        Assert.Equal("OTA_HotelRateAmountNotifRQ", doc.Root!.Name.LocalName);
        var amounts = doc.Descendants().Where(node => node.Name.LocalName == "BaseByGuestAmt").ToList();
        Assert.Contains(amounts, row => (string?)row.Attribute("NumberOfGuests") == "1" && (string?)row.Attribute("AmountAfterTax") == "100.00");
        Assert.Contains(amounts, row => (string?)row.Attribute("NumberOfGuests") == "2" && (string?)row.Attribute("AmountAfterTax") == "110.00");
        Assert.Equal(110, HostGoogleAriXml.NightAmount(100, 2, 10));
        var quote = HostQuote.Build("stand-in", new HostQuoteQuery
        {
            Arrival = rates.OfferRates[0].Nights[0].Date,
            Departure = DateOnly.Parse(rates.OfferRates[0].Nights[0].Date).AddDays(1).ToString("yyyy-MM-dd"),
            Guests = 2
        }, SampleAvailability(rates.OfferRates[0].Nights[0].Date, 3), rates, false, DateTimeOffset.UtcNow);
        Assert.Null(quote.Error);
        Assert.Equal(110, quote.Result!.Quotes[0].Total);
    }

    [Fact]
    public void Availability_marks_stop_sell_nights_closed()
    {
        var (target, availability, rates) = Sample();
        availability.Snapshot.Sets[0].Offers[0].Nights[1].Published = 0;
        var xml = HostGoogleAriXml.BuildAvailability(target, availability, rates, DateTimeOffset.UtcNow);
        AssertWellFormed(xml);
        var doc = XDocument.Parse(xml);
        Assert.Equal("OTA_HotelAvailNotifRQ", doc.Root!.Name.LocalName);
        var statuses = doc.Descendants().Where(node => node.Name.LocalName == "RestrictionStatus" && (string?)node.Attribute("Restriction") == "Master")
            .Select(node => (string?)node.Attribute("Status"))
            .ToList();
        Assert.Contains("Open", statuses);
        Assert.Contains("Close", statuses);
    }

    [Fact]
    public void Landing_pages_use_book_query_parameters_and_google_tokens()
    {
        var (target, _, _) = Sample();
        var xml = HostGoogleAriXml.BuildLandingPages(target);
        AssertWellFormed(xml);
        var doc = XDocument.Parse(xml);
        Assert.Equal("PointsOfSale", doc.Root!.Name.LocalName);
        var url = doc.Descendants("URL").Single().Value;
        Assert.Contains("/book?", url);
        Assert.Contains("checkin=(CHECKINYEAR)-(CHECKINMONTH)-(CHECKINDAY)", url);
        Assert.Contains("checkout=(CHECKOUTYEAR)-(CHECKOUTMONTH)-(CHECKOUTDAY)", url);
        Assert.Contains("adults=(NUM-ADULTS)", url);
        Assert.Contains("roomType=(ROOM-ID)", url);
        Assert.Contains("offer=(RATE-PLAN-ID)", url);
        Assert.Contains("lang=(USER-LANGUAGE)", url);
        Assert.Contains("token=hdweb_test", url);
    }

    [Fact]
    public void Large_horizon_chunks_stay_under_five_megabytes()
    {
        var (target, availability, rates) = Sample(nights: 365, varyPrice: true);
        var messages = HostGoogleAriXml.BuildAll(target, availability, rates, DateTimeOffset.UtcNow);
        Assert.NotEmpty(messages);
        foreach (var message in messages)
        {
            AssertWellFormed(message.Xml);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(message.Xml) < HostGoogleAriXml.MaxMessageBytes, message.Kind);
        }
    }

    [Fact]
    public void Xml_errors_and_issues_are_failed_deliveries()
    {
        Assert.False(HostGoogleAriXml.ReadResponse(200, "<OTA_HotelInvCountNotifRS><Errors><Error>bad hotel</Error></Errors></OTA_HotelInvCountNotifRS>").Accepted);
        Assert.False(HostGoogleAriXml.ReadResponse(200, "<TransactionResponse><Issues><Issue>bad room</Issue></Issues></TransactionResponse>").Accepted);
        Assert.False(HostGoogleAriXml.ReadResponse(500, "<ok/>").Accepted);
        Assert.True(HostGoogleAriXml.ReadResponse(200, "<OTA_HotelInvCountNotifRS><Success/></OTA_HotelInvCountNotifRS>").Accepted);
    }

    private static void AssertWellFormed(string xml)
    {
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", xml);
        Assert.True(HostGoogleAriXml.TryValidate(xml, out var error), error);
        var doc = XDocument.Parse(xml);
        Assert.NotNull(doc.Root);
    }

    internal static (HostGoogleAriTarget Target, HostCachedAvailability Availability, HostCachedRates Rates) Sample(int nights = 3, bool varyPrice = false)
    {
        var from = new DateOnly(2026, 7, 1);
        var target = new HostGoogleAriTarget
        {
            HotelId = "hotel",
            ChannelId = "stand-in",
            PartnerId = "partner-1",
            AccountId = "account-1",
            GoogleHotelId = "g-hotel-1",
            BaseUrl = "https://www.google.com",
            LandingPageBaseUrl = "https://channels.example/book?token=hdweb_test",
            PropertyName = "Villa Annunziata",
            Address = "Via Roma 1",
            City = "Positano",
            CountryCode = "IT",
            CurrencyCode = "EUR",
            Latitude = 40.628,
            Longitude = 14.485,
            Phone = "+39089000000",
            Enabled = true
        };
        return (target, SampleAvailability(from.ToString("yyyy-MM-dd"), nights), SampleRates(from, nights, varyPrice));
    }

    internal static HostCachedAvailability SampleAvailability(string from, int nights)
    {
        var start = DateOnly.Parse(from);
        return new HostCachedAvailability
        {
            ChannelId = "stand-in",
            From = from,
            To = start.AddDays(nights).ToString("yyyy-MM-dd"),
            Hash = "avail",
            Version = 1,
            PublishedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(2),
            Snapshot = new ChannelAvailabilitySnapshot
            {
                ChannelId = "stand-in",
                From = from,
                To = start.AddDays(nights).ToString("yyyy-MM-dd"),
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
                                Nights = Enumerable.Range(0, nights).Select(offset => new ChannelNightAvailability
                                {
                                    Date = start.AddDays(offset).ToString("yyyy-MM-dd"),
                                    FreeRooms = 2,
                                    Published = 2
                                }).ToList()
                            }
                        ]
                    }
                ]
            }
        };
    }

    internal static HostCachedRates SampleRates(DateOnly from, int nights, bool varyPrice)
        => new()
        {
            ChannelId = "stand-in",
            Hash = "rates",
            Version = 1,
            PublishedAtUtc = DateTimeOffset.UtcNow,
            ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(2),
            Currency = "EUR",
            Offers = [new ChannelOffer { Id = "offer-1", Name = "Garden Double", RoomTypeId = "type-1", TariffId = "rack", Enabled = true }],
            RoomTypes = [new ChannelRoomType { Id = "type-1", Name = "Double", Description = "Garden room", MaxGuests = 3, Enabled = true }],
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
                    MinNights = 2,
                    MaxNights = 14,
                    Nights = Enumerable.Range(0, nights).Select(offset => new ChannelNightRate
                    {
                        Date = from.AddDays(offset).ToString("yyyy-MM-dd"),
                        Price = varyPrice ? 100 + offset : 100
                    }).ToList()
                }
            ]
        };
}
