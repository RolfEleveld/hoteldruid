using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Germany;

/// <summary>
/// Pluggable registry of German Beherbergungsstatistik (BeherbStatG) reporting channels.
/// eSTATISTIK.core DATML-RAW XML is shipped as the built-in default channel.
/// </summary>
public sealed class GermanyStatisticsChannelRegistry
{
    private readonly Dictionary<string, IRegionalStatisticsChannel> _channels;

    public GermanyStatisticsChannelRegistry(IEnumerable<IRegionalStatisticsChannel>? additional = null)
    {
        _channels = new Dictionary<string, IRegionalStatisticsChannel>(StringComparer.OrdinalIgnoreCase)
        {
            [EStatistikCoreChannel.Id] = new EStatistikCoreChannel()
        };
        if (additional is not null)
        {
            foreach (var ch in additional)
                _channels[ch.ChannelId] = ch;
        }
    }

    public IRegionalStatisticsChannel? Resolve(string? channelId)
    {
        var key = string.IsNullOrWhiteSpace(channelId) ? EStatistikCoreChannel.Id : channelId.Trim();
        return _channels.TryGetValue(key, out var channel) ? channel : null;
    }

    public IReadOnlyList<IRegionalStatisticsChannel> All => _channels.Values.ToList();
}

/// <summary>
/// Destatis / Länder monthly Beherbergungsstatistik (BeherbStatG §§ 1–6) export in DATML-RAW XML structure
/// for eSTATISTIK.core / IDEV reporting. Applies to establishments with >= 10 beds (§ 3 Abs. 1 BeherbStatG).
/// Establishments with >= 25 rooms also report occupied/offered room-days and room occupancy % (§ 4 Nr. 5).
/// </summary>
public sealed class EStatistikCoreChannel : IRegionalStatisticsChannel
{
    public const string Id = "estatistik-core";
    public const int MandatoryBedThreshold = 10;
    public const int RoomDaysThreshold = 25;
    public const string SpecUrl = "https://www.gesetze-im-internet.de/beherbstatg_2003/BJNR164200002.html";

    public string ChannelId => Id;
    public string DisplayName => "Destatis / Länder eSTATISTIK.core (DATML-RAW XML)";
    public string Format => "de-estatistik-core-datml-raw-xml";
    public string FileExtension => ".xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string? OfficialSpecUrl => SpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Germany?.Beherbergungsstatistik;
        var cfgErr = GermanyComplianceRegistration.ValidateBeherbergungsstatistik(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Germany.Beherbergungsstatistik", cfgErr));
        }

        if (context.PeriodTo < context.PeriodFrom)
        {
            missing.Add(new ComplianceMissingItem(
                GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
                "period", "period", "Reporting period", "PeriodTo", "PeriodTo must be on or after PeriodFrom."));
        }

        var beds = settings?.TotalBeds ?? context.TotalBeds;
        if (beds < MandatoryBedThreshold)
        {
            missing.Add(new ComplianceMissingItem(
                GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
                "hotel", "system", "Hotel capacity", "Compliance.Germany.Beherbergungsstatistik.TotalBeds",
                $"BeherbStatG § 3 Abs. 1 applies to establishments with at least {MandatoryBedThreshold} offered beds (configured/detected: {beds}). Disable this obligation if exempt."));
        }

