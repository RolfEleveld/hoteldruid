using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Switzerland;

public static class SwitzerlandCompliancePackFactory
{
    public static ICountryCompliancePack Create() => new SwitzerlandCompliancePack();
}

/// <summary>
/// Switzerland country compliance pack covering:
/// 1. Cantonal Guest Registration (Meldeschein / Gästemeldung, AIG Art. 16 / VZAE Art. 18) with pluggable channels (zh-kapo, be-kapo, ge-police, ti-polizia)
/// 2. BFS HESTA monthly accommodation statistics XML (deadline: 10th of following month)
/// 3. Swiss QR-bill (SIX Swiss Payment Standards v2.3 SPC 0200, QR-IBAN + mandatory structured address "S", dated CH VAT from runtime rate table; eBill open note)
/// 4. Cantonal / Municipal Kurtaxe / Beherbergungsabgabe / Taxe de séjour CSV backed by runtime date-effective rate tables (Zurich, Geneva, Lucerne)
/// </summary>
public sealed partial class SwitzerlandCompliancePack : ICountryCompliancePack
{
    public const string EventDocumentGenerated = "compliance.ch.document_generated";
    public const string EventValidationFailed = "compliance.ch.validation_failed";

    private readonly SwitzerlandPoliceChannelRegistry _policeChannels = new();

    public string CountryCode => SwitzerlandComplianceRegistration.CountryCode;
    public string CountryName => "Switzerland";
    public string PackId => SwitzerlandComplianceRegistration.PackId;
    public string DisplayName => "Switzerland Compliance Pack (Meldeschein, BFS HESTA, QR-bill, Kurtaxe)";

