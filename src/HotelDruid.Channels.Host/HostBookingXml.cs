using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Booking.com Connectivity OTA 2003B XML. Messages are UTF-8.
/// Consecutive identical nights are coalesced into Start/End ranges.
/// Nightly amounts match HostQuote: room price plus PricePerPerson per extra guest.
/// </summary>
public static class HostBookingXml
{
    public const int MaxMessageBytes = 5 * 1024 * 1024;
    public const string OtaNamespace = "http://www.opentravel.org/OTA/2003/05";
    public const string InvCountPath = "/hotels/ota/OTA_HotelInvCountNotif";
    public const string RateAmountPath = "/hotels/ota/OTA_HotelRateAmountNotif";
    public const string AvailPath = "/hotels/ota/OTA_HotelAvailNotif";
    public const string ResNotifPath = "/hotels/ota/OTA_HotelResNotif";
    public const string ResModifyPath = "/hotels/ota/OTA_HotelResModifyNotif";
    public const string ReportingPath = "/hotels/xml/reporting";

    public static IReadOnlyList<HostBookingMessage> BuildAll(
        HostBookingTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now,
        int maxBytes = MaxMessageBytes)
    {
        var messages = new List<HostBookingMessage>();
        messages.AddRange(Chunk(BuildInventory(target, availability, now), "inventory", InvCountPath, maxBytes));
        messages.AddRange(Chunk(BuildRates(target, rates, now), "rates", RateAmountPath, maxBytes));
        messages.AddRange(Chunk(BuildAvailability(target, availability, rates, now), "availability", AvailPath, maxBytes));
        return messages;
    }

    public static string BuildInventory(HostBookingTarget target, HostCachedAvailability availability, DateTimeOffset now)
    {
        var xml = OtaOpen("OTA_HotelInvCountNotifRQ", target, now);
        xml.Append("<Inventories HotelCode=\"").Append(Esc(HotelCode(target))).Append("\">");
        foreach (var range in InventoryRanges(target, availability, now))
        {
            xml.Append("<Inventory>");
            xml.Append("<StatusApplicationControl Start=\"").Append(range.Start).Append("\" End=\"").Append(range.End)
                .Append("\" InvTypeCode=\"").Append(Esc(range.RoomTypeId)).Append("\"/>");
            xml.Append("<InvCounts><InvCount CountType=\"2\" Count=\"").Append(range.Count).Append("\"/></InvCounts>");
            xml.Append("</Inventory>");
        }
        xml.Append("</Inventories></OTA_HotelInvCountNotifRQ>");
        return xml.ToString();
    }

    public static string BuildRates(HostBookingTarget target, HostCachedRates rates, DateTimeOffset now)
    {
        var currency = Currency(target, rates);
        var xml = OtaOpen("OTA_HotelRateAmountNotifRQ", target, now);
        xml.Append("<RateAmountMessages HotelCode=\"").Append(Esc(HotelCode(target))).Append("\">");
        foreach (var range in RateRanges(target, rates, now))
        {
            xml.Append("<RateAmountMessage>");
            xml.Append("<StatusApplicationControl Start=\"").Append(range.Start).Append("\" End=\"").Append(range.End)
                .Append("\" InvTypeCode=\"").Append(Esc(range.RoomTypeId))
                .Append("\" RatePlanCode=\"").Append(Esc(range.OfferId)).Append("\"/>");
            xml.Append("<Rates><Rate><BaseByGuestAmts>");
            foreach (var amount in range.Amounts)
            {
                xml.Append("<BaseByGuestAmt AmountAfterTax=\"").Append(Money(amount.Amount))
                    .Append("\" CurrencyCode=\"").Append(Esc(currency))
                    .Append("\" NumberOfGuests=\"").Append(amount.Guests).Append("\"/>");
            }
            xml.Append("</BaseByGuestAmts></Rate></Rates></RateAmountMessage>");
        }
        xml.Append("</RateAmountMessages></OTA_HotelRateAmountNotifRQ>");
        return xml.ToString();
    }

