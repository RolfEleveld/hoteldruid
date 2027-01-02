using System.Globalization;
using System.Security.Cryptography;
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
        var lazio = new Ross1000LazioChannel();
        var er = new IstatRoss1000Channel();
        _channels = new Dictionary<string, IRegionalStatisticsChannel>(StringComparer.OrdinalIgnoreCase)
        {
            [Ross1000LazioChannel.Id] = lazio,
            [IstatRoss1000Channel.Id] = er,
            ["ross1000-er"] = er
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
/// Regione Lazio ISTAT tourism movement channel: Ross 1000-Lazio (replaced legacy RADAR).
/// Legal basis: L.R. Lazio 13/2007 Art. 28 (XML upload via Ross 1000-Lazio; deadline by end of following month).
/// </summary>
public sealed class Ross1000LazioChannel : IRegionalStatisticsChannel
{
    public const string Id = "ross1000-lazio";
    public const string LazioSpecUrl = "https://www.regione.lazio.it/cittadini/turismo/comunicazione-flussi-turistici-e-cir";
    private readonly IstatRoss1000Channel _inner = new();

    public string ChannelId => Id;
    public string DisplayName => "ISTAT Ross 1000-Lazio XML (Regione Lazio — ex RADAR)";
    public string Format => "ross1000-lazio-xml";
    public string FileExtension => ".xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string? OfficialSpecUrl => LazioSpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context) => _inner.Validate(context);

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var doc = _inner.Generate(context);
        var summary = new Dictionary<string, object?>(doc.Summary)
        {
            ["channel"] = Id,
            ["region"] = "Lazio",
            ["replacesLegacySystem"] = "RADAR",
            ["deadlineRule"] = "Monthly by end of following month (L.R. Lazio 13/2007 Art. 28; daily upload supported)"
        };
        return doc with
        {
            Format = Format,
            FileName = doc.FileName.Replace("ross1000-", "ross1000-lazio-", StringComparison.Ordinal),
            Summary = summary
        };
    }
}

