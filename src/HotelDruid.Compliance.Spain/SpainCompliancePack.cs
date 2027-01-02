using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Spain;

public static class SpainCompliancePackFactory
{
    public static ICountryCompliancePack Create() => new SpainCompliancePack();
}

public sealed partial class SpainCompliancePack : ICountryCompliancePack
{
    private readonly SpainPoliceChannelRegistry _policeChannels;

    public SpainCompliancePack(IEnumerable<IRegionalStatisticsChannel>? additionalPoliceChannels = null)
    {
        _policeChannels = new SpainPoliceChannelRegistry(additionalPoliceChannels);
    }

    public string CountryCode => SpainComplianceRegistration.CountryCode;
    public string CountryName => "Spain";
    public string PackId => SpainComplianceRegistration.PackId;
    public string DisplayName => "Spain Compliance Pack (SES.HOSPEDAJES / Mossos / Ertzaintza, INE EOH, VeriFactu, IEET/ITS)";

    public CompliancePackDescriptor Describe() => new(
        CountryCode: CountryCode,
        CountryName: CountryName,
        PackId: PackId,
        DisplayName: DisplayName,
        Description: "Optional Spanish hospitality compliance pack: SES.HOSPEDAJES / Mossos / Ertzaintza (RD 933/2021), INE EOH monthly statistics, VeriFactu (RD 1007/2023), and regional tourist taxes (Catalonia IEET, Balearic ITS).",
        Obligations:
        [
            new ComplianceObligationDescriptor(
                ObligationId: SpainComplianceRegistration.HospedajesObligationId,
                CountryCode: CountryCode,
                Name: "Guest & Contract Registration (SES.HOSPEDAJES / Mossos / Ertzaintza)",
                Category: "police",
                Description: "RD 933/2021 guest and contract registration with pluggable police channels: SES.HOSPEDAJES (Ministerio del Interior XML, PV/RH with contract & payment method), Mossos d'Esquadra (Catalonia), and Ertzaintza (Basque Country).",
                RequiredToCollect: SpainComplianceFields.HospedajesGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "es-ses-hospedajes-xml",
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Within 24 hours of booking/contract confirmation (RH) or guest check-in (PV); retain 3 years from stay end (RD 933/2021 Art. 5–6).",
                    Frequency: "Daily / within 24h",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Real Decreto 933/2021 (SES.HOSPEDAJES) / Mossos / Ertzaintza",
                    OfficialSpecUrl: SesHospedajesChannel.SpecUrl),
                RequiredSettingsKeys: ["Compliance.Spain.Hospedajes.Channel", "Compliance.Spain.Hospedajes.EstablishmentCode"],
                LinkedExistingAddOn: false),

            new ComplianceObligationDescriptor(
                ObligationId: SpainComplianceRegistration.IneEohObligationId,
                CountryCode: CountryCode,
                Name: "INE Encuesta de Ocupación Hotelera (EOH)",
                Category: "statistics",
                Description: "Monthly hotel occupancy survey XML (ARCE / IRIA schema family) with daily arrivals, departures, overnight stays by residence, and occupied rooms.",
                RequiredToCollect: SpainComplianceFields.IneEohGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: IneEohFormatter.Format,
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Monthly via INE IRIA (www.iria.ine.es), typically within the first 7 days of the following month.",
                    Frequency: "Monthly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "INE Encuesta de Ocupación Hotelera (IRIA XML Manual Feb 2026)",
                    OfficialSpecUrl: IneEohFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Spain.IneEoh.EstablishmentOrderNumber", "Compliance.Spain.IneEoh.InformantEmail", "Compliance.Spain.IneEoh.ProvinceCode"],
                LinkedExistingAddOn: false),

            new ComplianceObligationDescriptor(
                ObligationId: SpainComplianceRegistration.VeriFactuObligationId,
                CountryCode: CountryCode,
                Name: "VeriFactu Invoicing Records (RD 1007/2023)",
                Category: "einvoice",
                Description: "SHA-256 hash-chained RegistroFacturacionAlta XML and AEAT QR validation URLs per Orden HAC/1177/2024. Software producers since 29 Jul 2025; taxpayers postponed to 6 Oct 2028 by RDL 43/2026 (TicketBAI deferred).",
                RequiredToCollect:
                [
                    new("Compliance.Spain.VeriFactu.IssuerNif", "hotel", "Issuer NIF/CIF", "9-character Spanish tax ID.", true, "B12345678"),
                    new("Compliance.Spain.VeriFactu.IssuerName", "hotel", "Issuer legal name", "NombreRazon of the issuer.", true)
                ],
                Delivery: new ComplianceDeliverySpec(
                    Format: VeriFactuFormatter.Format,
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Immediate / real-time on invoice issuance in VeriFactu mode (mandatory for taxpayers from 6 Oct 2028 under RDL 43/2026); retain 4y tax (LGT) / 6y commercial.",
                    Frequency: "Per invoice / daily batch",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "RD 1007/2023, Orden HAC/1177/2024 & RDL 43/2026",
                    OfficialSpecUrl: VeriFactuFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Spain.VeriFactu.IssuerNif", "Compliance.Spain.VeriFactu.IssuerName"],
                LinkedExistingAddOn: false),

            new ComplianceObligationDescriptor(
                ObligationId: SpainComplianceRegistration.TouristTaxObligationId,
                CountryCode: CountryCode,
                Name: "Regional Tourist Taxes (Catalonia IEET / Balearic ITS)",
                Category: "city-tax",
                Description: "Periodic regional tourist tax return CSV built on CityTaxTotal (Catalonia IEET Modelo 950 with 7-night cap & RTC registry, Balearic Islands ITS Modelo 710/717, or custom statute).",
                RequiredToCollect: SpainComplianceFields.TouristTaxGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: SpainTouristTaxFormatter.Format,
                    FileExtension: ".csv",
                    ContentType: "text/csv; charset=utf-8",
                    DeadlineRule: "Catalonia IEET Modelo 950: semi-annual (1–20 Apr for Oct–Mar; 1–20 Oct for Apr–Sep). Balearic ITS: per ATIB calendar.",
                    Frequency: "Semi-annual / quarterly / annual",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "ATC Catalonia IEET (Modelo 950) & ATIB Balearic ITS",
                    OfficialSpecUrl: SpainTouristTaxFormatter.CataloniaIeetSpecUrl),
                RequiredSettingsKeys: ["Compliance.Spain.TouristTax.RegionProfile", "Compliance.Spain.TouristTax.MunicipalityName"],
                LinkedExistingAddOn: false)
        ]);

    public bool IsPackEnabled(SystemConfiguration? config) => SpainComplianceRegistration.IsPackEnabled(config);

    public bool IsObligationEnabled(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config)) return false;
        var es = config!.Compliance?.Spain;
        return obligationId.ToLowerInvariant() switch
        {
            SpainComplianceRegistration.HospedajesObligationId => es?.Hospedajes?.Enabled == true,
            SpainComplianceRegistration.IneEohObligationId => es?.IneEoh?.Enabled == true,
            SpainComplianceRegistration.TicketBaiObligationId => config.Compliance?.Spain?.TicketBai?.Enabled == true,
            SpainComplianceRegistration.VeriFactuObligationId => es?.VeriFactu?.Enabled == true,
            SpainComplianceRegistration.TouristTaxObligationId => es?.TouristTax?.Enabled == true,
            _ => false
        };
    }

    public string? ValidateConfiguration(SystemConfiguration? config, string? obligationId = null)
    {
        if (config?.Compliance?.Spain is null) return null;
        var es = config.Compliance.Spain;
        if (string.IsNullOrWhiteSpace(obligationId))
            return SpainComplianceRegistration.ValidateSettings(config.CountryCode, es);

        return obligationId.ToLowerInvariant() switch
        {
            SpainComplianceRegistration.HospedajesObligationId => SpainComplianceRegistration.ValidateHospedajes(es.Hospedajes),
            SpainComplianceRegistration.IneEohObligationId => SpainComplianceRegistration.ValidateIneEoh(es.IneEoh),
            SpainComplianceRegistration.VeriFactuObligationId => SpainComplianceRegistration.ValidateVeriFactu(es.VeriFactu),
            SpainComplianceRegistration.TouristTaxObligationId => SpainComplianceRegistration.ValidateTouristTax(es.TouristTax),
            _ => $"Unknown Spain compliance obligation '{obligationId}'."
        };
    }

    public IReadOnlyList<ComplianceFieldRequirement> GetActiveGuestFields(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return [];
        var fields = new List<ComplianceFieldRequirement>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IEnumerable<ComplianceFieldRequirement> list)
        {
            foreach (var f in list)
                if (seen.Add(f.FieldKey)) fields.Add(f);
        }

        if (IsObligationEnabled(config, SpainComplianceRegistration.HospedajesObligationId))
            AddRange(SpainComplianceFields.HospedajesGuestFields);
        if (IsObligationEnabled(config, SpainComplianceRegistration.IneEohObligationId))
            AddRange(SpainComplianceFields.IneEohGuestFields);
        if (IsObligationEnabled(config, SpainComplianceRegistration.TouristTaxObligationId))
            AddRange(SpainComplianceFields.TouristTaxGuestFields);

        return fields;
    }

    public ComplianceValidationResult ValidateObligation(string obligationId, ComplianceGenerationContext context)
    {
        if (!IsObligationEnabled(context.Configuration, obligationId))
        {
            return new ComplianceValidationResult(false,
            [
                new ComplianceMissingItem(obligationId, "hotel", "system", "Spain Compliance", obligationId,
                    $"Obligation '{obligationId}' is disabled for this hotel.")
            ]);
        }

        return obligationId.ToLowerInvariant() switch
        {
            SpainComplianceRegistration.HospedajesObligationId => ResolvePoliceChannel(context).Validate(context),
            SpainComplianceRegistration.IneEohObligationId => IneEohFormatter.Validate(context),
            SpainComplianceRegistration.VeriFactuObligationId => VeriFactuFormatter.Validate(context),
            SpainComplianceRegistration.TicketBaiObligationId => TicketBaiFormatter.Validate(context),
            SpainComplianceRegistration.TouristTaxObligationId => SpainTouristTaxFormatter.Validate(context),
            _ => new ComplianceValidationResult(false,
            [
                new ComplianceMissingItem(obligationId, "hotel", "system", "Spain Compliance", obligationId,
                    $"Unknown Spain compliance obligation '{obligationId}'.")
            ])
        };
    }

    public ComplianceGeneratedDocument GenerateObligation(string obligationId, ComplianceGenerationContext context)
    {
        if (!IsObligationEnabled(context.Configuration, obligationId))
        {
            throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                new ComplianceMissingItem(obligationId, "hotel", "system", "Spain Compliance", obligationId,
                    $"Obligation '{obligationId}' is disabled for this hotel.")
            ]));
        }

        return obligationId.ToLowerInvariant() switch
        {
            SpainComplianceRegistration.HospedajesObligationId => ResolvePoliceChannel(context).Generate(context),
            SpainComplianceRegistration.IneEohObligationId => IneEohFormatter.Generate(context),
            SpainComplianceRegistration.VeriFactuObligationId => VeriFactuFormatter.Generate(context),
            SpainComplianceRegistration.TicketBaiObligationId => TicketBaiFormatter.Generate(context),
            SpainComplianceRegistration.TouristTaxObligationId => SpainTouristTaxFormatter.Generate(context),
            _ => throw new InvalidOperationException($"Unknown Spain compliance obligation '{obligationId}'.")
        };
    }

    private IRegionalStatisticsChannel ResolvePoliceChannel(ComplianceGenerationContext context)
    {
        var channelId = !string.IsNullOrWhiteSpace(context.RegionalChannelOverride)
            ? context.RegionalChannelOverride
            : context.Configuration.Compliance?.Spain?.Hospedajes?.Channel;
        return _policeChannels.Resolve(channelId)
            ?? throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                new ComplianceMissingItem(SpainComplianceRegistration.HospedajesObligationId, "hotel", "system",
                    "Police channel", "Compliance.Spain.Hospedajes.Channel",
                    $"Unknown Spanish police channel '{channelId}'. Supported: {string.Join(", ", _policeChannels.All.Select(c => c.ChannelId))}.")
            ]));
    }

    public string? ValidatePackConfiguration(SystemConfiguration? config)
        => SpainComplianceRegistration.ValidateSettings(config?.CountryCode, config?.Compliance?.Spain);

    public string? ValidateObligationConfiguration(SystemConfiguration? config, string obligationId)
    {
        var es = config?.Compliance?.Spain;
        return obligationId.ToLowerInvariant() switch
        {
            SpainComplianceRegistration.HospedajesObligationId => SpainComplianceRegistration.ValidateHospedajes(es?.Hospedajes),
            SpainComplianceRegistration.IneEohObligationId => SpainComplianceRegistration.ValidateIneEoh(es?.IneEoh),
            SpainComplianceRegistration.VeriFactuObligationId => SpainComplianceRegistration.ValidateVeriFactu(es?.VeriFactu),
            SpainComplianceRegistration.TouristTaxObligationId => SpainComplianceRegistration.ValidateTouristTax(es?.TouristTax),
            _ => $"Unknown Spain compliance obligation '{obligationId}'."
        };
    }

    public IReadOnlyList<McpToolDefinition> GetMcpTools(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return Array.Empty<McpToolDefinition>();
        return
        [
            new McpToolDefinition(
                Name: "compliance_es_validate",
                Title: "Validate Spain compliance obligation",
                Description: "Validate guest/hotel readiness for a Spain compliance obligation (hospedajes-es, ine-eoh, verifactu-es, tourist-tax-es) and list missing fields.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/validate",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('ES')."),
                    new("obligationId", "route", "string", true, "Obligation id: hospedajes-es, ine-eoh, verifactu-es, or tourist-tax-es.")
                ],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd), and regionalChannel.",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false), new("regionalChannel", "string", false)],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_es_generate",
                Title: "Generate Spain compliance document",
                Description: "Generate and store a Spain compliance export file (SES.HOSPEDAJES/Mossos/Ertzaintza XML, INE EOH XML, VeriFactu XML, or regional tourist tax CSV). Refuses with HTTP 400 if required fields are missing.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/generate",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('ES')."),
                    new("obligationId", "route", "string", true, "Obligation id: hospedajes-es, ine-eoh, verifactu-es, or tourist-tax-es.")
                ],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd), and regionalChannel.",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false), new("regionalChannel", "string", false)],
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_es_list_documents",
                Title: "List Spain compliance documents",
                Description: "List stored Spain compliance export history, optionally filtered by obligationId.",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/{countryCode}/documents",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('ES')."),
                    new("obligationId", "query", "string", false, "Optional obligation filter.")
                ],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_es_run_due",
                Title: "Run due Spain compliance obligations",
                Description: "Execute all enabled and configured Spain compliance obligations for the current period.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/run-due",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('ES').")
                ],
                AddOnId: PackId)
        ];
    }

    public IReadOnlyList<EventTypeDescriptor> GetEventTypes(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return [];
        return
        [
            new("compliance.es.document_generated", "compliance", "A Spanish compliance file (SES.HOSPEDAJES/Mossos/Ertzaintza, INE EOH, VeriFactu, or IEET/ITS) was generated.", PackId),
            new("compliance.es.validation_failed", "compliance", "A Spanish compliance generation or run-due check failed due to missing required data.", PackId),
            new("compliance.es.run_due_completed", "compliance", "A one-shot Spain compliance run-due execution finished.", PackId)
        ];
    }

    public IReadOnlyList<PrivacyRetentionHold> EvaluateRetention(PrivacyRetentionContext context, DateOnly asOfDate)
    {
        if (!IsPackEnabled(context.Configuration)) return [];
        var holds = new List<PrivacyRetentionHold>();

        // RD 933/2021 Art. 5.3: 3-year retention from end of stay for guest/contract registrations
        if (context.Category == PrivacyRecordCategory.GuestRegistration
            && IsObligationEnabled(context.Configuration, SpainComplianceRegistration.HospedajesObligationId)
            && context.ReferenceDate is DateOnly stayEnd)
        {
            var until = stayEnd.AddYears(3);
            if (until >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    "compliance-es:rd933-3y", PackId,
                    "Spanish RD 933/2021 Art. 5.3 requires retaining guest and contract registration records for 3 years from the end of the stay.",
                    PrivacyEraseAction.Retain, until, 3));
            }
        }

        // LGT Art. 66–70 (4 years tax) + Código de Comercio Art. 30 (6 years commercial invoices/ledgers)
        if ((context.Category == PrivacyRecordCategory.Invoice || context.Category == PrivacyRecordCategory.Folio
             || context.Category == PrivacyRecordCategory.Booking)
            && (IsObligationEnabled(context.Configuration, SpainComplianceRegistration.VeriFactuObligationId)
                || IsObligationEnabled(context.Configuration, SpainComplianceRegistration.TouristTaxObligationId))
            && context.ReferenceDate is DateOnly fiscalDate)
        {
            var until = new DateOnly(fiscalDate.Year + 6, 12, 31);
            if (until >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    "compliance-es:ccom-6y", PackId,
                    "Spanish Código de Comercio Art. 30 (and LGT Art. 66–70) requires retaining billing and tax records for 6 years from calendar year-end.",
                    PrivacyEraseAction.Retain, until, 6));
            }
        }

        return holds;
    }
}