    public static string BuildAvailability(
        HostBookingTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now)
    {
        var xml = OtaOpen("OTA_HotelAvailNotifRQ", target, now);
        xml.Append("<AvailStatusMessages HotelCode=\"").Append(Esc(HotelCode(target))).Append("\">");
        foreach (var range in AvailRanges(target, availability, rates, now))
        {
            xml.Append("<AvailStatusMessage BookingLimit=\"").Append(range.Count).Append("\">");
            xml.Append("<StatusApplicationControl Start=\"").Append(range.Start).Append("\" End=\"").Append(range.End)
                .Append("\" InvTypeCode=\"").Append(Esc(range.RoomTypeId))
                .Append("\" RatePlanCode=\"").Append(Esc(range.OfferId)).Append("\"/>");
            if (range.MinNights is > 0 || range.MaxNights is > 0)
            {
                xml.Append("<LengthsOfStay>");
                if (range.MinNights is > 0)
                    xml.Append("<LengthOfStay Time=\"").Append(range.MinNights.Value).Append("\" TimeUnit=\"Day\" MinMaxMessageType=\"SetMinLOS\"/>");
                if (range.MaxNights is > 0)
                    xml.Append("<LengthOfStay Time=\"").Append(range.MaxNights.Value).Append("\" TimeUnit=\"Day\" MinMaxMessageType=\"SetMaxLOS\"/>");
                xml.Append("</LengthsOfStay>");
            }
            xml.Append("<RestrictionStatus Status=\"").Append(range.Open ? "Open" : "Close").Append("\" Restriction=\"Master\"/>");
            xml.Append("<RestrictionStatus Status=\"").Append(range.ArrivalClosed ? "Close" : "Open").Append("\" Restriction=\"Arrival\"/>");
            if (range.DepartureClosed)
                xml.Append("<RestrictionStatus Status=\"Close\" Restriction=\"Departure\"/>");
            xml.Append("</AvailStatusMessage>");
        }
        xml.Append("</AvailStatusMessages></OTA_HotelAvailNotifRQ>");
        return xml.ToString();
    }

    public static string BuildRetrieve(HostBookingTarget target, DateTimeOffset now, bool modifications)
    {
        var root = modifications ? "OTA_HotelResModifyNotifRQ" : "OTA_HotelResNotifRQ";
        var xml = OtaOpen(root, target, now);
        xml.Append("<HotelReservations HotelCode=\"").Append(Esc(HotelCode(target))).Append("\"/>");
        xml.Append("</").Append(root).Append('>');
        return xml.ToString();
    }

    public static string BuildAck(HostBookingTarget target, HostBookingReservation reservation, DateTimeOffset now)
    {
        var root = string.Equals(reservation.Event, HostBookingEvents.New, StringComparison.OrdinalIgnoreCase)
            ? "OTA_HotelResNotifRS"
            : "OTA_HotelResModifyNotifRS";
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append('<').Append(root)
            .Append(" xmlns=\"").Append(OtaNamespace).Append('"')
            .Append(" TimeStamp=\"").Append(Stamp(now)).Append('"')
            .Append(" Version=\"1.0\" Target=\"").Append(target.DryRun ? "Test" : "Production").Append("\">");
        xml.Append("<Success/>");
        xml.Append("<HotelReservations><HotelReservation><ResGlobalInfo><HotelReservationIDs>");
        xml.Append("<HotelReservationID ResID_Type=\"14\" ResID_Value=\"").Append(Esc(reservation.BookingReference)).Append("\"/>");
        xml.Append("</HotelReservationIDs></ResGlobalInfo></HotelReservation></HotelReservations>");
        xml.Append("</").Append(root).Append('>');
        return xml.ToString();
    }