        foreach (var stay in GetOverlappingStays(context))
        {
            if (stay.Guests.Count == 0)
            {
                missing.Add(new ComplianceMissingItem(
                    GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
                    "stay", stay.BookingId, $"Booking {stay.BookingId}", "Guests",
                    "Booking has no assigned guest profile for Beherbergungsstatistik origin breakdown."));
                continue;
            }

            foreach (var guest in stay.Guests)
            {
                if (string.IsNullOrWhiteSpace(guest.Nation))
                {
                    var name = string.Join(' ', new[] { guest.FirstName, guest.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
                    var label = string.IsNullOrWhiteSpace(name) ? $"Booking {stay.BookingId} / Guest {guest.ClientId}" : $"{name} (Booking {stay.BookingId})";
                    missing.Add(new ComplianceMissingItem(
                        GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
                        "guest", guest.ClientId, label, "Nation",
                        "Missing guest country of residence (Herkunftsland, BeherbStatG § 4 Nr. 1)."));
                }
            }
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Germany!.Beherbergungsstatistik!;
        var totalBeds = settings.TotalBeds ?? context.TotalBeds;
        var totalRooms = settings.TotalRooms ?? context.TotalRooms;
        var reportingNumber = settings.ReportingNumber!.Trim();
        var stateCode = settings.StateCode!.Trim().ToUpperInvariant();
        var daysInPeriod = context.PeriodTo.DayNumber - context.PeriodFrom.DayNumber + 1;
        var stays = GetOverlappingStays(context).ToList();

        var arrivalsByCountry = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var nightsByCountry = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var totalArrivals = 0;
        var totalNights = 0;
        var occupiedRoomDays = 0;

        for (var day = context.PeriodFrom; day <= context.PeriodTo; day = day.AddDays(1))
        {
            var occupying = stays.Where(s => s.ArrivalDate <= day && s.DepartureDate > day).ToList();
            occupiedRoomDays += occupying.Select(s => s.RoomId ?? s.BookingId).Distinct(StringComparer.OrdinalIgnoreCase).Count();

            foreach (var stay in occupying)
            {
                foreach (var guest in stay.Guests)
                {
                    var origin = NormalizeOrigin(guest.Nation!);
                    nightsByCountry[origin] = nightsByCountry.GetValueOrDefault(origin) + 1;
                    totalNights++;
                }
            }

            foreach (var stay in stays.Where(s => s.ArrivalDate == day))
            {
                foreach (var guest in stay.Guests)
                {
                    var origin = NormalizeOrigin(guest.Nation!);
                    arrivalsByCountry[origin] = arrivalsByCountry.GetValueOrDefault(origin) + 1;
                    totalArrivals++;
                }
            }
        }

        var offeredRoomDays = totalRooms * daysInPeriod;
        var occupancyPercent = offeredRoomDays > 0
            ? Math.Round(occupiedRoomDays * 100m / offeredRoomDays, 1, MidpointRounding.AwayFromZero)
            : 0m;

        var countries = arrivalsByCountry.Keys.Union(nightsByCountry.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k == "DE" ? "00" : k, StringComparer.Ordinal)
            .ToList();

        var herkunftsEl = new XElement("herkunftslaender",
            countries.Select(c => new XElement("land",
                new XAttribute("iso2", c),
                new XElement("ankuenfte", arrivalsByCountry.GetValueOrDefault(c)),
                new XElement("uebernachtungen", nightsByCountry.GetValueOrDefault(c)))));

        var datenEl = new XElement("daten",
            new XElement("angeboteneBetten", totalBeds),
            new XElement("angeboteneZimmer", totalRooms),
            new XElement("ankuenfteGesamt", totalArrivals),
            new XElement("uebernachtungenGesamt", totalNights),
            herkunftsEl);

        if (totalRooms >= RoomDaysThreshold)
        {
            datenEl.Add(
                new XElement("belegteZimmertage", occupiedRoomDays),
                new XElement("angeboteneZimmertage", offeredRoomDays),
                new XElement("zimmerauslastungProzent", occupancyPercent.ToString("0.0", CultureInfo.InvariantCulture)));
        }

        var root = new XElement("DATML-RAW",
            new XAttribute("version", "2.0"),
            new XElement("optionen",
                new XElement("test", "true"),
                new XElement("produkt", "HotelDruid")),
            new XElement("absender",
                new XElement("identifikation", reportingNumber),
                new XElement("name", context.HotelName ?? "")),
            new XElement("empfaenger",
                new XElement("bundesland", stateCode),
                new XElement("amt", $"Statistisches Landesamt {stateCode}")),
            new XElement("nachricht",
                new XElement("erhebung",
                    new XElement("kennung", "45412"),
                    new XElement("bezeichnung", "Monatserhebung im Tourismus (BeherbStatG)")),
                new XElement("berichtszeitraum",
                    new XElement("jahr", context.PeriodFrom.Year),
                    new XElement("monat", context.PeriodFrom.Month.ToString("00", CultureInfo.InvariantCulture))),
                new XElement("melder",
                    new XElement("berichtsnummer", reportingNumber)),
                datenEl));

        var xdoc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString(SaveOptions.None).Replace("\r\n", "\n") + "\n";

        var docId = $"de-beherbstat-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        var fileName = $"beherbergungsstatistik-{context.PeriodFrom:yyyy-MM}.xml";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: GermanyComplianceRegistration.CountryCode,
            ObligationId: GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
            Format: Format,
            FileName: fileName,
            ContentType: ContentType,
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: countries.Count,
            DryRun: true,
            Status: "generated",
            Summary: new Dictionary<string, object?>
            {
                ["channel"] = ChannelId,
                ["reportingNumber"] = reportingNumber,
                ["stateCode"] = stateCode,
                ["offeredBeds"] = totalBeds,
                ["offeredRooms"] = totalRooms,
                ["totalArrivals"] = totalArrivals,
                ["totalOvernightStays"] = totalNights,
                ["occupiedRoomDays"] = occupiedRoomDays,
                ["offeredRoomDays"] = offeredRoomDays,
                ["roomOccupancyPercent"] = occupancyPercent,
                ["arrivalsByCountry"] = arrivalsByCountry,
                ["nightsByCountry"] = nightsByCountry
            });
    }

    private static IEnumerable<ComplianceStaySnapshot> GetOverlappingStays(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate <= context.PeriodTo
                        && s.DepartureDate >= context.PeriodFrom)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);

    private static string NormalizeOrigin(string nation)
    {
        var n = nation.Trim().ToUpperInvariant();
        return n is "DE" or "DEU" or "GERMANY" or "DEUTSCHLAND" ? "DE" : n;
    }
}
