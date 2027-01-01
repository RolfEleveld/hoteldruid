using System.Globalization;
using System.Text;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy;

/// <summary>
/// Pluggable registry of Italian regional ISTAT tourism statistics channels.
/// Ross1000 XML is shipped as the first built-in format.
/// </summary>
public sealed class IstatRegionalChannelRegistry
{
    private readonly Dictionary<string, IRegionalStatisticsChannel> _channels;

    public IstatRegionalChannelRegistry(IEnumerable<IRegionalStatisticsChannel>? additional = null)
    {
        _channels = new Dictionary<string, IRegionalStatisticsChannel>(StringComparer.OrdinalIgnoreCase)
        {
            [IstatRoss1000Channel.Id] = new IstatRoss1000Channel()
        };
        if (additional is not null)
        {
            foreach (var ch in additional)
                _channels[ch.ChannelId] = ch;
        }
    }

    public IRegionalStatisticsChannel? Resolve(string? channelId)
    {
        var key = string.IsNullOrWhiteSpace(channelId) ? IstatRoss1000Channel.Id : channelId.Trim();
        return _channels.TryGetValue(key, out var channel) ? channel : null;
    }

    public IReadOnlyList<IRegionalStatisticsChannel> All => _channels.Values.ToList();
}

/// <summary>
/// ISTAT tourism movement (Movimento dei clienti negli esercizi ricettivi) channel using the
/// Ross1000 XML tracciato adopted across Italian regions (e.g. Emilia-Romagna, Toscana, Piemonte, Liguria).
/// </summary>
public sealed class IstatRoss1000Channel : IRegionalStatisticsChannel
{
    public const string Id = "ross1000";
    public const string SpecUrl = "https://statistica.regione.emilia-romagna.it/metadati/rilevazioni/turismo/allegati-rilevazioni-turismo/manuali-e-tracciati-rilevazioni-turismo/tracciatoxml-webservice.pdf/@@download/file";