    public static string BuildNoShowReport(string reservationId, string? roomReservationId, bool waivedFees)
    {
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append("<request>");
        xml.Append("<reservation_id>").Append(Esc(reservationId)).Append("</reservation_id>");
        if (string.IsNullOrWhiteSpace(roomReservationId)
            || string.Equals(roomReservationId.Trim(), reservationId.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            xml.Append("<report waived_fees=\"").Append(waivedFees ? "yes" : "no").Append("\">is_no_show</report>");
        }
        else
        {
            xml.Append("<report><is_no_show roomreservation_id=\"").Append(Esc(roomReservationId.Trim()))
                .Append("\" waived_fees=\"").Append(waivedFees ? "yes" : "no").Append("\"/></report>");
        }
        xml.Append("</request>");
        return xml.ToString();
    }

    public static string BuildInvalidCardReport(string reservationId)
    {
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append("<request>");
        xml.Append("<reservation_id>").Append(Esc(reservationId)).Append("</reservation_id>");
        xml.Append("<report>cc_is_invalid</report>");
        xml.Append("</request>");
        return xml.ToString();
    }

    public static string PayloadHash(IEnumerable<HostBookingMessage> messages)
    {
        var canonical = new StringBuilder();
        foreach (var message in messages)
        {
            canonical.Append(message.Kind).Append('\n');
            canonical.Append(StripVolatile(message.Xml)).Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical.ToString()))).ToLowerInvariant();
    }

    public static bool TryValidate(string xml, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(xml))
        {
            error = "xml-empty";
            return false;
        }

        var bytes = Encoding.UTF8.GetByteCount(xml);
        if (bytes > MaxMessageBytes)
        {
            error = "xml-too-large";
            return false;
        }

        try
        {
            var document = XDocument.Parse(xml, LoadOptions.None);
            if (document.Root is null)
            {
                error = "xml-root-missing";
                return false;
            }
            return true;
        }
        catch (XmlException ex)
        {
            error = "xml-invalid:" + ex.Message;
            return false;
        }
    }

    public static (bool Accepted, string? Error) ReadResponse(int statusCode, string? body)
    {
        if (statusCode < 200 || statusCode >= 300)
            return (false, "http-" + statusCode);

        if (string.IsNullOrWhiteSpace(body))
            return (true, null);

        try
        {
            var document = XDocument.Parse(body, LoadOptions.None);
            var errors = document.Descendants().Where(node =>
                node.Name.LocalName is "Errors" or "Error" or "Issues" or "Issue" or "fault" or "Fault" or "faultstring" or "Faultstring").ToList();
            if (errors.Count > 0)
            {
                var text = string.Join("; ", errors.Select(node => node.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Take(4));
                return (false, string.IsNullOrWhiteSpace(text) ? "xml-errors" : text);
            }
            return (true, null);
        }
        catch (XmlException)
        {
            return (false, "xml-response-invalid");
        }
    }

    public static IReadOnlyList<HostBookingReservation> ParseReservations(string xml, HostBookingTarget target)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return [];
        var document = XDocument.Parse(xml, LoadOptions.None);
        var rows = new List<HostBookingReservation>();
        foreach (var node in document.Descendants().Where(item =>
            item.Name.LocalName is "HotelReservation" or "HotelResModify"))
        {
            var parsed = ParseOne(node, target);
            if (parsed is not null)
                rows.Add(parsed);
        }
        return rows;
    }

    public static double NightAmount(double roomPrice, int guests, double? pricePerPerson)
        => ChannelDailyRates.StayTotal([new ChannelNightRate { Price = roomPrice }], guests, pricePerPerson);

    public static string MapRoomType(HostBookingTarget target, string roomTypeId)
        => Map(target.RoomTypeMap, roomTypeId);

    public static string MapRatePlan(HostBookingTarget target, string offerId)
        => Map(target.RatePlanMap, offerId);

    public static string ReverseRoomType(HostBookingTarget target, string? bookingRoomTypeId)
        => Reverse(target.RoomTypeMap, bookingRoomTypeId);

    public static string ReverseRatePlan(HostBookingTarget target, string? bookingRatePlanId)
        => Reverse(target.RatePlanMap, bookingRatePlanId);

    private static HostBookingReservation? ParseOne(XElement node, HostBookingTarget target)
    {
        var rooms = ParseRooms(node, target);
        var reservationReference = ReservationReference(node);
        var firstRoomReference = rooms.Select(room => room.BookingReference).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        var reference = ChannelReservationRules.GroupKey(reservationReference, firstRoomReference);
        if (string.IsNullOrWhiteSpace(reference))
            reference = FirstValue(node, "HotelReservationID", "ResID_Value")
                ?? FirstValue(node, "UniqueID", "ID")
                ?? Attr(node, "ResID")
                ?? "";
        if (string.IsNullOrWhiteSpace(reference))
            return null;

        var status = Attr(node, "ResStatus") ?? ChildValue(node, "ResStatus") ?? "";
        var ev = EventOf(node, status);
        var first = rooms.FirstOrDefault();
        var start = first?.Arrival ?? FirstValue(node, "TimeSpan", "Start") ?? FirstValue(node, "TimeSpan", "StartDate") ?? "";
        var end = first?.Departure ?? FirstValue(node, "TimeSpan", "End") ?? FirstValue(node, "TimeSpan", "EndDate") ?? "";
        var bookingRoom = first?.BookingRoomTypeId ?? FirstValue(node, "RoomType", "RoomTypeCode") ?? FirstValue(node, "RoomType", "InvTypeCode");
        var bookingRate = first?.BookingRatePlanId ?? FirstValue(node, "RatePlan", "RatePlanCode");
        var guests = first?.Guests ?? GuestCount(node);
        var amountText = FirstValue(node, "Total", "AmountAfterTax") ?? FirstValue(node, "Total", "AmountBeforeTax");
        double? amount = double.TryParse(amountText, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsedAmount)
            ? parsedAmount
            : null;
        var notes = string.Join(" ", node.Descendants().Where(item => item.Name.LocalName is "Text" or "Comment")
            .Where(item => !InsidePaymentCard(item))
            .Select(item => item.Value.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Take(4));
        var lastName = FirstDescendantValue(node, "Surname") ?? FirstDescendantValue(node, "LastName");
        var group = rooms.Count > 1;

        return new HostBookingReservation
        {
            BookingReference = reference.Trim(),
            Event = ev,
            Arrival = DateOnly.TryParse(start, out var arrival) ? arrival.ToString("yyyy-MM-dd") : start,
            Departure = DateOnly.TryParse(end, out var departure) ? departure.ToString("yyyy-MM-dd") : end,
            LastName = lastName,
            FirstName = FirstDescendantValue(node, "GivenName") ?? FirstDescendantValue(node, "FirstName"),
            Email = FirstDescendantValue(node, "Email"),
            Phone = FirstValue(node, "Telephone", "PhoneNumber") ?? FirstDescendantValue(node, "Telephone"),
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes,
            Guests = guests,
            BookingRoomTypeId = bookingRoom,
            BookingRatePlanId = bookingRate,
            RoomTypeId = first?.RoomTypeId ?? ReverseRoomType(target, bookingRoom),
            OfferId = first?.OfferId ?? ReverseRatePlan(target, bookingRate),
            Amount = amount,
            Currency = FirstValue(node, "Total", "CurrencyCode"),
            HasPaymentGuarantee = HasPaymentCard(node),
            Status = status,
            GroupCode = group ? reference.Trim() : null,
            GroupName = group ? (string.IsNullOrWhiteSpace(lastName) ? reference.Trim() : lastName.Trim()) : null,
            Rooms = rooms
        };
    }

    private static string? ReservationReference(XElement node)
    {
        var global = node.Descendants().FirstOrDefault(item => item.Name.LocalName == "ResGlobalInfo");
        if (global is not null)
        {
            var value = FirstValue(global, "HotelReservationID", "ResID_Value")
                ?? FirstValue(global, "UniqueID", "ID");
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }

        return Attr(node, "ResID");
    }

    private static List<HostBookingRoomStay> ParseRooms(XElement node, HostBookingTarget target)
    {
        var rooms = new List<HostBookingRoomStay>();
        var index = 1;
        foreach (var stay in node.Descendants().Where(item => item.Name.LocalName == "RoomStay"))
        {
            var units = 1;
            if (int.TryParse(Attr(stay, "NumberOfUnits"), out var parsedUnits) && parsedUnits > 1)
                units = parsedUnits;
            var start = FirstValue(stay, "TimeSpan", "Start") ?? FirstValue(stay, "TimeSpan", "StartDate") ?? "";
            var end = FirstValue(stay, "TimeSpan", "End") ?? FirstValue(stay, "TimeSpan", "EndDate") ?? "";
            var bookingRoom = FirstValue(stay, "RoomType", "RoomTypeCode") ?? FirstValue(stay, "RoomType", "InvTypeCode");
            var bookingRate = FirstValue(stay, "RatePlan", "RatePlanCode");
            var roomReference = FirstValue(stay, "HotelReservationID", "ResID_Value")
                ?? FirstValue(stay, "UniqueID", "ID")
                ?? Attr(stay, "IndexNumber");
            var guests = GuestCount(stay);
            for (var unit = 0; unit < units; unit++)
            {
                rooms.Add(new HostBookingRoomStay
                {
                    Index = index++,
                    BookingReference = string.IsNullOrWhiteSpace(roomReference) ? null : roomReference.Trim(),
                    Arrival = DateOnly.TryParse(start, out var arrival) ? arrival.ToString("yyyy-MM-dd") : start,
                    Departure = DateOnly.TryParse(end, out var departure) ? departure.ToString("yyyy-MM-dd") : end,
                    Guests = guests,
                    BookingRoomTypeId = bookingRoom,
                    BookingRatePlanId = bookingRate,
                    RoomTypeId = ReverseRoomType(target, bookingRoom),
                    OfferId = ReverseRatePlan(target, bookingRate)
                });
            }
        }

        return rooms;
    }

    private static string EventOf(XElement node, string status)
    {
        if (IsCancel(status))
            return HostBookingEvents.Cancelled;
        if (node.Name.LocalName == "HotelResModify"
            || node.Ancestors().Any(item => item.Name.LocalName is "HotelResModifies" or "OTA_HotelResModifyNotifRQ" or "OTA_HotelResModifyNotifRS")
            || status.Contains("Modify", StringComparison.OrdinalIgnoreCase))
            return HostBookingEvents.Modified;
        return HostBookingEvents.New;
    }

    private static bool IsCancel(string status)
        => status.Contains("Cancel", StringComparison.OrdinalIgnoreCase);

    private static int GuestCount(XElement node)
    {
        var total = 0;
        foreach (var guest in node.Descendants().Where(item => item.Name.LocalName == "GuestCount"))
        {
            if (int.TryParse(Attr(guest, "Count"), out var count) && count > 0)
                total += count;
        }
        return total > 0 ? total : 1;
    }

    private static StringBuilder OtaOpen(string root, HostBookingTarget target, DateTimeOffset now)
    {
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append('<').Append(root)
            .Append(" xmlns=\"").Append(OtaNamespace).Append('"')
            .Append(" EchoToken=\"").Append(Esc(Guid.NewGuid().ToString("N"))).Append('"')
            .Append(" TimeStamp=\"").Append(Stamp(now)).Append('"')
            .Append(" Version=\"1.0\" Target=\"").Append(target.DryRun ? "Test" : "Production").Append("\">");
        xml.Append("<POS><Source><RequestorID ID=\"").Append(Esc(Requestor(target))).Append("\" Type=\"22\"/></Source></POS>");
        return xml;
    }

    private static IEnumerable<HostBookingMessage> Chunk(string xml, string kind, string path, int maxBytes)
    {
        if (Encoding.UTF8.GetByteCount(xml) <= maxBytes)
        {
            yield return new HostBookingMessage { Kind = kind, Path = path, Xml = xml };
            yield break;
        }

        foreach (var part in SplitRepeating(xml, maxBytes, "Inventory", "RateAmountMessage", "AvailStatusMessage"))
            yield return new HostBookingMessage { Kind = kind, Path = path, Xml = part };
    }

    private static IEnumerable<string> SplitRepeating(string xml, int maxBytes, params string[] childNames)
    {
        var document = XDocument.Parse(xml);
        var root = document.Root ?? throw new InvalidOperationException("xml-root-missing");
        var children = root.Descendants().Where(node => childNames.Contains(node.Name.LocalName)).ToList();
        if (children.Count <= 1)
        {
            yield return xml;
            yield break;
        }

        var batch = new List<int>();
        for (var i = 0; i < children.Count; i++)
        {
            batch.Add(i);
            var candidate = Rebuild(document, childNames, batch);
            if (Encoding.UTF8.GetByteCount(candidate) <= maxBytes)
                continue;
            batch.RemoveAt(batch.Count - 1);
            if (batch.Count == 0)
            {
                yield return Rebuild(document, childNames, [i]);
                continue;
            }
            yield return Rebuild(document, childNames, batch);
            batch = [i];
        }

        if (batch.Count > 0)
            yield return Rebuild(document, childNames, batch);
    }

    private static string Rebuild(XDocument original, string[] childNames, List<int> keep)
    {
        var clone = new XDocument(original);
        var names = childNames.ToHashSet(StringComparer.Ordinal);
        var nodes = clone.Descendants().Where(item => names.Contains(item.Name.LocalName)).ToList();
        var keepSet = keep.ToHashSet();
        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            if (!keepSet.Contains(i))
                nodes[i].Remove();
        }
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + clone.Root!.ToString(SaveOptions.DisableFormatting);
    }

    private static List<InvRange> InventoryRanges(HostBookingTarget target, HostCachedAvailability availability, DateTimeOffset now)
    {
        var byType = new Dictionary<string, SortedDictionary<DateOnly, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in availability.Snapshot.Sets)
        {
            foreach (var offer in set.Offers)
            {
                if (string.IsNullOrWhiteSpace(offer.RoomTypeId))
                    continue;
                var roomTypeId = MapRoomType(target, offer.RoomTypeId);
                if (!byType.TryGetValue(roomTypeId, out var nights))
                {
                    nights = new SortedDictionary<DateOnly, int>();
                    byType[roomTypeId] = nights;
                }

                foreach (var night in offer.Nights)
                {
                    if (!DateOnly.TryParse(night.Date, out var day) || !InHorizon(target, availability.From, day))
                        continue;
                    var count = set.Closed ? 0 : Math.Max(0, night.Published);
                    if (!nights.TryGetValue(day, out var current) || count > current)
                        nights[day] = count;
                }
            }
        }

        var ranges = new List<InvRange>();
        foreach (var pair in byType.OrderBy(row => row.Key, StringComparer.OrdinalIgnoreCase))
            ranges.AddRange(Coalesce(pair.Value, pair.Key));
        return ranges;
    }

    private static List<RateRange> RateRanges(HostBookingTarget target, HostCachedRates rates, DateTimeOffset now)
    {
        var ranges = new List<RateRange>();
        var types = rates.RoomTypes.ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var from = rates.OfferRates.SelectMany(row => row.Nights).Select(row => row.Date).Where(date => DateOnly.TryParse(date, out _)).OrderBy(date => date, StringComparer.Ordinal).FirstOrDefault();
        foreach (var rate in rates.OfferRates.OrderBy(row => row.OfferId, StringComparer.OrdinalIgnoreCase))
        {
            types.TryGetValue(rate.RoomTypeId, out var room);
            var maxGuests = room?.MaxGuests is > 0 ? room.MaxGuests.Value : 2;
            var nights = new SortedDictionary<DateOnly, string>();
            var amounts = new Dictionary<DateOnly, List<GuestAmount>>();
            foreach (var night in rate.Nights)
            {
                if (!DateOnly.TryParse(night.Date, out var day) || !InHorizon(target, from, day))
                    continue;
                var row = new List<GuestAmount>();
                for (var guests = 1; guests <= maxGuests; guests++)
                    row.Add(new GuestAmount(guests, NightAmount(night.Price, guests, rate.PricePerPerson)));
                amounts[day] = row;
                nights[day] = string.Join(',', row.Select(item => item.Guests + ":" + Money(item.Amount)));
            }

            DateOnly? start = null;
            DateOnly? end = null;
            string? key = null;
            List<GuestAmount>? current = null;
            var offerId = MapRatePlan(target, rate.OfferId);
            var roomTypeId = MapRoomType(target, rate.RoomTypeId);
            foreach (var night in nights)
            {
                if (start is null)
                {
                    start = night.Key;
                    end = night.Key;
                    key = night.Value;
                    current = amounts[night.Key];
                    continue;
                }

                if (night.Key == end!.Value.AddDays(1) && night.Value == key)
                {
                    end = night.Key;
                    continue;
                }

                ranges.Add(new RateRange(offerId, roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current!));
                start = night.Key;
                end = night.Key;
                key = night.Value;
                current = amounts[night.Key];
            }

            if (start is not null && end is not null && current is not null)
                ranges.Add(new RateRange(offerId, roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current));
        }

        return ranges;
    }

    private static List<AvailRange> AvailRanges(
        HostBookingTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now)
    {
        var restrictions = rates.OfferRates.ToDictionary(row => row.OfferId, StringComparer.OrdinalIgnoreCase);
        var ranges = new List<AvailRange>();
        foreach (var set in availability.Snapshot.Sets)
        {
            foreach (var offer in set.Offers)
            {
                restrictions.TryGetValue(offer.OfferId, out var rate);
                var nights = new SortedDictionary<DateOnly, string>();
                var meta = new Dictionary<DateOnly, AvailNight>();
                foreach (var night in offer.Nights)
                {
                    if (!DateOnly.TryParse(night.Date, out var day) || !InHorizon(target, availability.From, day))
                        continue;
                    var count = set.Closed ? 0 : Math.Max(0, night.Published);
                    var open = count > 0;
                    var arrivalClosed = rate?.ArrivalDaysMask is int mask && mask != 0 && (mask & HostGoogleAriXml.WeekdayBit(day)) == 0;
                    var row = new AvailNight(open, arrivalClosed, false, count, rate?.MinNights, rate?.MaxNights);
                    meta[day] = row;
                    nights[day] = $"{open}|{arrivalClosed}|{count}|{row.MinNights}|{row.MaxNights}";
                }

                DateOnly? start = null;
                DateOnly? end = null;
                string? key = null;
                AvailNight? current = null;
                var offerId = MapRatePlan(target, offer.OfferId);
                var roomTypeId = MapRoomType(target, offer.RoomTypeId);
                foreach (var night in nights)
                {
                    if (start is null)
                    {
                        start = night.Key;
                        end = night.Key;
                        key = night.Value;
                        current = meta[night.Key];
                        continue;
                    }

                    if (night.Key == end!.Value.AddDays(1) && night.Value == key)
                    {
                        end = night.Key;
                        continue;
                    }

                    ranges.Add(new AvailRange(offerId, roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current!.Open, current.ArrivalClosed, current.DepartureClosed, current.Count, current.MinNights, current.MaxNights));
                    start = night.Key;
                    end = night.Key;
                    key = night.Value;
                    current = meta[night.Key];
                }

                if (start is not null && end is not null && current is not null)
                    ranges.Add(new AvailRange(offerId, roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current.Open, current.ArrivalClosed, current.DepartureClosed, current.Count, current.MinNights, current.MaxNights));
            }
        }

        return ranges;
    }

    private static IEnumerable<InvRange> Coalesce(SortedDictionary<DateOnly, int> nights, string roomTypeId)
    {
        DateOnly? start = null;
        DateOnly? end = null;
        int? count = null;
        foreach (var night in nights)
        {
            if (start is null)
            {
                start = night.Key;
                end = night.Key;
                count = night.Value;
                continue;
            }

            if (night.Key == end!.Value.AddDays(1) && night.Value == count)
            {
                end = night.Key;
                continue;
            }

            yield return new InvRange(roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), count!.Value);
            start = night.Key;
            end = night.Key;
            count = night.Value;
        }

        if (start is not null && end is not null && count is not null)
            yield return new InvRange(roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), count.Value);
    }

    private static bool InHorizon(HostBookingTarget target, string? from, DateOnly day)
    {
        var horizon = ChannelHorizonStandards.ClampKnown(target.HorizonDays);
        if (!DateOnly.TryParse(from, out var start))
            return true;
        return day >= start && day < start.AddDays(horizon);
    }

    private static string StripVolatile(string xml)
    {
        try
        {
            var document = XDocument.Parse(xml);
            foreach (var node in document.Descendants())
            {
                node.Attribute("timestamp")?.Remove();
                node.Attribute("TimeStamp")?.Remove();
                node.Attribute("id")?.Remove();
                node.Attribute("EchoToken")?.Remove();
            }
            return document.ToString(SaveOptions.DisableFormatting);
        }
        catch (XmlException)
        {
            return xml;
        }
    }

    private static string HotelCode(HostBookingTarget target)
        => string.IsNullOrWhiteSpace(target.BookingHotelId) ? target.HotelId : target.BookingHotelId.Trim();

    private static string Requestor(HostBookingTarget target)
        => !string.IsNullOrWhiteSpace(target.Username) ? target.Username.Trim() : "hoteldruid";

    private static string Currency(HostBookingTarget target, HostCachedRates rates)
        => !string.IsNullOrWhiteSpace(target.CurrencyCode) ? target.CurrencyCode.Trim()
            : string.IsNullOrWhiteSpace(rates.Currency) ? "EUR" : rates.Currency.Trim();

    private static string Stamp(DateTimeOffset now)
        => now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static string Money(double amount)
        => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Esc(string? value)
        => System.Security.SecurityElement.Escape(value ?? "") ?? "";

    private static string Map(Dictionary<string, string> map, string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return id;
        return map.TryGetValue(id, out var mapped) && !string.IsNullOrWhiteSpace(mapped) ? mapped.Trim() : id;
    }

    private static string Reverse(Dictionary<string, string> map, string? bookingId)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
            return bookingId ?? "";
        foreach (var pair in map)
        {
            if (string.Equals(pair.Value, bookingId, StringComparison.OrdinalIgnoreCase))
                return pair.Key;
        }
        return bookingId.Trim();
    }

    private static string? Attr(XElement node, string name)
        => node.Attributes().FirstOrDefault(item => item.Name.LocalName == name)?.Value;

    private static string? ChildValue(XElement node, string localName)
        => node.Elements().FirstOrDefault(item => item.Name.LocalName == localName)?.Value;

    private static string? FirstDescendantValue(XElement node, string localName)
        => node.Descendants().FirstOrDefault(item => item.Name.LocalName == localName && !InsidePaymentCard(item))?.Value;

    private static bool HasPaymentCard(XElement node)
        => node.Descendants().Any(item => item.Name.LocalName is "PaymentCard" or "Guarantee");

    private static bool InsidePaymentCard(XElement node)
        => node.AncestorsAndSelf().Any(item => item.Name.LocalName is "PaymentCard" or "GuaranteeAccepted" or "PaymentForm");

    private static string? FirstValue(XElement node, string element, string attribute)
    {
        foreach (var item in node.Descendants().Where(row => row.Name.LocalName == element))
        {
            var value = Attr(item, attribute);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }
        return null;
    }

    private sealed record InvRange(string RoomTypeId, string Start, string End, int Count);
    private sealed record GuestAmount(int Guests, double Amount);
    private sealed record RateRange(string OfferId, string RoomTypeId, string Start, string End, List<GuestAmount> Amounts);
    private sealed record AvailNight(bool Open, bool ArrivalClosed, bool DepartureClosed, int Count, int? MinNights, int? MaxNights);
    private sealed record AvailRange(string OfferId, string RoomTypeId, string Start, string End, bool Open, bool ArrivalClosed, bool DepartureClosed, int Count, int? MinNights, int? MaxNights);
}
