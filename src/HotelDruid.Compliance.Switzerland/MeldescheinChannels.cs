using System.Globalization;
using System.Xml.Linq;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Switzerland;

/// <summary>
/// Pluggable registry for Swiss cantonal police guest registration channels (AIG Art. 16 / VZAE Art. 18):
/// - "zh-kapo": Kantonspolizei Zürich (foreign guests XML; optional all guests)
/// - "be-kapo": Kantonspolizei Bern (foreign guests XML)
/// - "ge-police": Police cantonale Genève (e-fiches XML)
/// - "ti-polizia": Polizia cantonale Ticino (LEAR 24h XML, all guests including Swiss nationals)
/// </summary>
public sealed class SwitzerlandPoliceChannelRegistry
{
    private readonly Dictionary<string, IRegionalStatisticsChannel> _channels;

    public SwitzerlandPoliceChannelRegistry(IEnumerable<IRegionalStatisticsChannel>? additional = null)
    {
        _channels = new Dictionary<string, IRegionalStatisticsChannel>(StringComparer.OrdinalIgnoreCase)
        {
            [ZurichKapoChannel.Id] = new ZurichKapoChannel(),
            [BernKapoChannel.Id] = new BernKapoChannel(),
            [GenevaPoliceChannel.Id] = new GenevaPoliceChannel(),
            [TicinoPoliziaChannel.Id] = new TicinoPoliziaChannel()
        };
        if (additional is not null)
        {
            foreach (var ch in additional)
                _channels[ch.ChannelId] = ch;
        }
    }

    public IRegionalStatisticsChannel? Resolve(string? channelId)
    {
        var key = string.IsNullOrWhiteSpace(channelId) ? ZurichKapoChannel.Id : channelId.Trim();
        return _channels.TryGetValue(key, out var ch) ? ch : null;
    }

    public IReadOnlyCollection<IRegionalStatisticsChannel> All => _channels.Values;
}

internal static class SwitzerlandMeldescheinCommon
{
    public const string FederalSpecUrl = "https://www.fedlex.admin.ch/eli/cc/2007/758/de";

