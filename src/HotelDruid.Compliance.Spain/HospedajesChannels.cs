using System.Globalization;
using System.Text;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Spain;

/// <summary>
/// Pluggable registry for Spanish police guest registration channels:
/// - "ses-hospedajes": National Ministerio del Interior (RD 933/2021) XML
/// - "mossos": Mossos d'Esquadra (Catalonia, replaces SES.HOSPEDAJES)
/// - "ertzaintza": Ertzaintza (Basque Country / Euskadi, replaces SES.HOSPEDAJES)
/// </summary>
public sealed class SpainPoliceChannelRegistry
{
    private readonly Dictionary<string, IRegionalStatisticsChannel> _channels;

    public SpainPoliceChannelRegistry(IEnumerable<IRegionalStatisticsChannel>? additional = null)
    {
        _channels = new Dictionary<string, IRegionalStatisticsChannel>(StringComparer.OrdinalIgnoreCase)
        {
            [SesHospedajesChannel.Id] = new SesHospedajesChannel(),
            [MossosChannel.Id] = new MossosChannel(),
            [ErtzaintzaChannel.Id] = new ErtzaintzaChannel()
        };
        if (additional is not null)
        {
            foreach (var ch in additional)
                _channels[ch.ChannelId] = ch;
        }
    }

    public IRegionalStatisticsChannel? Resolve(string? channelId)
    {
        var key = string.IsNullOrWhiteSpace(channelId) ? SesHospedajesChannel.Id : channelId.Trim();
        return _channels.TryGetValue(key, out var ch) ? ch : null;
    }

    public IReadOnlyList<IRegionalStatisticsChannel> All => _channels.Values.ToList();
}

