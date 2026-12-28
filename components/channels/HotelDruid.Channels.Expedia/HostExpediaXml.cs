using System.Text;
using System.Xml.Linq;
using HotelDruid.Channels;
using HotelDruid.Channels.OtaXml;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Expedia ARI XML. Only offers the hotel enabled on the Expedia channel set
/// are published. A rate-plan map with rows keeps only those mapped offers.
/// Nightly amounts match HostQuote.
/// </summary>
public static class HostExpediaXml
{
    public const int MaxMessageBytes = OtaXmlCodec.MaxMessageBytes;
    public const string InvCountPath = "/eqc/ar/inv";
    public const string RateAmountPath = "/eqc/ar/rate";
    public const string AvailPath = "/eqc/ar/avail";
    public const string BookingRetrievalPath = "/eqc/br";
    public const string BookingConfirmPath = "/eqc/bc";

    public static IReadOnlyList<HostExpediaMessage> BuildAll(
        HostExpediaTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now)
    {
        return
        [
            new() { Kind = "inventory", Path = InvCountPath, Xml = BuildInventory(target, availability, rates, now) },
            new() { Kind = "rates", Path = RateAmountPath, Xml = BuildRates(target, availability, rates, now) },
            new() { Kind = "availability", Path = AvailPath, Xml = BuildAvailability(target, availability, rates, now) }
        ];
    }

