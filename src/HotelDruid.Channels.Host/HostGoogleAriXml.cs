using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

/// <summary>
/// Google Hotel Center ARI XML. Messages are UTF-8 and stay under 5 MB.
/// Consecutive identical nights are coalesced into Start/End ranges.
/// Nightly amounts match HostQuote: room price plus PricePerPerson per extra guest.
/// </summary>
public static class HostGoogleAriXml
{
    public const int MaxMessageBytes = 5 * 1024 * 1024;
    public const string OtaNamespace = "http://www.opentravel.org/OTA/2003/05";
    public static readonly string[] Languages = ["en", "de", "es", "it"];

    public static readonly string PropertyDataPath = "/travel/hotels/uploads/property_data";
    public static readonly string InvCountPath = "/travel/hotels/uploads/ota/hotel_inv_count_notif";
    public static readonly string RateAmountPath = "/travel/hotels/uploads/ota/hotel_rate_amount_notif";
    public static readonly string AvailPath = "/travel/hotels/uploads/ota/hotel_avail_notif";

    public static IReadOnlyList<HostGoogleAriMessage> BuildAll(
        HostGoogleAriTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now,
        int maxBytes = MaxMessageBytes)
    {
        var messages = new List<HostGoogleAriMessage>();
        messages.AddRange(Chunk(BuildPropertyData(target, rates, now), "property_data", PropertyDataPath, maxBytes, SplitPropertyData));
        messages.AddRange(Chunk(BuildInventory(target, availability, now), "inventory", InvCountPath, maxBytes, SplitOtaChildren));
        messages.AddRange(Chunk(BuildRates(target, rates, now), "rates", RateAmountPath, maxBytes, SplitOtaChildren));
        messages.AddRange(Chunk(BuildAvailability(target, availability, rates, now), "availability", AvailPath, maxBytes, SplitOtaChildren));
        return messages;
    }

    public static string BuildPropertyData(HostGoogleAriTarget target, HostCachedRates rates, DateTimeOffset now)
    {
        var hotelCode = HotelCode(target);
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append("<Transaction timestamp=\"").Append(Stamp(now)).Append("\" id=\"").Append(Esc(Guid.NewGuid().ToString("N"))).Append("\">");
        xml.Append("<PropertyDataSet action=\"overlay\">");
        xml.Append("<Property>").Append(Esc(hotelCode)).Append("</Property>");
        if (!string.IsNullOrWhiteSpace(target.PropertyName))
            xml.Append("<PropertyName>").Append(Esc(target.PropertyName)).Append("</PropertyName>");
        if (!string.IsNullOrWhiteSpace(target.Address) || !string.IsNullOrWhiteSpace(target.City) || !string.IsNullOrWhiteSpace(target.CountryCode))
        {
            xml.Append("<Address>");
            if (!string.IsNullOrWhiteSpace(target.Address))
                xml.Append("<Addr1>").Append(Esc(target.Address)).Append("</Addr1>");
            if (!string.IsNullOrWhiteSpace(target.City))
                xml.Append("<City>").Append(Esc(target.City)).Append("</City>");
            if (!string.IsNullOrWhiteSpace(target.CountryCode))
                xml.Append("<Country>").Append(Esc(target.CountryCode)).Append("</Country>");
            xml.Append("</Address>");
        }
        if (target.Latitude is double lat && target.Longitude is double lon)
        {
            xml.Append("<Latitude>").Append(lat.ToString(CultureInfo.InvariantCulture)).Append("</Latitude>");
            xml.Append("<Longitude>").Append(lon.ToString(CultureInfo.InvariantCulture)).Append("</Longitude>");
        }
        if (!string.IsNullOrWhiteSpace(target.Phone))
            xml.Append("<Phone type=\"main\">").Append(Esc(target.Phone)).Append("</Phone>");
        if (!string.IsNullOrWhiteSpace(target.CurrencyCode) || !string.IsNullOrWhiteSpace(rates.Currency))
            xml.Append("<Currency>").Append(Esc(Currency(target, rates))).Append("</Currency>");

        foreach (var room in RoomTypes(rates))
        {
            xml.Append("<RoomData>");
            xml.Append("<RoomID>").Append(Esc(room.Id)).Append("</RoomID>");
            AppendLocalized(xml, "Name", room.Name);
            if (!string.IsNullOrWhiteSpace(room.Description))
                AppendLocalized(xml, "Description", room.Description);
            if (room.MaxGuests is > 0)
            {
                xml.Append("<Capacity>").Append(room.MaxGuests.Value).Append("</Capacity>");
                xml.Append("<Occupancy>").Append(room.MaxGuests.Value).Append("</Occupancy>");
            }
            xml.Append("</RoomData>");
        }

        foreach (var offer in Offers(rates))
        {
            xml.Append("<PackageData>");
            xml.Append("<PackageID>").Append(Esc(offer.Id)).Append("</PackageID>");
            AppendLocalized(xml, "Name", offer.Name);
            xml.Append("<AllowableRoomIDs><AllowableRoomID>").Append(Esc(offer.RoomTypeId)).Append("</AllowableRoomID></AllowableRoomIDs>");
            xml.Append("<ChargeCurrency>web</ChargeCurrency>");
            xml.Append("</PackageData>");
        }

        xml.Append("</PropertyDataSet></Transaction>");
        return xml.ToString();
    }