/// <summary>
/// ISTAT tourism movement (Movimento dei clienti negli esercizi ricettivi) channel using the
/// Ross1000 XML tracciato adopted across Italian regions (Emilia-Romagna v2.4, Toscana, Piemonte, Liguria).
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
            var arriving = stay.ArrivalDate >= context.PeriodFrom && stay.ArrivalDate <= context.PeriodTo;
            var departing = stay.DepartureDate >= context.PeriodFrom && stay.DepartureDate <= context.PeriodTo;
            if (stay.Guests.Count == 0 && (arriving || departing || (stay.ArrivalDate <= context.PeriodTo && stay.DepartureDate > context.PeriodFrom)))
            {
                missing.Add(new ComplianceMissingItem(
                    ItalyComplianceRegistration.IstatObligationId,
                    "stay",
                    stay.BookingId,
                    $"Booking {stay.BookingId}",
                    "Guests",
                    "Booking has no guest profile for ISTAT movement reporting."));
                continue;
            }

            foreach (var guest in stay.Guests)
            {
                var label = FormatGuestLabel(stay, guest);
                void Add(string field, string message) => missing.Add(new ComplianceMissingItem(
                    ItalyComplianceRegistration.IstatObligationId, "guest", guest.ClientId, label, field, message));
                string? Bag(string key) => ItalyComplianceFields.GetBag(guest, key);

                if (string.IsNullOrWhiteSpace(guest.Nation))
                    Add("Nation", "Missing guest country of residence (origin) for ISTAT movement statistics.");
                else if (IsItaly(guest.Nation) && string.IsNullOrWhiteSpace(guest.Region))
                    Add("Region", "Missing Italian province/region of residence for domestic ISTAT origin breakdown.");

                if (!arriving && !departing)
                    continue;

                var role = Bag(ItalyComplianceFields.GuestRole);
                if (role is not ("16" or "17" or "18" or "19" or "20"))
                    Add(ItalyComplianceFields.GuestRole, "Missing or invalid Ross1000 guest role (must be 16, 17, 18, 19, or 20).");

                if (!arriving)
                    continue;

                if (role is "19" or "20")
                {
                    var headRole = role == "19" ? "17" : "18";
                    if (!stay.Guests.Any(g => ItalyComplianceFields.GetBag(g, ItalyComplianceFields.GuestRole) == headRole))
                        Add("idcapo", $"Ross1000 guest role {role} requires a family/group head (role {headRole}) on the same booking.");
                }

                if (string.IsNullOrWhiteSpace(guest.Gender))
                    Add("Gender", "Missing guest gender for ISTAT / Ross1000.");
                else if (guest.Gender.Trim().ToUpperInvariant() is not ("M" or "MALE" or "1" or "UOMO" or "MASCHIO" or "F" or "FEMALE" or "2" or "DONNA" or "FEMMINA"))
                    Add("Gender", "Invalid guest gender for ISTAT / Ross1000 (must be M or F).");
                if (!guest.DateOfBirth.HasValue)
                    Add("DateOfBirth", "Missing guest date of birth for ISTAT / Ross1000.");

                if (!IsCode(Bag(ItalyComplianceFields.CitizenshipCode)))
                    Add(ItalyComplianceFields.CitizenshipCode, "Missing or invalid 9-digit citizenship code for Ross1000.");

                var residence = ResolveResidenceStateCode(guest);
                if (!IsCode(residence))
                    Add(ItalyComplianceFields.ResidenceStateCode, "Missing or invalid 9-digit residence state code for Ross1000.");
                else if (IsItaly(guest.Nation) && residence != ItalyComplianceFields.ItalyStateCode)
                    Add(ItalyComplianceFields.ResidenceStateCode, "Residence state code conflicts with the guest's Italian country of residence.");

                if (IsItaly(guest.Nation) || residence == ItalyComplianceFields.ItalyStateCode)
                {
                    if (!IsCode(Bag(ItalyComplianceFields.ResidenceMunicipalityCode)))
                        Add(ItalyComplianceFields.ResidenceMunicipalityCode, "Missing or invalid 9-digit Italian residence municipality code for Ross1000.");
                }

                if (!IsItaly(guest.Nation) && (guest.City ?? "").Trim().Length > 30)
                    Add("City", "Foreign residence place must be at most 30 characters for Ross1000.");

                if (Canonical(Bag(ItalyComplianceFields.TourismType), TourismTypes) is null)
                    Add(ItalyComplianceFields.TourismType, "Missing or invalid Ross1000 type of tourism.");
                if (Canonical(Bag(ItalyComplianceFields.Transport), TransportTypes) is null)
                    Add(ItalyComplianceFields.Transport, "Missing or invalid Ross1000 means of transport.");

                var birthState = Bag(ItalyComplianceFields.BirthNationCode);
                var birthPlace = Bag(ItalyComplianceFields.BirthPlaceCode);
                if (birthState is not null && !IsCode(birthState))
                    Add(ItalyComplianceFields.BirthNationCode, "Invalid 9-digit birth state code for Ross1000.");
                if (birthState == ItalyComplianceFields.ItalyStateCode && birthPlace is not null && !IsCode(birthPlace))
                    Add(ItalyComplianceFields.BirthPlaceCode, "Invalid 9-digit birth municipality code for Ross1000.");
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

                    var role = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.GuestRole)!;
                    var residenceCountry = ResolveResidenceStateCode(guest)!;
                    var residencePlace = residenceCountry == ItalyComplianceFields.ItalyStateCode
                        ? ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.ResidenceMunicipalityCode)!
                        : (guest.City ?? "").Trim();
                    var birthState = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.BirthNationCode) ?? "";
                    var birthPlace = birthState == ItalyComplianceFields.ItalyStateCode
                        ? ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.BirthPlaceCode) ?? ""
                        : "";
                    var head = role is "19" or "20"
                        ? stay.Guests.First(g => ItalyComplianceFields.GetBag(g, ItalyComplianceFields.GuestRole) == (role == "19" ? "17" : "18"))
                        : null;

                    arriviEl.Add(new XElement("arrivo",
                        new XElement("idswh", CheckInId(stay, guest)),
                        new XElement("tipoalloggiato", role),
                        new XElement("idcapo", head is null ? "" : CheckInId(stay, head)),
                        new XElement("sesso", NormalizeGenderLetter(guest.Gender!)),
                        new XElement("cittadinanza", ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.CitizenshipCode)!),
                        new XElement("statoresidenza", residenceCountry),
                        new XElement("luogoresidenza", residencePlace),
                        new XElement("datanascita", guest.DateOfBirth!.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture)),
                        new XElement("statonascita", birthState),
                        new XElement("comunenascita", birthPlace),
                        new XElement("tipoturismo", Canonical(ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.TourismType), TourismTypes)!),
                        new XElement("mezzotrasporto", Canonical(ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.Transport), TransportTypes)!),
                        new XElement("esenzioneimposta", ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.CityTaxExemptionCode) ?? "")));
                }
            }

            var partenzeEl = new XElement("partenze");
            foreach (var stay in departingStays)
            {
                foreach (var guest in stay.Guests)
                {
                    partenzeEl.Add(new XElement("partenza",
                        new XElement("idswh", CheckInId(stay, guest)),
                        new XElement("tipoalloggiato", ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.GuestRole)!),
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

    private static readonly string[] TourismTypes =
    [
        "Culturale", "Balneare", "Congressuale/Affari", "Fieristico", "Sportivo/Fitness",
        "Scolastico", "Religioso", "Sociale", "Parchi Tematici", "Termale/Trattamenti salute",
        "Enogastronomico", "Cicloturismo", "Escursionistico/Naturalistico", "Altro motivo", "Non specificato"
    ];

    private static readonly string[] TransportTypes =
    [
        "Auto", "Aereo", "Aereo+Pullman", "Aereo+Navetta/Taxi/Auto", "Aereo+Treno", "Treno",
        "Pullman", "Caravan/Autocaravan", "Barca/Nave/Traghetto", "Moto", "Bicicletta",
        "A piedi", "Altro mezzo", "Non Specificato"
    ];

    private static string? Canonical(string? value, string[] allowed)
        => value is null ? null : allowed.FirstOrDefault(a => string.Equals(a, value.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool IsCode(string? value)
        => value is { Length: 9 } && value.All(c => c is >= '0' and <= '9');

    private static string? ResolveResidenceStateCode(ComplianceGuestSnapshot guest)
    {
        var code = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.ResidenceStateCode);
        if (code is not null)
            return code;
        if (IsItaly(guest.Nation))
            return ItalyComplianceFields.ItalyStateCode;
        var nation = guest.Nation?.Trim();
        return IsCode(nation) ? nation : null;
    }

    /// <summary>Ross1000 check-in identifier, stable across arrival and departure reports, max. 20 characters.</summary>
    public static string CheckInId(ComplianceStaySnapshot stay, ComplianceGuestSnapshot guest)
    {
        var combined = $"{stay.BookingId}-{guest.ClientId}";
        if (combined.Length <= 20)
            return combined;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{stay.BookingId.Length}:{stay.BookingId}:{guest.ClientId}"));
        return Convert.ToHexString(hash)[..20];
    }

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