    public static string BuildInventory(
        HostExpediaTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now)
    {
        var xml = Open("OTA_HotelInvCountNotifRQ", target, now);
        xml.Append("<Inventories HotelCode=\"").Append(Esc(HotelCode(target))).Append("\">");
        foreach (var range in InventoryRanges(target, availability, rates))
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

    public static string BuildRates(
        HostExpediaTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now)
    {
        var currency = string.IsNullOrWhiteSpace(target.CurrencyCode) ? rates.Currency : target.CurrencyCode;
        var xml = Open("OTA_HotelRateAmountNotifRQ", target, now);
        xml.Append("<RateAmountMessages HotelCode=\"").Append(Esc(HotelCode(target))).Append("\">");
        foreach (var range in RateRanges(target, availability, rates))
        {
            xml.Append("<RateAmountMessage>");
            xml.Append("<StatusApplicationControl Start=\"").Append(range.Start).Append("\" End=\"").Append(range.End)
                .Append("\" InvTypeCode=\"").Append(Esc(range.RoomTypeId))
                .Append("\" RatePlanCode=\"").Append(Esc(range.RatePlanId)).Append("\"/>");
            xml.Append("<Rates><Rate><BaseByGuestAmts>");
            foreach (var amount in range.Amounts)
            {
                xml.Append("<BaseByGuestAmt AmountAfterTax=\"").Append(OtaXmlCodec.Money(amount.Amount))
                    .Append("\" CurrencyCode=\"").Append(Esc(currency))
                    .Append("\" NumberOfGuests=\"").Append(amount.Guests).Append("\"/>");
            }
            xml.Append("</BaseByGuestAmts></Rate></Rates></RateAmountMessage>");
        }
        xml.Append("</RateAmountMessages></OTA_HotelRateAmountNotifRQ>");
        return xml.ToString();
    }

    public static string BuildAvailability(
        HostExpediaTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now)
    {
        var xml = Open("OTA_HotelAvailNotifRQ", target, now);
        xml.Append("<AvailStatusMessages HotelCode=\"").Append(Esc(HotelCode(target))).Append("\">");
        foreach (var range in AvailabilityRanges(target, availability, rates))
        {
            xml.Append("<AvailStatusMessage>");
            xml.Append("<StatusApplicationControl Start=\"").Append(range.Start).Append("\" End=\"").Append(range.End)
                .Append("\" InvTypeCode=\"").Append(Esc(range.RoomTypeId))
                .Append("\" RatePlanCode=\"").Append(Esc(range.RatePlanId)).Append("\"/>");
            xml.Append("<RestrictionStatus Restriction=\"Master\" Status=\"").Append(range.Open ? "Open" : "Close").Append("\"/>");
            xml.Append("</AvailStatusMessage>");
        }
        xml.Append("</AvailStatusMessages></OTA_HotelAvailNotifRQ>");
        return xml.ToString();
    }

    public static string PayloadHash(IReadOnlyList<HostExpediaMessage> messages)
        => OtaXmlCodec.Hash(string.Join('\n', messages.Select(row => row.Kind + ":" + StripVolatile(row.Xml))));

    public static bool TryValidate(string xml, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(xml))
        {
            error = "xml-empty";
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
        catch (System.Xml.XmlException ex)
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
                node.Name.LocalName is "Errors" or "Error" or "Issues" or "Issue").ToList();
            if (errors.Count > 0)
            {
                var text = string.Join("; ", errors.Select(node => node.Value).Where(value => !string.IsNullOrWhiteSpace(value)).Take(4));
                return (false, string.IsNullOrWhiteSpace(text) ? "xml-errors" : text);
            }
            return (true, null);
        }
        catch (System.Xml.XmlException)
        {
            return (false, "xml-response-invalid");
        }
    }

    public static string BuildRetrieve(HostExpediaTarget target, DateTimeOffset now)
    {
        var xml = Open("OTA_ReadRQ", target, now);
        xml.Append("<ReadRequests><HotelReadRequest HotelCode=\"").Append(Esc(HotelCode(target))).Append("\"/></ReadRequests>");
        xml.Append("</OTA_ReadRQ>");
        return xml.ToString();
    }

    public static string BuildAck(HostExpediaTarget target, HostExpediaReservation reservation, DateTimeOffset now)
    {
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append("<OTA_HotelResNotifRS xmlns=\"").Append(OtaXmlCodec.Namespace).Append('"')
            .Append(" TimeStamp=\"").Append(OtaXmlCodec.Stamp(now)).Append('"')
            .Append(" Version=\"1.0\" Target=\"").Append(target.DryRun ? "Test" : "Production").Append("\">");
        xml.Append("<Success/>");
        xml.Append("<HotelReservations><HotelReservation><ResGlobalInfo><HotelReservationIDs>");
        xml.Append("<HotelReservationID ResID_Type=\"14\" ResID_Value=\"").Append(Esc(reservation.BookingReference)).Append("\"/>");
        xml.Append("</HotelReservationIDs></ResGlobalInfo></HotelReservation></HotelReservations>");
        xml.Append("</OTA_HotelResNotifRS>");
        return xml.ToString();
    }

    public static IReadOnlyList<HostExpediaReservation> ParseReservations(string xml, HostExpediaTarget target)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return [];
        var document = XDocument.Parse(xml, LoadOptions.None);
        var rows = new List<HostExpediaReservation>();
        foreach (var node in document.Descendants().Where(item =>
            item.Name.LocalName is "HotelReservation" or "HotelResModify" or "Booking"))
        {
            var parsed = ParseOne(node, target);
            if (parsed is not null)
                rows.Add(parsed);
        }
        return rows;
    }

    public static double NightAmount(double roomPrice, int guests, double? pricePerPerson)
        => ChannelDailyRates.StayTotal([new ChannelNightRate { Price = roomPrice }], guests, pricePerPerson);

    private static HostExpediaReservation? ParseOne(XElement node, HostExpediaTarget target)
    {
        var reference = Attr(node, "id")
            ?? Attr(node, "ResID")
            ?? FirstValue(node, "HotelReservationID", "ResID_Value")
            ?? FirstValue(node, "UniqueID", "ID")
            ?? "";
        if (string.IsNullOrWhiteSpace(reference))
            return null;

        var status = Attr(node, "ResStatus")
            ?? Attr(node, "type")
            ?? ChildValue(node, "ResStatus")
            ?? "";
        var start = FirstValue(node, "TimeSpan", "Start")
            ?? FirstValue(node, "StayDate", "arrival")
            ?? Attr(node, "arrival")
            ?? "";
        var end = FirstValue(node, "TimeSpan", "End")
            ?? FirstValue(node, "StayDate", "departure")
            ?? Attr(node, "departure")
            ?? "";
        var expediaRoom = FirstValue(node, "RoomType", "RoomTypeCode")
            ?? FirstValue(node, "RoomType", "InvTypeCode")
            ?? Attr(node, "roomTypeID");
        var expediaRate = FirstValue(node, "RatePlan", "RatePlanCode")
            ?? Attr(node, "ratePlanID");
        var guestsText = FirstValue(node, "GuestCount", "Count") ?? Attr(node, "GuestCount");
        var guests = int.TryParse(guestsText, out var parsedGuests) && parsedGuests > 0 ? parsedGuests : 1;
        var notes = string.Join(" ", node.Descendants().Where(item => item.Name.LocalName is "Text" or "Comment")
            .Select(item => item.Value.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Take(4));

        return new HostExpediaReservation
        {
            BookingReference = reference.Trim(),
            Event = EventOf(node, status),
            Arrival = DateOnly.TryParse(start, out var arrival) ? arrival.ToString("yyyy-MM-dd") : start,
            Departure = DateOnly.TryParse(end, out var departure) ? departure.ToString("yyyy-MM-dd") : end,
            Guests = guests,
            RoomTypeId = Reverse(target.RoomTypeMap, expediaRoom),
            OfferId = Reverse(target.RatePlanMap, expediaRate),
            GuestName = FirstDescendantValue(node, "Surname") ?? FirstDescendantValue(node, "LastName") ?? Attr(node, "GuestName"),
            FirstName = FirstDescendantValue(node, "GivenName") ?? FirstDescendantValue(node, "FirstName"),
            GuestEmail = FirstDescendantValue(node, "Email"),
            GuestPhone = FirstValue(node, "Telephone", "PhoneNumber") ?? FirstDescendantValue(node, "Telephone"),
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes,
            RequestType = "reservation"
        };
    }

    private static string EventOf(XElement node, string status)
    {
        var value = (status + " " + node.Name.LocalName).ToLowerInvariant();
        if (value.Contains("cancel", StringComparison.Ordinal))
            return HostExpediaEvents.Cancelled;
        if (value.Contains("modif", StringComparison.Ordinal) || node.Name.LocalName == "HotelResModify")
            return HostExpediaEvents.Modified;
        return HostExpediaEvents.New;
    }

    private static string Reverse(Dictionary<string, string>? map, string? partnerId)
    {
        if (string.IsNullOrWhiteSpace(partnerId))
            return partnerId ?? "";
        if (map is null || map.Count == 0)
            return partnerId;
        foreach (var pair in map)
        {
            if (string.Equals(pair.Value, partnerId, StringComparison.OrdinalIgnoreCase))
                return pair.Key;
        }
        return partnerId;
    }

    private static string? Attr(XElement node, string name)
        => (string?)node.Attribute(name) ?? node.Attributes().FirstOrDefault(item => item.Name.LocalName == name)?.Value;

    private static string? ChildValue(XElement node, string localName)
        => node.Elements().FirstOrDefault(item => item.Name.LocalName == localName)?.Value;

    private static string? FirstValue(XElement node, string localName, string attribute)
        => node.Descendants().FirstOrDefault(item => item.Name.LocalName == localName) is { } found
            ? Attr(found, attribute)
            : null;

    private static string? FirstDescendantValue(XElement node, string localName)
        => node.Descendants().FirstOrDefault(item => item.Name.LocalName == localName)?.Value;

    private static StringBuilder Open(string root, HostExpediaTarget target, DateTimeOffset now)
    {
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append('<').Append(root)
            .Append(" xmlns=\"").Append(OtaXmlCodec.Namespace).Append('"')
            .Append(" TimeStamp=\"").Append(OtaXmlCodec.Stamp(now)).Append('"')
            .Append(" Version=\"1.0\" Target=\"").Append(target.DryRun ? "Test" : "Production").Append("\">");
        return xml;
    }

    private static string HotelCode(HostExpediaTarget target)
        => string.IsNullOrWhiteSpace(target.PropertyId) ? target.HotelId : target.PropertyId;

    private static string Esc(string? value) => OtaXmlCodec.Escape(value);

    private static string StripVolatile(string xml)
        => System.Text.RegularExpressions.Regex.Replace(xml, "TimeStamp=\"[^\"]*\"", "TimeStamp=\"\"");

    private static List<InvRange> InventoryRanges(HostExpediaTarget target, HostCachedAvailability availability, HostCachedRates rates)
    {
        var byType = new Dictionary<string, SortedDictionary<DateOnly, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in availability.Snapshot.Sets)
        {
            foreach (var offer in set.Offers)
            {
                if (!HostChannelOffers.AllowsOffer(offer.OfferId, rates, availability, target.RatePlanMap))
                    continue;
                if (!HostChannelOffers.AllowsRoomType(offer.RoomTypeId, rates))
                    continue;
                var roomTypeId = HostChannelOffers.Map(target.RoomTypeMap, offer.RoomTypeId);
                if (!byType.TryGetValue(roomTypeId, out var nights))
                {
                    nights = new SortedDictionary<DateOnly, int>();
                    byType[roomTypeId] = nights;
                }

                foreach (var night in offer.Nights)
                {
                    if (!DateOnly.TryParse(night.Date, out var day))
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

    private static List<RateRange> RateRanges(HostExpediaTarget target, HostCachedAvailability availability, HostCachedRates rates)
    {
        var ranges = new List<RateRange>();
        var types = rates.RoomTypes.ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var rate in rates.OfferRates.OrderBy(row => row.OfferId, StringComparer.OrdinalIgnoreCase))
        {
            if (!HostChannelOffers.AllowsOffer(rate.OfferId, rates, availability, target.RatePlanMap))
                continue;
            if (!HostChannelOffers.AllowsRoomType(rate.RoomTypeId, rates))
                continue;
            types.TryGetValue(rate.RoomTypeId, out var room);
            var maxGuests = room?.MaxGuests is > 0 ? room.MaxGuests.Value : 2;
            var nights = new SortedDictionary<DateOnly, string>();
            var amounts = new Dictionary<DateOnly, List<GuestAmount>>();
            foreach (var night in rate.Nights)
            {
                if (!DateOnly.TryParse(night.Date, out var day))
                    continue;
                var row = new List<GuestAmount>();
                for (var guests = 1; guests <= maxGuests; guests++)
                    row.Add(new GuestAmount(guests, NightAmount(night.Price, guests, rate.PricePerPerson)));
                amounts[day] = row;
                nights[day] = string.Join(',', row.Select(item => item.Guests + ":" + OtaXmlCodec.Money(item.Amount)));
            }

            DateOnly? start = null;
            DateOnly? end = null;
            string? key = null;
            List<GuestAmount>? current = null;
            var ratePlanId = HostChannelOffers.Map(target.RatePlanMap, rate.OfferId);
            var roomTypeId = HostChannelOffers.Map(target.RoomTypeMap, rate.RoomTypeId);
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

                ranges.Add(new RateRange(ratePlanId, roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current!));
                start = night.Key;
                end = night.Key;
                key = night.Value;
                current = amounts[night.Key];
            }

            if (start is not null && end is not null && current is not null)
                ranges.Add(new RateRange(ratePlanId, roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current));
        }

        return ranges;
    }

    private static List<AvailRange> AvailabilityRanges(HostExpediaTarget target, HostCachedAvailability availability, HostCachedRates rates)
    {
        var ranges = new List<AvailRange>();
        foreach (var set in availability.Snapshot.Sets)
        {
            foreach (var offer in set.Offers)
            {
                if (!HostChannelOffers.AllowsOffer(offer.OfferId, rates, availability, target.RatePlanMap))
                    continue;
                var nights = offer.Nights
                    .Where(night => DateOnly.TryParse(night.Date, out _))
                    .OrderBy(night => night.Date, StringComparer.Ordinal)
                    .ToList();
                DateOnly? start = null;
                DateOnly? end = null;
                bool? open = null;
                var ratePlanId = HostChannelOffers.Map(target.RatePlanMap, offer.OfferId);
                var roomTypeId = HostChannelOffers.Map(target.RoomTypeMap, offer.RoomTypeId);
                foreach (var night in nights)
                {
                    var day = DateOnly.Parse(night.Date);
                    var isOpen = !set.Closed && night.Published > 0;
                    if (start is null)
                    {
                        start = day;
                        end = day;
                        open = isOpen;
                        continue;
                    }

                    if (day == end!.Value.AddDays(1) && isOpen == open)
                    {
                        end = day;
                        continue;
                    }

                    ranges.Add(new AvailRange(ratePlanId, roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), open!.Value));
                    start = day;
                    end = day;
                    open = isOpen;
                }

                if (start is not null && end is not null && open is not null)
                    ranges.Add(new AvailRange(ratePlanId, roomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), open.Value));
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

    private readonly record struct InvRange(string RoomTypeId, string Start, string End, int Count);
    private readonly record struct RateRange(string RatePlanId, string RoomTypeId, string Start, string End, List<GuestAmount> Amounts);
    private readonly record struct AvailRange(string RatePlanId, string RoomTypeId, string Start, string End, bool Open);
    private readonly record struct GuestAmount(int Guests, double Amount);
}