    public static string BuildInventory(HostGoogleAriTarget target, HostCachedAvailability availability, DateTimeOffset now)
    {
        var hotelCode = HotelCode(target);
        var xml = OtaOpen("OTA_HotelInvCountNotifRQ", target, now);
        xml.Append("<Inventories HotelCode=\"").Append(Esc(hotelCode)).Append("\">");
        foreach (var range in InventoryRanges(target, availability))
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

    public static string BuildRates(HostGoogleAriTarget target, HostCachedRates rates, DateTimeOffset now)
    {
        var hotelCode = HotelCode(target);
        var currency = Currency(target, rates);
        var xml = OtaOpen("OTA_HotelRateAmountNotifRQ", target, now, extra: " NotifType=\"Overlay\" NotifScopeType=\"ProductRate\"");
        xml.Append("<RateAmountMessages HotelCode=\"").Append(Esc(hotelCode)).Append("\">");
        foreach (var range in RateRanges(target, rates))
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
        HostGoogleAriTarget target,
        HostCachedAvailability availability,
        HostCachedRates rates,
        DateTimeOffset now)
    {
        var hotelCode = HotelCode(target);
        var xml = OtaOpen("OTA_HotelAvailNotifRQ", target, now);
        xml.Append("<AvailStatusMessages HotelCode=\"").Append(Esc(hotelCode)).Append("\">");
        foreach (var range in AvailRanges(target, availability, rates))
        {
            xml.Append("<AvailStatusMessage>");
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
            if (range.ArrivalClosed)
                xml.Append("<RestrictionStatus Status=\"Close\" Restriction=\"Arrival\"/>");
            xml.Append("</AvailStatusMessage>");
        }
        xml.Append("</AvailStatusMessages></OTA_HotelAvailNotifRQ>");
        return xml.ToString();
    }

    public static string BuildLandingPages(HostGoogleAriTarget target)
    {
        var url = LandingUrl(target);
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append("<PointsOfSale>");
        xml.Append("<PointOfSale id=\"").Append(Esc(HotelCode(target))).Append("\">");
        foreach (var lang in Languages)
            xml.Append("<Match status=\"yes\" language=\"").Append(lang).Append("\"/>");
        xml.Append("<URL>").Append(Esc(url)).Append("</URL>");
        xml.Append("</PointOfSale></PointsOfSale>");
        return xml.ToString();
    }

    public static string BuildHotelList(HostGoogleAriTarget target)
    {
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append("<listings><listing>");
        xml.Append("<id>").Append(Esc(HotelCode(target))).Append("</id>");
        xml.Append("<name>").Append(Esc(target.PropertyName)).Append("</name>");
        xml.Append("<address>");
        if (!string.IsNullOrWhiteSpace(target.Address))
            xml.Append("<component name=\"addr1\">").Append(Esc(target.Address)).Append("</component>");
        if (!string.IsNullOrWhiteSpace(target.City))
            xml.Append("<component name=\"city\">").Append(Esc(target.City)).Append("</component>");
        xml.Append("</address>");
        if (!string.IsNullOrWhiteSpace(target.CountryCode))
            xml.Append("<country>").Append(Esc(target.CountryCode)).Append("</country>");
        if (target.Latitude is double lat)
            xml.Append("<latitude>").Append(lat.ToString(CultureInfo.InvariantCulture)).Append("</latitude>");
        if (target.Longitude is double lon)
            xml.Append("<longitude>").Append(lon.ToString(CultureInfo.InvariantCulture)).Append("</longitude>");
        if (!string.IsNullOrWhiteSpace(target.Phone))
            xml.Append("<phone type=\"main\">").Append(Esc(target.Phone)).Append("</phone>");
        xml.Append("</listing></listings>");
        return xml.ToString();
    }

    public static string LandingUrl(HostGoogleAriTarget target)
    {
        var root = string.IsNullOrWhiteSpace(target.LandingPageBaseUrl)
            ? "/book"
            : target.LandingPageBaseUrl.Trim();
        var join = root.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return root + join
            + "checkin=(CHECKINYEAR)-(CHECKINMONTH)-(CHECKINDAY)"
            + "&checkout=(CHECKOUTYEAR)-(CHECKOUTMONTH)-(CHECKOUTDAY)"
            + "&adults=(NUM-ADULTS)"
            + "&roomType=(ROOM-ID)"
            + "&offer=(RATE-PLAN-ID)"
            + "&lang=(USER-LANGUAGE)";
    }

    public static string PayloadHash(IEnumerable<HostGoogleAriMessage> messages)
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
                node.Name.LocalName is "Errors" or "Error" or "Issues" or "Issue").ToList();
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

