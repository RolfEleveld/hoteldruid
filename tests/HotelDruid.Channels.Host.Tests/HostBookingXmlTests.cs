using System.Xml.Linq;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostBookingXmlTests
{
    [Fact]
    public void Inventory_rates_and_availability_are_ota_2003b()
    {
        var (target, availability, rates) = Sample();
        var inventory = HostBookingXml.BuildInventory(target, availability, DateTimeOffset.UtcNow);
        var rateXml = HostBookingXml.BuildRates(target, rates, DateTimeOffset.UtcNow);
        var avail = HostBookingXml.BuildAvailability(target, availability, rates, DateTimeOffset.UtcNow);
        AssertWellFormed(inventory);
        AssertWellFormed(rateXml);
        AssertWellFormed(avail);

        var inv = XDocument.Parse(inventory);
        Assert.Equal("OTA_HotelInvCountNotifRQ", inv.Root!.Name.LocalName);
        Assert.Equal("1.0", (string?)inv.Root.Attribute("Version"));
        Assert.Equal("bdc-hotel-1", (string?)inv.Descendants().First(node => node.Name.LocalName == "Inventories").Attribute("HotelCode"));
        var control = inv.Descendants().First(node => node.Name.LocalName == "StatusApplicationControl");
        Assert.Equal("room-101", (string?)control.Attribute("InvTypeCode"));
        Assert.Equal("2", (string?)inv.Descendants().First(node => node.Name.LocalName == "InvCount").Attribute("Count"));

        var ratesDoc = XDocument.Parse(rateXml);
        Assert.Equal("OTA_HotelRateAmountNotifRQ", ratesDoc.Root!.Name.LocalName);
        var amounts = ratesDoc.Descendants().Where(node => node.Name.LocalName == "BaseByGuestAmt").ToList();
        Assert.Contains(amounts, row => (string?)row.Attribute("NumberOfGuests") == "1" && (string?)row.Attribute("AmountAfterTax") == "100.00");
        Assert.Contains(amounts, row => (string?)row.Attribute("NumberOfGuests") == "2" && (string?)row.Attribute("AmountAfterTax") == "110.00");
        Assert.Equal("rate-202", (string?)ratesDoc.Descendants().First(node => node.Name.LocalName == "StatusApplicationControl").Attribute("RatePlanCode"));
        Assert.Equal(110, HostBookingXml.NightAmount(100, 2, 10));

        var availDoc = XDocument.Parse(avail);
        Assert.Equal("OTA_HotelAvailNotifRQ", availDoc.Root!.Name.LocalName);
        Assert.Contains(availDoc.Descendants().Where(node => node.Name.LocalName == "LengthOfStay"),
            node => (string?)node.Attribute("MinMaxMessageType") == "SetMinLOS" && (string?)node.Attribute("Time") == "2");
        Assert.Contains(availDoc.Descendants().Where(node => node.Name.LocalName == "RestrictionStatus"),
            node => (string?)node.Attribute("Restriction") == "Master" && (string?)node.Attribute("Status") == "Open");
    }

    [Fact]
    public void Availability_marks_closed_and_cta_nights()
    {
        var (target, availability, rates) = Sample();
        availability.Snapshot.Sets[0].Offers[0].Nights[1].Published = 0;
        rates.OfferRates[0].ArrivalDaysMask = 1;
        var xml = HostBookingXml.BuildAvailability(target, availability, rates, DateTimeOffset.UtcNow);
        AssertWellFormed(xml);
        var doc = XDocument.Parse(xml);
        var statuses = doc.Descendants().Where(node => node.Name.LocalName == "RestrictionStatus" && (string?)node.Attribute("Restriction") == "Master")
            .Select(node => (string?)node.Attribute("Status"))
            .ToList();
        Assert.Contains("Open", statuses);
        Assert.Contains("Close", statuses);
        Assert.Contains(doc.Descendants().Where(node => node.Name.LocalName == "RestrictionStatus"),
            node => (string?)node.Attribute("Restriction") == "Arrival" && (string?)node.Attribute("Status") == "Close");
    }

    [Fact]
    public void Large_horizon_chunks_stay_under_the_limit()
    {
        var (target, availability, rates) = Sample(nights: 365, varyPrice: true);
        var messages = HostBookingXml.BuildAll(target, availability, rates, DateTimeOffset.UtcNow, maxBytes: 2500);
        Assert.True(messages.Count > 3, "expected chunked inventory, rates, and availability");
        foreach (var message in messages)
        {
            AssertWellFormed(message.Xml);
            Assert.True(System.Text.Encoding.UTF8.GetByteCount(message.Xml) < HostBookingXml.MaxMessageBytes, message.Kind);
        }
    }

    [Fact]
    public void Xml_errors_faults_and_http_failures_are_rejected()
    {
        Assert.False(HostBookingXml.ReadResponse(200, "<OTA_HotelInvCountNotifRS><Errors><Error>bad hotel</Error></Errors></OTA_HotelInvCountNotifRS>").Accepted);
        Assert.False(HostBookingXml.ReadResponse(200, "<fault><faultstring>denied</faultstring></fault>").Accepted);
        Assert.False(HostBookingXml.ReadResponse(500, "<ok/>").Accepted);
        Assert.True(HostBookingXml.ReadResponse(200, "<OTA_HotelInvCountNotifRS><Success/></OTA_HotelInvCountNotifRS>").Accepted);
    }

    [Fact]
    public void Reservation_xml_parses_new_modified_and_cancelled()
    {
        var (target, _, _) = Sample();
        var created = HostBookingXml.ParseReservations(ReservationXml("Commit", "OTA_HotelResNotifRQ", "HotelReservation"), target);
        Assert.Single(created);
        Assert.Equal("381239012", created[0].BookingReference);
        Assert.Equal(HostBookingEvents.New, created[0].Event);
        Assert.Equal("Rossi", created[0].LastName);
        Assert.Equal("Ada", created[0].FirstName);
        Assert.Equal("ada@example.test", created[0].Email);
        Assert.Equal("555-0100", created[0].Phone);
        Assert.Equal("2026-07-01", created[0].Arrival);
        Assert.Equal("2026-07-04", created[0].Departure);
        Assert.Equal("type-1", created[0].RoomTypeId);
        Assert.Equal("offer-1", created[0].OfferId);
        Assert.Equal(2, created[0].Guests);
        Assert.Equal(330, created[0].Amount);
        Assert.Equal("EUR", created[0].Currency);
        Assert.Contains("Late arrival", created[0].Notes);

        var modified = HostBookingXml.ParseReservations(ReservationXml("Modify", "OTA_HotelResModifyNotifRQ", "HotelResModify"), target);
        Assert.Equal(HostBookingEvents.Modified, modified[0].Event);

        var cancelled = HostBookingXml.ParseReservations(ReservationXml("Cancel", "OTA_HotelResModifyNotifRQ", "HotelResModify"), target);
        Assert.Equal(HostBookingEvents.Cancelled, cancelled[0].Event);
    }

    [Fact]
    public void Payment_card_details_are_not_copied_from_the_reservation()
    {
        var (target, _, _) = Sample();
        var xml = ReservationXml("Commit", "OTA_HotelResNotifRQ", "HotelReservation")
            .Replace("</Customer>", """
                              <Email>ada@example.test</Email>
                            </Customer>
                            <PaymentCard CardNumber="4111111111111111" SeriesCode="123" ExpireDate="1228">
                              <CardHolderName>Ada Rossi</CardHolderName>
                            </PaymentCard>
                """);
        var parsed = HostBookingXml.ParseReservations(xml, target);
        Assert.Single(parsed);
        Assert.True(parsed[0].HasPaymentGuarantee);
        Assert.DoesNotContain("4111111111111111", parsed[0].Notes ?? "");
        Assert.DoesNotContain("SeriesCode", parsed[0].Notes ?? "");
        var roundTrip = System.Text.Json.JsonSerializer.Serialize(parsed[0]);
        Assert.DoesNotContain("4111111111111111", roundTrip);
        Assert.DoesNotContain("CardNumber", roundTrip);
    }

    [Fact]
    public void No_show_report_names_the_reservation_and_the_room_when_needed()
    {
        var whole = HostBookingXml.BuildNoShowReport("381239012", null, waivedFees: false);
        AssertWellFormed(whole);
        Assert.Contains("<reservation_id>381239012</reservation_id>", whole);
        Assert.Contains("is_no_show", whole);
        Assert.DoesNotContain("4111111111111111", whole);

        var room = HostBookingXml.BuildNoShowReport("381239012", "room-a", waivedFees: true);
        AssertWellFormed(room);
        Assert.Contains("roomreservation_id=\"room-a\"", room);
        Assert.Contains("waived_fees=\"yes\"", room);

        var card = HostBookingXml.BuildInvalidCardReport("381239012");
        AssertWellFormed(card);
        Assert.Contains("cc_is_invalid", card);
        Assert.DoesNotContain("CardNumber", card);
    }

    [Fact]
    public void Multi_room_reservation_keeps_every_room_and_uses_the_booking_reference_as_the_group()
    {
        var (target, _, _) = Sample();
        var parsed = HostBookingXml.ParseReservations(MultiRoomXml("381239012", "room-a"), target);
        Assert.Single(parsed);
        Assert.Equal("381239012", parsed[0].BookingReference);
        Assert.Equal("381239012", parsed[0].GroupCode);
        Assert.Equal("Rossi", parsed[0].GroupName);
        Assert.Equal(2, parsed[0].Rooms.Count);
        Assert.Equal(1, parsed[0].Rooms[0].Index);
        Assert.Equal(2, parsed[0].Rooms[1].Index);
        Assert.Equal("type-1", parsed[0].Rooms[0].RoomTypeId);
        Assert.Equal("type-1", parsed[0].Rooms[1].RoomTypeId);
    }

    [Fact]
    public void Multi_room_reservation_without_a_booking_reference_uses_the_first_room_reference()
    {
        var (target, _, _) = Sample();
        var parsed = HostBookingXml.ParseReservations(MultiRoomXml(null, "room-a"), target);
        Assert.Equal("room-a", parsed[0].BookingReference);
        Assert.Equal("room-a", parsed[0].GroupCode);
        Assert.Equal(2, parsed[0].Rooms.Count);
    }

    private static void AssertWellFormed(string xml)
    {
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", xml);
        Assert.True(HostBookingXml.TryValidate(xml, out var error), error);
        Assert.NotNull(XDocument.Parse(xml).Root);
    }

    internal static (HostBookingTarget Target, HostCachedAvailability Availability, HostCachedRates Rates) Sample(int nights = 3, bool varyPrice = false)
    {
        var from = new DateOnly(2026, 7, 1);
        var target = new HostBookingTarget
        {
            HotelId = "hotel",
            ChannelId = "stand-in",
            BookingHotelId = "bdc-hotel-1",
            Username = "machine-account",
            BaseUrl = "https://supply-xml.booking.com",
            SecureBaseUrl = "https://secure-supply-xml.booking.com",
            CurrencyCode = "EUR",
            HorizonDays = 370,
            RoomTypeMap = new Dictionary<string, string> { ["type-1"] = "room-101" },
            RatePlanMap = new Dictionary<string, string> { ["offer-1"] = "rate-202" },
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

    internal static string MultiRoomXml(string? reservationReference, string firstRoomReference)
    {
        var reservationId = string.IsNullOrWhiteSpace(reservationReference)
            ? ""
            : $"""
                    <HotelReservationIDs>
                      <HotelReservationID ResID_Type="14" ResID_Value="{reservationReference}"/>
                    </HotelReservationIDs>
              """;
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <OTA_HotelResNotifRQ xmlns="http://www.opentravel.org/OTA/2003/05" Version="1.0">
              <HotelReservations>
                <HotelReservation ResStatus="Commit">
                  <RoomStays>
                    <RoomStay>
                      <RoomTypes><RoomType RoomTypeCode="room-101"/></RoomTypes>
                      <RatePlans><RatePlan RatePlanCode="rate-202"/></RatePlans>
                      <GuestCounts><GuestCount AgeQualifyingCode="10" Count="2"/></GuestCounts>
                      <TimeSpan Start="2026-07-01" End="2026-07-04"/>
                      <HotelReservationIDs>
                        <HotelReservationID ResID_Type="14" ResID_Value="{firstRoomReference}"/>
                      </HotelReservationIDs>
                    </RoomStay>
                    <RoomStay>
                      <RoomTypes><RoomType RoomTypeCode="room-101"/></RoomTypes>
                      <RatePlans><RatePlan RatePlanCode="rate-202"/></RatePlans>
                      <GuestCounts><GuestCount AgeQualifyingCode="10" Count="1"/></GuestCounts>
                      <TimeSpan Start="2026-07-01" End="2026-07-04"/>
                      <HotelReservationIDs>
                        <HotelReservationID ResID_Type="14" ResID_Value="room-b"/>
                      </HotelReservationIDs>
                    </RoomStay>
                  </RoomStays>
                  <ResGuests>
                    <ResGuest>
                      <Profiles>
                        <ProfileInfo>
                          <Profile>
                            <Customer>
                              <PersonName>
                                <GivenName>Ada</GivenName>
                                <Surname>Rossi</Surname>
                              </PersonName>
                            </Customer>
                          </Profile>
                        </ProfileInfo>
                      </Profiles>
                    </ResGuest>
                  </ResGuests>
                  <ResGlobalInfo>
                    {reservationId}
                  </ResGlobalInfo>
                </HotelReservation>
              </HotelReservations>
            </OTA_HotelResNotifRQ>
            """;
    }

    internal static string ReservationXml(string status, string root, string reservationElement)
        => $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <{root} xmlns="http://www.opentravel.org/OTA/2003/05" Version="1.0">
              <HotelReservations>
                <{reservationElement} ResStatus="{status}">
                  <RoomStays>
                    <RoomStay>
                      <RoomTypes><RoomType RoomTypeCode="room-101"/></RoomTypes>
                      <RatePlans><RatePlan RatePlanCode="rate-202"/></RatePlans>
                      <GuestCounts><GuestCount AgeQualifyingCode="10" Count="2"/></GuestCounts>
                      <TimeSpan Start="2026-07-01" End="2026-07-04"/>
                      <Total AmountAfterTax="330.00" CurrencyCode="EUR"/>
                    </RoomStay>
                  </RoomStays>
                  <ResGuests>
                    <ResGuest>
                      <Profiles>
                        <ProfileInfo>
                          <Profile>
                            <Customer>
                              <PersonName>
                                <GivenName>Ada</GivenName>
                                <Surname>Rossi</Surname>
                              </PersonName>
                              <Email>ada@example.test</Email>
                              <Telephone PhoneNumber="555-0100"/>
                            </Customer>
                          </Profile>
                        </ProfileInfo>
                      </Profiles>
                    </ResGuest>
                  </ResGuests>
                  <ResGlobalInfo>
                    <HotelReservationIDs>
                      <HotelReservationID ResID_Type="14" ResID_Value="381239012"/>
                    </HotelReservationIDs>
                    <Comments><Comment><Text>Late arrival</Text></Comment></Comments>
                  </ResGlobalInfo>
                </{reservationElement}>
              </HotelReservations>
            </{root}>
            """;
}