internal static class SpainHospedajesValidation
{
    internal static readonly HashSet<string> ValidPaymentMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "EFECT", "TARJT", "PLATF", "TRANS", "MOVIL", "TREG", "DESTI", "OTRO"
    };

    internal static readonly HashSet<string> ValidDocTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "NIF", "NIE", "PAS", "OTRO", "DNI", "CIF", "ID", "PASSPORT"
    };

    internal static IEnumerable<ComplianceStaySnapshot> StaysArrivingInPeriod(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate >= context.PeriodFrom
                        && s.ArrivalDate <= context.PeriodTo)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);

    internal static List<ComplianceMissingItem> ValidateCommon(ComplianceGenerationContext context, bool requireRd933ContractFields)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Spain?.Hospedajes;
        var cfgErr = SpainComplianceRegistration.ValidateHospedajes(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                SpainComplianceRegistration.HospedajesObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.Spain.Hospedajes", cfgErr));
        }

        foreach (var stay in StaysArrivingInPeriod(context))
        {
            if (stay.Guests.Count == 0)
            {
                missing.Add(new ComplianceMissingItem(
                    SpainComplianceRegistration.HospedajesObligationId,
                    "booking", stay.BookingId, $"Booking {stay.BookingId}", "Guests",
                    "Booking has no registered guests for police reporting."));
                continue;
            }

            foreach (var guest in stay.Guests)
            {
                var label = FormatGuestLabel(stay, guest);
                void Add(string field, string msg) => missing.Add(new ComplianceMissingItem(
                    SpainComplianceRegistration.HospedajesObligationId, "guest", guest.ClientId, label, field, msg));

                if (string.IsNullOrWhiteSpace(guest.LastName)) Add("LastName", "First surname (apellido1) is required.");
                if (string.IsNullOrWhiteSpace(guest.FirstName)) Add("FirstName", "First name (nombre) is required.");
                if (guest.DateOfBirth is null) Add("DateOfBirth", "Date of birth is required.");
                if (string.IsNullOrWhiteSpace(guest.Nationality)) Add("Nationality", "Nationality is required.");
                if (string.IsNullOrWhiteSpace(guest.Gender)) Add("Gender", "Sex (H/M/O) is required.");

                var isMinorUnder14 = guest.DateOfBirth is DateTime dob && IsUnder14(dob, stay.ArrivalDate);
                if (!isMinorUnder14)
                {
                    if (string.IsNullOrWhiteSpace(guest.DocumentType) || !ValidDocTypes.Contains(guest.DocumentType.Trim()))
                        Add("DocumentType", "Document type (NIF, NIE, PAS, OTRO) is required for guests aged >= 14.");
                    if (string.IsNullOrWhiteSpace(guest.DocumentNumber))
                        Add("DocumentNumber", "Document number is required for guests aged >= 14.");
                }
                else if (requireRd933ContractFields && SpainComplianceFields.GetBag(guest, SpainComplianceFields.MinorKinship) is null)
                {
                    Add(SpainComplianceFields.MinorKinship, "Kinship relationship (parentesco) is required for minors under 14 under RD 933/2021.");
                }

                if (requireRd933ContractFields)
                {
                    if (IsSpanish(guest.Nationality) && SpainComplianceFields.GetBag(guest, SpainComplianceFields.SecondSurname) is null)
                        Add(SpainComplianceFields.SecondSurname, "Second surname (apellido2) is required for Spanish nationals under RD 933/2021.");
                    if (SpainComplianceFields.GetBag(guest, SpainComplianceFields.StreetAddress) is null)
                        Add(SpainComplianceFields.StreetAddress, "Residence street address is required under RD 933/2021.");
                    if (SpainComplianceFields.GetBag(guest, SpainComplianceFields.PostalCode) is null)
                        Add(SpainComplianceFields.PostalCode, "Residence postal code is required under RD 933/2021.");
                    if (string.IsNullOrWhiteSpace(guest.City))
                        Add("City", "Residence city is required under RD 933/2021.");
                    if (string.IsNullOrWhiteSpace(guest.Nation))
                        Add("Nation", "Residence country is required under RD 933/2021.");
                    if (SpainComplianceFields.GetBag(guest, SpainComplianceFields.ContactPhoneOrEmail) is null)
                        Add(SpainComplianceFields.ContactPhoneOrEmail, "At least one contact detail (telephone or email) is required under RD 933/2021.");

                    var pay = SpainComplianceFields.GetBag(guest, SpainComplianceFields.PaymentMethod);
                    if (pay is null || !ValidPaymentMethods.Contains(pay))
                        Add(SpainComplianceFields.PaymentMethod, "Contract payment method (EFECT, TARJT, PLATF, TRANS, MOVIL, TREG, DESTI, OTRO) is required under RD 933/2021.");
                }
            }
        }

        return missing;
    }

    internal static bool IsUnder14(DateTime dob, DateOnly arrival)
    {
        var d = DateOnly.FromDateTime(dob);
        var age = arrival.Year - d.Year;
        if (arrival < d.AddYears(age)) age--;
        return age < 14;
    }

    internal static bool IsSpanish(string? nationality)
    {
        var n = (nationality ?? "").Trim().ToUpperInvariant();
        return n is "ES" or "ESP" or "SPAIN" or "ESPAÑA" or "ESPANA";
    }

    internal static string NormalizeDocType(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "DNI" or "NIF" => "NIF",
        "NIE" => "NIE",
        "PAS" or "PASSPORT" => "PAS",
        _ => "OTRO"
    };

    internal static string NormalizeSex(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "M" or "H" or "MALE" or "HOMBRE" => "H",
        "F" or "W" or "FEMALE" or "MUJER" => "M",
        _ => "O"
    };

    internal static string FormatGuestLabel(ComplianceStaySnapshot stay, ComplianceGuestSnapshot guest)
    {
        var name = string.Join(' ', new[] { guest.FirstName, guest.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return string.IsNullOrWhiteSpace(name) ? $"Booking {stay.BookingId} / Guest {guest.ClientId}" : $"{name} (Booking {stay.BookingId})";
    }
}

public sealed class SesHospedajesChannel : IRegionalStatisticsChannel
{
    public const string Id = "ses-hospedajes";
    public const string SpecUrl = "https://www.boe.es/eli/es/rd/2021/10/26/933/con";

    public string ChannelId => Id;
    public string DisplayName => "Ministerio del Interior — SES.HOSPEDAJES (RD 933/2021)";
    public string Format => "es-ses-hospedajes-xml";
    public string FileExtension => ".xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string? OfficialSpecUrl => SpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = SpainHospedajesValidation.ValidateCommon(context, requireRd933ContractFields: true);
        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Spain!.Hospedajes!;
        var commType = (settings.CommunicationType ?? "PV").Trim().ToUpperInvariant();
        var stays = SpainHospedajesValidation.StaysArrivingInPeriod(context).ToList();
        var solicitudes = new List<XElement>();
        var totalTravelers = 0;

        foreach (var stay in stays)
        {
            var firstGuest = stay.Guests[0];
            var contractRef = SpainComplianceFields.GetBag(firstGuest, SpainComplianceFields.ContractReference) ?? stay.BookingId;
            var paymentMethod = (SpainComplianceFields.GetBag(firstGuest, SpainComplianceFields.PaymentMethod) ?? "OTRO").ToUpperInvariant();

            var com = new XElement("comunicacion",
                new XElement("contrato",
                    new XElement("referencia", contractRef),
                    new XElement("fechaContrato", stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("fechaEntrada", stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T14:00:00"),
                    new XElement("fechaSalida", stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T11:00:00"),
                    new XElement("numPersonas", stay.Guests.Count.ToString(CultureInfo.InvariantCulture)),
                    new XElement("numHabitaciones", "1"),
                    new XElement("pago",
                        new XElement("tipoPago", paymentMethod),
                        new XElement("fechaPago", stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)))));

            foreach (var guest in stay.Guests)
            {
                totalTravelers++;
                var contact = SpainComplianceFields.GetBag(guest, SpainComplianceFields.ContactPhoneOrEmail) ?? "";
                var isEmail = contact.Contains('@');
                var persona = new XElement("persona",
                    new XElement("rol", "VI"),
                    new XElement("nombre", guest.FirstName!.Trim()),
                    new XElement("apellido1", guest.LastName!.Trim()));

                var ap2 = SpainComplianceFields.GetBag(guest, SpainComplianceFields.SecondSurname);
                if (ap2 is not null) persona.Add(new XElement("apellido2", ap2));

                if (!SpainHospedajesValidation.IsUnder14(guest.DateOfBirth!.Value, stay.ArrivalDate))
                {
                    persona.Add(new XElement("tipoDocumento", SpainHospedajesValidation.NormalizeDocType(guest.DocumentType)));
                    persona.Add(new XElement("numeroDocumento", guest.DocumentNumber!.Trim()));
                    var soporte = SpainComplianceFields.GetBag(guest, SpainComplianceFields.DocumentSupportNumber);
                    if (soporte is not null) persona.Add(new XElement("soporteDocumento", soporte));
                }
                else
                {
                    persona.Add(new XElement("parentesco", SpainComplianceFields.GetBag(guest, SpainComplianceFields.MinorKinship) ?? "OT"));
                }

                persona.Add(new XElement("fechaNacimiento", guest.DateOfBirth.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
                persona.Add(new XElement("nacionalidad", guest.Nationality!.Trim().ToUpperInvariant()));
                persona.Add(new XElement("sexo", SpainHospedajesValidation.NormalizeSex(guest.Gender)));
                persona.Add(new XElement("direccion",
                    new XElement("direccion", SpainComplianceFields.GetBag(guest, SpainComplianceFields.StreetAddress) ?? ""),
                    new XElement("codigoPostal", SpainComplianceFields.GetBag(guest, SpainComplianceFields.PostalCode) ?? ""),
                    new XElement("nombreMunicipio", guest.City!.Trim()),
                    new XElement("pais", guest.Nation!.Trim().ToUpperInvariant())));
                persona.Add(new XElement(isEmail ? "correo" : "telefono", contact));

                com.Add(persona);
            }

            solicitudes.Add(new XElement("solicitud",
                new XElement("codigoEstablecimiento", settings.EstablishmentCode!.Trim()),
                com));
        }

        XNamespace ns = "http://www.neg.hospedajes.mir.es/altaParteHospedaje";
        var root = new XElement(ns + "peticion",
            new XElement("cabecera",
                new XElement("codigoArrendador", settings.LandlordCode!.Trim()),
                new XElement("aplicacion", "HotelDruid"),
                new XElement("tipoOperacion", "A"),
                new XElement("tipoComunicacion", commType)),
            solicitudes);

        var xml = new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString();
        var fileName = $"ses-hospedajes-{commType.ToLowerInvariant()}-{context.PeriodFrom:yyyy-MM-dd}.xml";

        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SpainComplianceRegistration.CountryCode,
            SpainComplianceRegistration.HospedajesObligationId,
            Format, fileName, ContentType, xml,
            context.UtcNow, context.PeriodFrom, context.PeriodTo, totalTravelers, true, "generated",
            new Dictionary<string, object?>
            {
                ["channel"] = Id,
                ["communicationType"] = commType,
                ["bookings"] = stays.Count,
                ["travelers"] = totalTravelers,
                ["retentionYears"] = 3
            });
    }
}

public sealed class MossosChannel : IRegionalStatisticsChannel
{
    public const string Id = "mossos";
    public const string SpecUrl = "https://web.gencat.cat/ca/tramits/tramits-temes/Registre-de-viatgers-destabliments-dhostalatge";

    public string ChannelId => Id;
    public string DisplayName => "Mossos d'Esquadra — Registre de Viatgers (Catalonia)";
    public string Format => "es-mossos-viatgers-txt";
    public string FileExtension => ".txt";
    public string ContentType => "text/plain; charset=utf-8";
    public string? OfficialSpecUrl => SpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = SpainHospedajesValidation.ValidateCommon(context, requireRd933ContractFields: false);
        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Spain!.Hospedajes!;
        var stays = SpainHospedajesValidation.StaysArrivingInPeriod(context).ToList();
        var sb = new StringBuilder();
        sb.Append("1|").Append(settings.EstablishmentCode!.Trim()).Append('|')
          .Append(context.HotelName ?? "").Append('|')
          .Append(context.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('|')
          .Append(context.UtcNow.ToString("HHmm", CultureInfo.InvariantCulture)).Append('\n');

        var count = 0;
        foreach (var stay in stays)
        {
            foreach (var g in stay.Guests)
            {
                count++;
                var ap2 = SpainComplianceFields.GetBag(g, SpainComplianceFields.SecondSurname) ?? "";
                sb.Append("2|")
                  .Append(g.DocumentNumber ?? "").Append('|')
                  .Append(SpainHospedajesValidation.NormalizeDocType(g.DocumentType)).Append('|')
                  .Append(g.LastName!.Trim()).Append('|')
                  .Append(ap2).Append('|')
                  .Append(g.FirstName!.Trim()).Append('|')
                  .Append(SpainHospedajesValidation.NormalizeSex(g.Gender)).Append('|')
                  .Append(g.DateOfBirth!.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('|')
                  .Append(g.Nationality!.Trim().ToUpperInvariant()).Append('|')
                  .Append(stay.ArrivalDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SpainComplianceRegistration.CountryCode,
            SpainComplianceRegistration.HospedajesObligationId,
            Format, $"mossos-viatgers-{context.PeriodFrom:yyyy-MM-dd}.txt", ContentType, sb.ToString(),
            context.UtcNow, context.PeriodFrom, context.PeriodTo, count, true, "generated",
            new Dictionary<string, object?> { ["channel"] = Id, ["bookings"] = stays.Count, ["travelers"] = count, ["retentionYears"] = 3 });
    }
}

public sealed class ErtzaintzaChannel : IRegionalStatisticsChannel
{
    public const string Id = "ertzaintza";
    public const string SpecUrl = "https://www.ertzaintza.euskadi.eus/";

    public string ChannelId => Id;
    public string DisplayName => "Ertzaintza — Registro de Viajeros (Basque Country / Euskadi)";
    public string Format => "es-ertzaintza-viajeros-txt";
    public string FileExtension => ".txt";
    public string ContentType => "text/plain; charset=utf-8";
    public string? OfficialSpecUrl => SpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = SpainHospedajesValidation.ValidateCommon(context, requireRd933ContractFields: false);
        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Spain!.Hospedajes!;
        var stays = SpainHospedajesValidation.StaysArrivingInPeriod(context).ToList();
        var sb = new StringBuilder();
        sb.Append("1|").Append(settings.EstablishmentCode!.Trim()).Append('|')
          .Append(context.HotelName ?? "").Append('|')
          .Append(context.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('\n');

        var count = 0;
        foreach (var stay in stays)
        {
            foreach (var g in stay.Guests)
            {
                count++;
                var ap2 = SpainComplianceFields.GetBag(g, SpainComplianceFields.SecondSurname) ?? "";
                sb.Append("2|")
                  .Append(g.DocumentNumber ?? "").Append('|')
                  .Append(SpainHospedajesValidation.NormalizeDocType(g.DocumentType)).Append('|')
                  .Append(g.LastName!.Trim()).Append('|')
                  .Append(ap2).Append('|')
                  .Append(g.FirstName!.Trim()).Append('|')
                  .Append(SpainHospedajesValidation.NormalizeSex(g.Gender)).Append('|')
                  .Append(g.DateOfBirth!.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('|')
                  .Append(g.Nationality!.Trim().ToUpperInvariant()).Append('|')
                  .Append(stay.ArrivalDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture)).Append('\n');
            }
        }

        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SpainComplianceRegistration.CountryCode,
            SpainComplianceRegistration.HospedajesObligationId,
            Format, $"ertzaintza-viajeros-{context.PeriodFrom:yyyy-MM-dd}.txt", ContentType, sb.ToString(),
            context.UtcNow, context.PeriodFrom, context.PeriodTo, count, true, "generated",
            new Dictionary<string, object?> { ["channel"] = Id, ["bookings"] = stays.Count, ["travelers"] = count, ["retentionYears"] = 3 });
    }
}