    public static double NightAmount(double roomPrice, int guests, double? pricePerPerson)
        => ChannelDailyRates.StayTotal([new ChannelNightRate { Price = roomPrice }], guests, pricePerPerson);

    private static StringBuilder OtaOpen(string root, HostGoogleAriTarget target, DateTimeOffset now, string extra = "")
    {
        var xml = new StringBuilder();
        xml.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        xml.Append('<').Append(root)
            .Append(" xmlns=\"").Append(OtaNamespace).Append('"')
            .Append(" EchoToken=\"").Append(Esc(Guid.NewGuid().ToString("N"))).Append('"')
            .Append(" TimeStamp=\"").Append(Stamp(now)).Append('"')
            .Append(" Version=\"3.0\"").Append(extra).Append('>');
        xml.Append("<POS><Source><RequestorID ID=\"").Append(Esc(Requestor(target))).Append("\"/></Source></POS>");
        return xml;
    }

    private static IEnumerable<HostGoogleAriMessage> Chunk(
        string xml,
        string kind,
        string path,
        int maxBytes,
        Func<string, int, IEnumerable<string>> split)
    {
        if (Encoding.UTF8.GetByteCount(xml) <= maxBytes)
        {
            yield return new HostGoogleAriMessage { Kind = kind, Path = path, Xml = xml };
            yield break;
        }

        foreach (var part in split(xml, maxBytes))
            yield return new HostGoogleAriMessage { Kind = kind, Path = path, Xml = part };
    }

    private static IEnumerable<string> SplitPropertyData(string xml, int maxBytes)
        => SplitRepeating(xml, maxBytes, "RoomData", "PackageData");

    private static IEnumerable<string> SplitOtaChildren(string xml, int maxBytes)
        => SplitRepeating(xml, maxBytes, "Inventory", "RateAmountMessage", "AvailStatusMessage");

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

    private static List<InvRange> InventoryRanges(HostGoogleAriTarget target, HostCachedAvailability availability)
    {
        var byType = new Dictionary<string, SortedDictionary<DateOnly, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in availability.Snapshot.Sets)
        {
            foreach (var offer in set.Offers)
            {
                if (string.IsNullOrWhiteSpace(offer.RoomTypeId))
                    continue;
                if (!byType.TryGetValue(offer.RoomTypeId, out var nights))
                {
                    nights = new SortedDictionary<DateOnly, int>();
                    byType[offer.RoomTypeId] = nights;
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

    private static List<RateRange> RateRanges(HostGoogleAriTarget target, HostCachedRates rates)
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

                ranges.Add(new RateRange(rate.OfferId, rate.RoomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current!));
                start = night.Key;
                end = night.Key;
                key = night.Value;
                current = amounts[night.Key];
            }

            if (start is not null && end is not null && current is not null)
                ranges.Add(new RateRange(rate.OfferId, rate.RoomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current));
        }

        return ranges;
    }