    public static IEnumerable<ComplianceStaySnapshot> ArrivalsInPeriod(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate >= context.PeriodFrom
                        && s.ArrivalDate <= context.PeriodTo)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);

    public static IEnumerable<(ComplianceStaySnapshot Stay, ComplianceGuestSnapshot Guest)> SubjectGuests(
        ComplianceGenerationContext context, bool forceAllGuests)
    {
        var includeSwiss = forceAllGuests || (context.Configuration.Compliance?.Switzerland?.Meldeschein?.IncludeSwissNationals ?? false);
        foreach (var stay in ArrivalsInPeriod(context))
        {
            foreach (var guest in stay.Guests)
            {
                if (!includeSwiss && SwitzerlandComplianceFields.IsSwissNational(guest.Nationality))
                    continue;
                yield return (stay, guest);
            }
        }
    }

    public static List<ComplianceMissingItem> Validate(ComplianceGenerationContext context, bool forceAllGuests)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Switzerland?.Meldeschein;
        var err = SwitzerlandComplianceRegistration.ValidateMeldeschein(settings);
        if (err is not null)
        {
            missing.Add(new(SwitzerlandComplianceRegistration.MeldescheinObligationId, "hotel", "system",
                "Meldeschein configuration", "Compliance.Switzerland.Meldeschein", err));
            return missing;
        }

        foreach (var (stay, g) in SubjectGuests(context, forceAllGuests))
        {
            var label = $"{g.FirstName} {g.LastName}".Trim();
            if (string.IsNullOrWhiteSpace(label)) label = $"Guest {g.ClientId}";

            void Req(string? val, string field, string msg)
            {
                if (string.IsNullOrWhiteSpace(val))
                    missing.Add(new(SwitzerlandComplianceRegistration.MeldescheinObligationId, "guest", g.ClientId, label, field, msg));
            }

            Req(g.LastName, "LastName", "Last name is required.");
            Req(g.FirstName, "FirstName", "First name is required.");
            if (g.DateOfBirth is null)
                missing.Add(new(SwitzerlandComplianceRegistration.MeldescheinObligationId, "guest", g.ClientId, label, "DateOfBirth", "Date of birth is required."));
            Req(g.Nationality, "Nationality", "Nationality is required.");
            if (!SwitzerlandComplianceFields.IsSwissNational(g.Nationality))
            {
                Req(g.DocumentType, "DocumentType", "ID/passport type is required for foreign guests (VZAE Art. 18).");
                Req(g.DocumentNumber, "DocumentNumber", "ID/passport number is required for foreign guests (VZAE Art. 18).");
            }
            Req(g.Nation, "Nation", "Country of residence is required.");
        }

        return missing;
    }

    public static ComplianceGeneratedDocument BuildXml(
        ComplianceGenerationContext context,
        string channelId,
        string format,
        string rootElementName,
        string filePrefix,
        bool forceAllGuests)
    {
        var settings = context.Configuration.Compliance!.Switzerland!.Meldeschein!;
        var items = SubjectGuests(context, forceAllGuests).ToList();
        var records = new List<XElement>();

        foreach (var (stay, g) in items)
        {
            records.Add(new XElement("meldeschein",
                new XElement("bookingId", stay.BookingId),
                new XElement("arrivalDate", stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XElement("departureDate", stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XElement("lastName", g.LastName!.Trim()),
                new XElement("firstName", g.FirstName!.Trim()),
                new XElement("dateOfBirth", g.DateOfBirth!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                new XElement("nationality", g.Nationality!.Trim().ToUpperInvariant()),
                new XElement("residenceCountry", g.Nation!.Trim().ToUpperInvariant()),
                string.IsNullOrWhiteSpace(g.City) ? null : new XElement("residenceCity", g.City.Trim()),
                string.IsNullOrWhiteSpace(g.DocumentType) ? null : new XElement("documentType", g.DocumentType.Trim()),
                string.IsNullOrWhiteSpace(g.DocumentNumber) ? null : new XElement("documentNumber", g.DocumentNumber.Trim())));
        }

        var root = new XElement(rootElementName,
            new XAttribute("canton", settings.CantonCode!.Trim().ToUpperInvariant()),
            new XAttribute("channel", channelId),
            new XAttribute("establishmentCode", settings.EstablishmentCode!.Trim()),
            new XAttribute("accommodationName", settings.AccommodationName!.Trim()),
            new XAttribute("periodFrom", context.PeriodFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            new XAttribute("periodTo", context.PeriodTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            records);

        var xml = new XDocument(new XDeclaration("1.0", "utf-8", null), root).ToString();
        var fileName = $"{filePrefix}-{context.PeriodFrom:yyyy-MM-dd}.xml";

        return new ComplianceGeneratedDocument(
            Guid.NewGuid().ToString("N"),
            SwitzerlandComplianceRegistration.CountryCode,
            SwitzerlandComplianceRegistration.MeldescheinObligationId,
            format, fileName, "application/xml; charset=utf-8", xml,
            context.UtcNow, context.PeriodFrom, context.PeriodTo, records.Count, true, "generated",
            new Dictionary<string, object?>
            {
                ["channel"] = channelId,
                ["canton"] = settings.CantonCode!.Trim().ToUpperInvariant(),
                ["records"] = records.Count,
                ["includeSwissNationals"] = forceAllGuests || settings.IncludeSwissNationals
            });
    }
}

public sealed class ZurichKapoChannel : IRegionalStatisticsChannel
{
    public const string Id = "zh-kapo";
    public string ChannelId => Id;
    public string DisplayName => "Kantonspolizei Zürich — eMeldeschein (ZH)";
    public string Format => "ch-zh-meldeschein-xml";
    public string FileExtension => ".xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string? OfficialSpecUrl => SwitzerlandMeldescheinCommon.FederalSpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var m = SwitzerlandMeldescheinCommon.Validate(context, forceAllGuests: false);
        return new(m.Count == 0, m);
    }

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var v = Validate(context);
        if (!v.IsValid) throw new ComplianceValidationException(v);
        return SwitzerlandMeldescheinCommon.BuildXml(context, Id, Format, "kapoZhMeldescheine", "kapo-zh-meldeschein", forceAllGuests: false);
    }
}

public sealed class BernKapoChannel : IRegionalStatisticsChannel
{
    public const string Id = "be-kapo";
    public string ChannelId => Id;
    public string DisplayName => "Kantonspolizei Bern — Meldeschein (BE)";
    public string Format => "ch-be-meldeschein-xml";
    public string FileExtension => ".xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string? OfficialSpecUrl => SwitzerlandMeldescheinCommon.FederalSpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var m = SwitzerlandMeldescheinCommon.Validate(context, forceAllGuests: false);
        return new(m.Count == 0, m);
    }

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var v = Validate(context);
        if (!v.IsValid) throw new ComplianceValidationException(v);
        return SwitzerlandMeldescheinCommon.BuildXml(context, Id, Format, "kapoBeMeldescheine", "kapo-be-meldeschein", forceAllGuests: false);
    }
}

public sealed class GenevaPoliceChannel : IRegionalStatisticsChannel
{
    public const string Id = "ge-police";
    public string ChannelId => Id;
    public string DisplayName => "Police cantonale Genève — e-fiches (GE)";
    public string Format => "ch-ge-efiches-xml";
    public string FileExtension => ".xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string? OfficialSpecUrl => SwitzerlandMeldescheinCommon.FederalSpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var m = SwitzerlandMeldescheinCommon.Validate(context, forceAllGuests: false);
        return new(m.Count == 0, m);
    }

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var v = Validate(context);
        if (!v.IsValid) throw new ComplianceValidationException(v);
        return SwitzerlandMeldescheinCommon.BuildXml(context, Id, Format, "policeGeFiches", "police-ge-efiches", forceAllGuests: false);
    }
}

public sealed class TicinoPoliziaChannel : IRegionalStatisticsChannel
{
    public const string Id = "ti-polizia";
    public const string SpecUrl = "https://www4.ti.ch/di/pol-new/servizi-online/notifiche-degli-ospiti-alla-polizia-no-lear";
    public string ChannelId => Id;
    public string DisplayName => "Polizia cantonale Ticino — Notifiche ospiti 24h (TI)";
    public string Format => "ch-ti-alloggiati-xml";
    public string FileExtension => ".xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string? OfficialSpecUrl => SpecUrl;

    public ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        // Ticino LEAR requires notifying ALL guests (Swiss and foreign) within 24h
        var m = SwitzerlandMeldescheinCommon.Validate(context, forceAllGuests: true);
        return new(m.Count == 0, m);
    }

    public ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var v = Validate(context);
        if (!v.IsValid) throw new ComplianceValidationException(v);
        return SwitzerlandMeldescheinCommon.BuildXml(context, Id, Format, "poliziaTiNotifiche", "polizia-ti-notifiche", forceAllGuests: true);
    }
}