    public string ChannelId => Id;
    public string DisplayName => "ISTAT Ross1000 XML (Regional Tourism Statistics)";
    public string Format => "ross1000-xml";
    public string FileExtension => ".xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string? OfficialSpecUrl => SpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Italy?.Istat;
        var cfgErr = ItalyComplianceRegistration.ValidateIstat(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                ItalyComplianceRegistration.IstatObligationId,
                "hotel",
                "system",
                "Hotel configuration",
                "Compliance.Italy.Istat",
                cfgErr));
        }

        if (context.PeriodTo < context.PeriodFrom)
        {
            missing.Add(new ComplianceMissingItem(
                ItalyComplianceRegistration.IstatObligationId,
                "period",
                "period",
                "Reporting period",
                "PeriodTo",
                "PeriodTo must be on or after PeriodFrom."));
        }

        foreach (var stay in GetOverlappingStays(context))
        {
            if (stay.ArrivalDate >= context.PeriodFrom && stay.ArrivalDate <= context.PeriodTo)
            {
                if (stay.Guests.Count == 0)
                {
                    missing.Add(new ComplianceMissingItem(
                        ItalyComplianceRegistration.IstatObligationId,
                        "stay",
                        stay.BookingId,
                        $"Booking {stay.BookingId}",
                        "Guests",
                        "Arriving booking has no guest profile for ISTAT movement reporting."));
                    continue;
                }

                foreach (var guest in stay.Guests)
                {
                    var label = FormatGuestLabel(stay, guest);
                    if (string.IsNullOrWhiteSpace(guest.Gender))
                        missing.Add(new ComplianceMissingItem(ItalyComplianceRegistration.IstatObligationId, "guest", guest.ClientId, label, "Gender", "Missing guest gender for ISTAT / Ross1000."));
                    if (!guest.DateOfBirth.HasValue)
                        missing.Add(new ComplianceMissingItem(ItalyComplianceRegistration.IstatObligationId, "guest", guest.ClientId, label, "DateOfBirth", "Missing guest date of birth for ISTAT / Ross1000."));
                    var citizenship = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.CitizenshipCode) ?? guest.Nationality;
                    if (string.IsNullOrWhiteSpace(citizenship))
                        missing.Add(new ComplianceMissingItem(ItalyComplianceRegistration.IstatObligationId, "guest", guest.ClientId, label, ItalyComplianceFields.CitizenshipCode, "Missing guest citizenship code or nationality for ISTAT / Ross1000."));
                    if (string.IsNullOrWhiteSpace(guest.Nation))
                        missing.Add(new ComplianceMissingItem(ItalyComplianceRegistration.IstatObligationId, "guest", guest.ClientId, label, "Nation", "Missing guest country of residence (origin) for ISTAT movement statistics."));
                    else if (IsItaly(guest.Nation) && string.IsNullOrWhiteSpace(guest.Region))
                        missing.Add(new ComplianceMissingItem(ItalyComplianceRegistration.IstatObligationId, "guest", guest.ClientId, label, "Region", "Missing Italian province/region of residence for domestic ISTAT origin breakdown."));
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

        var settings = context.Configuration.Compliance!.Italy!.Istat!;
        var structureCode = settings.StructureCode!.Trim();
        var totalRooms = settings.TotalRooms ?? context.TotalRooms;
        var totalBeds = settings.TotalBeds ?? context.TotalBeds;
        var stays = GetOverlappingStays(context).ToList();

        var arrivalsByOrigin = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var nightsByOrigin = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var totalArrivals = 0;
        var totalOvernightStays = 0;

        var movimentiEl = new XElement("movimenti",
            new XElement("codice", structureCode),
            new XElement("prodotto", "HotelDruid"));

        for (var day = context.PeriodFrom; day <= context.PeriodTo; day = day.AddDays(1))
        {
            var occupyingStays = stays.Where(s => s.ArrivalDate <= day && s.DepartureDate > day).ToList();
            var occupiedRooms = occupyingStays.Select(s => s.RoomId ?? s.BookingId).Distinct(StringComparer.OrdinalIgnoreCase).Count();

            foreach (var stay in occupyingStays)
            {
                if (stay.Guests.Count > 0)
                {
                    foreach (var guest in stay.Guests)
                    {
                        var origin = ResolveOriginKey(guest);
                        nightsByOrigin[origin] = nightsByOrigin.GetValueOrDefault(origin) + 1;
                        totalOvernightStays++;
                    }
                }
                else
                {
                    var count = Math.Max(1, stay.GuestCount);
                    nightsByOrigin["UNKNOWN"] = nightsByOrigin.GetValueOrDefault("UNKNOWN") + count;
                    totalOvernightStays += count;
                }
            }

            var arrivingStays = stays.Where(s => s.ArrivalDate == day).ToList();
            var departingStays = stays.Where(s => s.DepartureDate == day).ToList();

            var arriviEl = new XElement("arrivi");
            foreach (var stay in arrivingStays)
            {
                foreach (var guest in stay.Guests)
                {
                    totalArrivals++;
                    var origin = ResolveOriginKey(guest);
                    arrivalsByOrigin[origin] = arrivalsByOrigin.GetValueOrDefault(origin) + 1;

                    var role = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.GuestRole) ?? "16";
                    var citizenship = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.CitizenshipCode) ?? guest.Nationality!.Trim().ToUpperInvariant();
                    var residenceCountry = guest.Nation!.Trim().ToUpperInvariant();
                    var residencePlace = IsItaly(residenceCountry)
                        ? (guest.Region ?? guest.City ?? "").Trim().ToUpperInvariant()
                        : "";
                    var birthState = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.BirthNationCode) ?? (guest.BirthNation ?? "").Trim().ToUpperInvariant();
                    var birthPlace = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.BirthPlaceCode) ?? (guest.BirthCity ?? "").Trim().ToUpperInvariant();

                    arriviEl.Add(new XElement("arrivo",
                        new XElement("idswh", $"{stay.BookingId}-{guest.ClientId}"),
                        new XElement("tipoalloggiato", role),
                        new XElement("sesso", NormalizeGenderLetter(guest.Gender!)),
                        new XElement("cittadinanza", citizenship),
                        new XElement("statoresidenza", residenceCountry),
                        new XElement("luogoresidenza", residencePlace),
                        new XElement("datanascita", guest.DateOfBirth!.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
                        new XElement("statonascita", birthState),
                        new XElement("comunenascita", birthPlace)));
                }
            }

            var partenzeEl = new XElement("partenze");
            foreach (var stay in departingStays)
            {
                foreach (var guest in stay.Guests)
                {
                    partenzeEl.Add(new XElement("partenza",
                        new XElement("idswh", $"{stay.BookingId}-{guest.ClientId}"),
                        new XElement("arrivo", stay.ArrivalDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture))));
                }
            }

            var movimentoEl = new XElement("movimento",
                new XElement("data", day.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
                new XElement("struttura",
                    new XElement("apertura", totalRooms > 0 || occupiedRooms > 0 ? "SI" : "NO"),
                    new XElement("camereoccupate", occupiedRooms),
                    new XElement("cameredisponibili", Math.Max(totalRooms, occupiedRooms)),
                    new XElement("lettidisponibili", Math.Max(totalBeds, occupiedRooms))),
                arriviEl,
                partenzeEl);

            movimentiEl.Add(movimentoEl);
        }

        var xdoc = new XDocument(new XDeclaration("1.0", "utf-8", null), movimentiEl);
        var xml = xdoc.Declaration + "\n" + xdoc.Root!.ToString(SaveOptions.None).Replace("\r\n", "\n") + "\n";

        var docId = $"it-istat-ross1000-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        var fileName = $"istat-ross1000-{context.PeriodFrom:yyyy-MM}.xml";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: ItalyComplianceRegistration.CountryCode,
            ObligationId: ItalyComplianceRegistration.IstatObligationId,
            Format: Format,
            FileName: fileName,
            ContentType: ContentType,
            Content: xml,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: totalArrivals,
            DryRun: true,
            Status: "generated",
            Summary: new Dictionary<string, object?>
            {
                ["regionalChannel"] = ChannelId,
                ["structureCode"] = structureCode,
                ["municipalityIstatCode"] = settings.MunicipalityIstatCode,
                ["totalArrivals"] = totalArrivals,
                ["totalOvernightStays"] = totalOvernightStays,
                ["arrivalsByOrigin"] = arrivalsByOrigin,
                ["nightsByOrigin"] = nightsByOrigin
            });
    }

    private static IEnumerable<ComplianceStaySnapshot> GetOverlappingStays(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate <= context.PeriodTo
                        && s.DepartureDate >= context.PeriodFrom)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);

    private static string ResolveOriginKey(ComplianceGuestSnapshot guest)
    {
        var nation = (guest.Nation ?? "").Trim().ToUpperInvariant();
        if (IsItaly(nation))
        {
            var region = (guest.Region ?? "").Trim().ToUpperInvariant();
            return string.IsNullOrWhiteSpace(region) ? "IT" : $"IT-{region}";
        }
        return string.IsNullOrWhiteSpace(nation) ? "UNKNOWN" : nation;
    }

    private static bool IsItaly(string? nation)
    {
        var n = (nation ?? "").Trim().ToUpperInvariant();
        return n is "IT" or "ITA" or "ITALY" or "ITALIA" or ItalyComplianceFields.ItalyStateCode;
    }

    private static string NormalizeGenderLetter(string gender)
    {
        var g = gender.Trim().ToUpperInvariant();
        return g is "F" or "FEMALE" or "2" or "DONNA" or "FEMMINA" ? "F" : "M";
    }

    private static string FormatGuestLabel(ComplianceStaySnapshot stay, ComplianceGuestSnapshot guest)
    {
        var name = string.Join(' ', new[] { guest.FirstName, guest.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(name) ? $"Booking {stay.BookingId} / Guest {guest.ClientId}" : $"{name} (Booking {stay.BookingId})";
    }
}