    private static List<AvailRange> AvailRanges(HostGoogleAriTarget target, HostCachedAvailability availability, HostCachedRates rates)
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
                    var open = !set.Closed && night.Published > 0;
                    var arrivalClosed = rate?.ArrivalDaysMask is int mask && mask != 0 && (mask & WeekdayBit(day)) == 0;
                    var row = new AvailNight(open, arrivalClosed, rate?.MinNights, rate?.MaxNights);
                    meta[day] = row;
                    nights[day] = $"{open}|{arrivalClosed}|{row.MinNights}|{row.MaxNights}";
                }

                DateOnly? start = null;
                DateOnly? end = null;
                string? key = null;
                AvailNight? current = null;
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

                    ranges.Add(new AvailRange(offer.OfferId, offer.RoomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current!.Open, current.ArrivalClosed, current.MinNights, current.MaxNights));
                    start = night.Key;
                    end = night.Key;
                    key = night.Value;
                    current = meta[night.Key];
                }

                if (start is not null && end is not null && current is not null)
                    ranges.Add(new AvailRange(offer.OfferId, offer.RoomTypeId, start.Value.ToString("yyyy-MM-dd"), end.Value.ToString("yyyy-MM-dd"), current.Open, current.ArrivalClosed, current.MinNights, current.MaxNights));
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

    private static IEnumerable<ChannelRoomType> RoomTypes(HostCachedRates rates)
    {
        if (rates.RoomTypes.Count > 0)
            return rates.RoomTypes.Where(row => row.Enabled).OrderBy(row => row.Id, StringComparer.OrdinalIgnoreCase);
        return rates.OfferRates
            .Select(row => row.RoomTypeId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(id => new ChannelRoomType { Id = id, Name = id, Enabled = true });
    }

    private static IEnumerable<ChannelOffer> Offers(HostCachedRates rates)
    {
        if (rates.Offers.Count > 0)
            return rates.Offers.Where(row => row.Enabled).OrderBy(row => row.Id, StringComparer.OrdinalIgnoreCase);
        return rates.OfferRates.Select(row => new ChannelOffer
        {
            Id = row.OfferId,
            Name = string.IsNullOrWhiteSpace(row.OfferName) ? row.OfferId : row.OfferName,
            RoomTypeId = row.RoomTypeId,
            TariffId = row.TariffId,
            Enabled = true
        });
    }

    private static void AppendLocalized(StringBuilder xml, string element, string? text)
    {
        xml.Append('<').Append(element).Append('>');
        var value = string.IsNullOrWhiteSpace(text) ? element : text.Trim();
        foreach (var lang in Languages)
            xml.Append("<Text text=\"").Append(Esc(value)).Append("\" language=\"").Append(lang).Append("\"/>");
        xml.Append("</").Append(element).Append('>');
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

    private static bool InHorizon(HostGoogleAriTarget target, string? from, DateOnly day)
    {
        var horizon = ChannelHorizonStandards.ClampKnown(target.HorizonDays);
        if (!DateOnly.TryParse(from, out var start))
            return true;
        return day >= start && day < start.AddDays(horizon);
    }

    private static string HotelCode(HostGoogleAriTarget target)
        => string.IsNullOrWhiteSpace(target.GoogleHotelId) ? target.HotelId : target.GoogleHotelId.Trim();

    private static string Requestor(HostGoogleAriTarget target)
        => !string.IsNullOrWhiteSpace(target.PartnerId) ? target.PartnerId.Trim()
            : !string.IsNullOrWhiteSpace(target.AccountId) ? target.AccountId.Trim()
            : "hoteldruid";

    private static string Currency(HostGoogleAriTarget target, HostCachedRates rates)
        => !string.IsNullOrWhiteSpace(target.CurrencyCode) ? target.CurrencyCode.Trim()
            : string.IsNullOrWhiteSpace(rates.Currency) ? "EUR" : rates.Currency.Trim();

    private static string Stamp(DateTimeOffset now)
        => now.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static string Money(double amount)
        => amount.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Esc(string? value)
        => System.Security.SecurityElement.Escape(value ?? "") ?? "";

    public static int WeekdayBit(DateOnly date) => date.DayOfWeek switch
    {
        DayOfWeek.Monday => 1,
        DayOfWeek.Tuesday => 2,
        DayOfWeek.Wednesday => 4,
        DayOfWeek.Thursday => 8,
        DayOfWeek.Friday => 16,
        DayOfWeek.Saturday => 32,
        DayOfWeek.Sunday => 64,
        _ => 0
    };

    private sealed record InvRange(string RoomTypeId, string Start, string End, int Count);
    private sealed record GuestAmount(int Guests, double Amount);
    private sealed record RateRange(string OfferId, string RoomTypeId, string Start, string End, List<GuestAmount> Amounts);
    private sealed record AvailNight(bool Open, bool ArrivalClosed, int? MinNights, int? MaxNights);
    private sealed record AvailRange(string OfferId, string RoomTypeId, string Start, string End, bool Open, bool ArrivalClosed, int? MinNights, int? MaxNights);
}