    public CompliancePackDescriptor Describe() => new(
        CountryCode: CountryCode,
        CountryName: CountryName,
        PackId: PackId,
        DisplayName: DisplayName,
        Description: "Optional Swiss hospitality compliance pack: cantonal Meldeschein (AIG Art. 16 / VZAE Art. 18), BFS HESTA monthly XML, SIX QR-bill v2.3 (with dated VAT table), and cantonal/municipal Kurtaxe / Taxe de séjour.",
        Obligations:
        [
            new ComplianceObligationDescriptor(
                ObligationId: SwitzerlandComplianceRegistration.MeldescheinObligationId,
                CountryCode: CountryCode,
                Name: "Cantonal Meldeschein / Gästemeldung (AIG Art. 16 / VZAE Art. 18)",
                Category: "police",
                Description: "Foreign-guest registration (all guests in Ticino LEAR) with pluggable cantonal police channels: zh-kapo (Zürich), be-kapo (Bern), ge-police (Genève), ti-polizia (Ticino).",
                RequiredToCollect: SwitzerlandComplianceFields.MeldescheinGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "ch-zh-meldeschein-xml",
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "On arrival / within 24 hours per cantonal police rule (AIG Art. 16 / VZAE Art. 18; Ticino LEAR 24h).",
                    Frequency: "Daily / per arrival",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "AIG Art. 16 / VZAE Art. 18 & Cantonal Police Channels",
                    OfficialSpecUrl: SwitzerlandMeldescheinCommon.FederalSpecUrl),
                RequiredSettingsKeys: [
                    "Compliance.Switzerland.Meldeschein.CantonCode",
                    "Compliance.Switzerland.Meldeschein.EstablishmentCode",
                    "Compliance.Switzerland.Meldeschein.AccommodationName"
                ],
                LinkedExistingAddOn: false),

            new ComplianceObligationDescriptor(
                ObligationId: SwitzerlandComplianceRegistration.HestaObligationId,
                CountryCode: CountryCode,
                Name: "BFS HESTA (Monthly Accommodation Statistics)",
                Category: "statistics",
                Description: "Monthly arrivals, overnight stays, and room/bed capacity by guest country of residence for the Swiss Federal Statistical Office (BFS) eHESTA / E-Survey portal.",
                RequiredToCollect: SwitzerlandComplianceFields.HestaGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: HestaFormatter.Format,
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Monthly by the 10th of the following month via BFS eHESTA (E-Survey) or hotelstatistik@bfs.admin.ch.",
                    Frequency: "Monthly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "BFS Beherbergungsstatistik (HESTA)",
                    OfficialSpecUrl: HestaFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: [
                    "Compliance.Switzerland.Hesta.BurNumber",
                    "Compliance.Switzerland.Hesta.EstablishmentName",
                    "Compliance.Switzerland.Hesta.AvailableRooms",
                    "Compliance.Switzerland.Hesta.AvailableBeds"
                ],
                LinkedExistingAddOn: false),

            new ComplianceObligationDescriptor(
                ObligationId: SwitzerlandComplianceRegistration.QrBillObligationId,
                CountryCode: CountryCode,
                Name: "Swiss QR-bill (SIX SPS v2.3) & Dated VAT",
                Category: "invoicing",
                Description: "Generates SIX Swiss Payment Standards v2.3 SPC 0200 payloads with QR-IBAN (QRR Mod-10) and mandatory structured address (Type S, since 21 Nov 2025), linked to dated CH VAT rates (8.1% / 3.8% since 2024) in the runtime rate table. SIX eBill noted as future integration.",
                RequiredToCollect: SwitzerlandComplianceFields.QrBillFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: QrBillFormatter.Format,
                    FileExtension: ".txt",
                    ContentType: "text/plain; charset=utf-8",
                    DeadlineRule: "Issued with each customer invoice; retain commercial & VAT records 10 years from calendar year-end (OR Art. 958f / MWSTG Art. 70).",
                    Frequency: "Per invoice / period",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "SIX Swiss Payment Standards — QR-bill v2.3",
                    OfficialSpecUrl: QrBillFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: [
                    "Compliance.Switzerland.QrBill.QrIban",
                    "Compliance.Switzerland.QrBill.CreditorName",
                    "Compliance.Switzerland.QrBill.CreditorStreet",
                    "Compliance.Switzerland.QrBill.CreditorPostalCode",
                    "Compliance.Switzerland.QrBill.CreditorTown"
                ],
                LinkedExistingAddOn: false),

            new ComplianceObligationDescriptor(
                ObligationId: SwitzerlandComplianceRegistration.KurtaxeObligationId,
                CountryCode: CountryCode,
                Name: "Kurtaxe / Beherbergungsabgabe / Taxe de séjour",
                Category: "tax",
                Description: "Cantonal and municipal tourist tax return (Zurich City Tax, Geneva Taxe de séjour, Lucerne Kurtaxe, or custom) backed by runtime date-effective rate tables.",
                RequiredToCollect: SwitzerlandComplianceFields.KurtaxeGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: SwitzerlandKurtaxeFormatter.Format,
                    FileExtension: ".csv",
                    ContentType: "text/csv; charset=utf-8",
                    DeadlineRule: "Periodic declaration and remittance per cantonal/municipal ordinance (quarterly or annual).",
                    Frequency: "Quarterly / Annual",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Cantonal & Municipal Tourist Tax Ordinances (Runtime Rate Table)",
                    OfficialSpecUrl: "https://www.ge.ch/taxes-touristiques/taxe-sejour"),
                RequiredSettingsKeys: [
                    "Compliance.Switzerland.Kurtaxe.MunicipalityProfile",
                    "Compliance.Switzerland.Kurtaxe.MunicipalityName"
                ],
                LinkedExistingAddOn: false)
        ]);

    public bool IsPackEnabled(SystemConfiguration? config)
        => config?.Compliance?.Switzerland?.Enabled == true
           && string.Equals(config.CountryCode?.Trim(), CountryCode, StringComparison.OrdinalIgnoreCase);

    public bool IsObligationEnabled(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config)) return false;
        var ch = config!.Compliance!.Switzerland!;
        return obligationId.ToLowerInvariant() switch
        {
            SwitzerlandComplianceRegistration.MeldescheinObligationId => ch.Meldeschein.Enabled,
            SwitzerlandComplianceRegistration.HestaObligationId => ch.Hesta.Enabled,
            SwitzerlandComplianceRegistration.QrBillObligationId => ch.QrBill.Enabled,
            SwitzerlandComplianceRegistration.KurtaxeObligationId => ch.Kurtaxe.Enabled,
            _ => false
        };
    }

    public string? ValidatePackConfiguration(SystemConfiguration? config)
        => SwitzerlandComplianceRegistration.ValidateSettings(config?.CountryCode, config?.Compliance?.Switzerland);

    public string? ValidateObligationConfiguration(SystemConfiguration? config, string obligationId)
    {
        var ch = config?.Compliance?.Switzerland;
        return obligationId.ToLowerInvariant() switch
        {
            SwitzerlandComplianceRegistration.MeldescheinObligationId => SwitzerlandComplianceRegistration.ValidateMeldeschein(ch?.Meldeschein),
            SwitzerlandComplianceRegistration.HestaObligationId => SwitzerlandComplianceRegistration.ValidateHesta(ch?.Hesta),
            SwitzerlandComplianceRegistration.QrBillObligationId => SwitzerlandComplianceRegistration.ValidateQrBill(ch?.QrBill),
            SwitzerlandComplianceRegistration.KurtaxeObligationId => SwitzerlandComplianceRegistration.ValidateKurtaxe(ch?.Kurtaxe),
            _ => $"Unknown Switzerland compliance obligation '{obligationId}'."
        };
    }

    public IReadOnlyList<ComplianceFieldRequirement> GetActiveGuestFields(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return [];
        var fields = new List<ComplianceFieldRequirement>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRange(IEnumerable<ComplianceFieldRequirement> items)
        {
            foreach (var f in items)
                if (seen.Add(f.FieldKey)) fields.Add(f);
        }

        if (IsObligationEnabled(config, SwitzerlandComplianceRegistration.MeldescheinObligationId))
            AddRange(SwitzerlandComplianceFields.MeldescheinGuestFields);
        if (IsObligationEnabled(config, SwitzerlandComplianceRegistration.HestaObligationId))
            AddRange(SwitzerlandComplianceFields.HestaGuestFields);
        if (IsObligationEnabled(config, SwitzerlandComplianceRegistration.KurtaxeObligationId))
            AddRange(SwitzerlandComplianceFields.KurtaxeGuestFields);

        return fields;
    }

    public ComplianceValidationResult ValidateObligation(string obligationId, ComplianceGenerationContext context)
        => obligationId.ToLowerInvariant() switch
        {
            SwitzerlandComplianceRegistration.MeldescheinObligationId => ResolvePoliceChannel(context).Validate(context),
            SwitzerlandComplianceRegistration.HestaObligationId => HestaFormatter.Validate(context),
            SwitzerlandComplianceRegistration.QrBillObligationId => QrBillFormatter.Validate(context),
            SwitzerlandComplianceRegistration.KurtaxeObligationId => SwitzerlandKurtaxeFormatter.Validate(context),
            _ => throw new KeyNotFoundException($"Unknown Switzerland compliance obligation '{obligationId}'.")
        };

    public ComplianceGeneratedDocument GenerateObligation(string obligationId, ComplianceGenerationContext context)
        => obligationId.ToLowerInvariant() switch
        {
            SwitzerlandComplianceRegistration.MeldescheinObligationId => ResolvePoliceChannel(context).Generate(context),
            SwitzerlandComplianceRegistration.HestaObligationId => HestaFormatter.Generate(context),
            SwitzerlandComplianceRegistration.QrBillObligationId => QrBillFormatter.Generate(context),
            SwitzerlandComplianceRegistration.KurtaxeObligationId => SwitzerlandKurtaxeFormatter.Generate(context),
            _ => throw new KeyNotFoundException($"Unknown Switzerland compliance obligation '{obligationId}'.")
        };

    public IReadOnlyList<McpToolDefinition> GetMcpTools(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return Array.Empty<McpToolDefinition>();
        return
        [
            new McpToolDefinition(
                Name: "compliance_ch_validate",
                Title: "Validate Switzerland compliance obligation",
                Description: "Validate guest/hotel readiness for a Switzerland compliance obligation (meldeschein-ch, hesta-ch, qrbill-ch, kurtaxe-ch) and list missing fields.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/validate",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('CH')."),
                    new("obligationId", "route", "string", true, "Obligation id: meldeschein-ch, hesta-ch, qrbill-ch, or kurtaxe-ch.")
                ],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd), and regionalChannel.",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false), new("regionalChannel", "string", false)],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_ch_generate",
                Title: "Generate Switzerland compliance document",
                Description: "Generate and store a Switzerland compliance export file (Cantonal Meldeschein XML, BFS HESTA XML, SIX QR-bill SPC payload, or Kurtaxe CSV). Refuses with HTTP 400 if required fields are missing.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/generate",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('CH')."),
                    new("obligationId", "route", "string", true, "Obligation id: meldeschein-ch, hesta-ch, qrbill-ch, or kurtaxe-ch.")
                ],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd), and regionalChannel.",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false), new("regionalChannel", "string", false)],
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_ch_list_documents",
                Title: "List Switzerland compliance documents",
                Description: "List stored Switzerland compliance export history, optionally filtered by obligationId.",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/{countryCode}/documents",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('CH')."),
                    new("obligationId", "query", "string", false, "Optional obligation filter.")
                ],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_ch_run_due",
                Title: "Run due Switzerland compliance obligations",
                Description: "One-shot idempotent runner for enabled Switzerland compliance obligations as of asOfDate.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/run-due",
                Parameters: [new("countryCode", "route", "string", true, "Country code ('CH').")],
                HasBody: true,
                BodyDescription: "Optional asOfDate (yyyy-MM-dd).",
                BodyProperties: [new("asOfDate", "string", false)],
                AddOnId: PackId)
        ];
    }

    public IReadOnlyList<EventTypeDescriptor> GetEventTypes(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return Array.Empty<EventTypeDescriptor>();
        return
        [
            new(EventDocumentGenerated, "compliance", "Emitted when a Switzerland compliance export document (Meldeschein, HESTA, QR-bill, or Kurtaxe) is generated.", PackId),
            new(EventValidationFailed, "compliance", "Emitted when a Switzerland compliance export is refused due to missing required data.", PackId)
        ];
    }

    public IReadOnlyList<PrivacyRetentionHold> EvaluateRetention(PrivacyRetentionContext context, DateOnly asOfDate)
    {
        if (!IsPackEnabled(context.Configuration)) return Array.Empty<PrivacyRetentionHold>();
        var holds = new List<PrivacyRetentionHold>();

        // Cantonal guest registration retention (commonly up to 5 years under cantonal police ordinances)
        if (context.Category == PrivacyRecordCategory.GuestRegistration
            && IsObligationEnabled(context.Configuration, SwitzerlandComplianceRegistration.MeldescheinObligationId)
            && context.ReferenceDate is DateOnly departure)
        {
            var retainUntil = departure.AddYears(5);
            if (retainUntil >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    "compliance-ch:cantonal-meldeschein-5y", PackId,
                    "Swiss cantonal guest registration records (AIG Art. 16 / VZAE Art. 18) retained up to 5 years per cantonal police rules.",
                    PrivacyEraseAction.Retain, retainUntil, 5));
            }
        }

        // OR Art. 958f & MWSTG Art. 70: 10 years from calendar year-end for accounting, invoices, and VAT/tax records
        if ((context.Category == PrivacyRecordCategory.Invoice || context.Category == PrivacyRecordCategory.Folio
             || context.Category == PrivacyRecordCategory.Booking)
            && (IsObligationEnabled(context.Configuration, SwitzerlandComplianceRegistration.QrBillObligationId)
                || IsObligationEnabled(context.Configuration, SwitzerlandComplianceRegistration.KurtaxeObligationId))
            && context.ReferenceDate is DateOnly fiscalDate)
        {
            var retainUntil = new DateOnly(fiscalDate.Year + 10, 12, 31);
            if (retainUntil >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    "compliance-ch:or-958f-10y", PackId,
                    "Swiss commercial, VAT, and tax records must be retained for 10 years from calendar year-end (OR Art. 958f / MWSTG Art. 70).",
                    PrivacyEraseAction.Retain, retainUntil, 10));
            }
        }

        return holds;
    }

    private IRegionalStatisticsChannel ResolvePoliceChannel(ComplianceGenerationContext context)
    {
        var requested = context.RegionalChannelOverride ?? context.Configuration.Compliance?.Switzerland?.Meldeschein?.CantonalChannel;
        return _policeChannels.Resolve(requested)
            ?? throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                new ComplianceMissingItem(
                    SwitzerlandComplianceRegistration.MeldescheinObligationId,
                    "hotel", "system", "Cantonal police channel",
                    "Compliance.Switzerland.Meldeschein.CantonalChannel",
                    $"Unknown Swiss cantonal police channel '{requested}'. Available channels: {string.Join(", ", _policeChannels.All.Select(c => c.ChannelId))}.")
            ]));
    }
}
