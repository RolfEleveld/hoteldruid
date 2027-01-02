using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Germany;

/// <summary>
/// Entry point invoked through reflection by HotelDruid.Api's CountryComplianceLoader
/// only when the hotel enables the Germany compliance pack.
/// </summary>
public static class GermanyCompliancePackFactory
{
    public static ICountryCompliancePack Create() => new GermanyCompliancePack();
}

/// <summary>
/// Germany country compliance pack covering:
/// 1. Meldeschein (§§ 29–30 BMG: foreign guests only since BEG IV 2025, paper & electronic SCA/eID, 1-year retention)
/// 2. Destatis / Länder monthly Beherbergungsstatistik (BeherbStatG, >= 10 beds, pluggable eSTATISTIK.core DATML-RAW XML)
/// 3. E-Rechnung XRechnung / ZUGFeRD (links to HotelDruid's existing EN 16931 CII export; B2B mandate 2025–2028)
/// 4. Local Übernachtungssteuer / Bettensteuer / Kurtaxe (Berlin 7.5%, Hamburg KTT, custom municipal, spa Kurtaxe)
/// </summary>
public sealed partial class GermanyCompliancePack : ICountryCompliancePack, IComplianceDocumentRendererContributor
{
    private static readonly IReadOnlyList<IComplianceDocumentRenderer> DocumentRenderers = [new GermanyZugferdDocumentRenderer()];

    /// <summary>Document renderers contributed by the German pack (ZUGFeRD PDF/A-3b).</summary>
    public IReadOnlyList<IComplianceDocumentRenderer> GetDocumentRenderers() => DocumentRenderers;

    public const string EventDocumentGenerated = "compliance.de.document_generated";
    public const string EventValidationFailed = "compliance.de.validation_failed";

    private readonly GermanyStatisticsChannelRegistry _statChannels = new();

    public string CountryCode => GermanyComplianceRegistration.CountryCode;
    public string CountryName => "Germany";
    public string PackId => GermanyComplianceRegistration.PackId;
    public string DisplayName => "Germany Compliance Pack (Meldeschein, Beherbergungsstatistik, E-Rechnung/ZUGFeRD, Übernachtungssteuer, KassenSichV)";

    public CompliancePackDescriptor Describe() => new(
        CountryCode: CountryCode,
        CountryName: CountryName,
        PackId: PackId,
        DisplayName: DisplayName,
        Description: "Optional German hospitality compliance pack: Meldeschein (BMG §§ 29–30), Beherbergungsstatistik (BeherbStatG), E-Rechnung (EN 16931), and municipal Übernachtungssteuer/Kurtaxe.",
        Obligations:
        [
            new ComplianceObligationDescriptor(
                ObligationId: GermanyComplianceRegistration.MeldescheinObligationId,
                CountryCode: CountryCode,
                Name: "Meldeschein (BMG §§ 29–30)",
                Category: "police",
                Description: "Foreign-guest hotel registration register (German nationals exempt since 1 Jan 2025 under BEG IV). Supports paper and electronic SCA/eID procedures; kept locally for authority inspection.",
                RequiredToCollect: GermanyComplianceFields.MeldescheinGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "de-bmg-meldeschein-xml",
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "On day of arrival (§ 29 Abs. 2 / Abs. 5 BMG); retain 1 year from departure and destroy within 3 months (§ 30 Abs. 4 BMG).",
                    Frequency: "Daily / per arrival",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Bundesmeldegesetz (BMG) §§ 29–30",
                    OfficialSpecUrl: MeldescheinFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Germany.Meldeschein.AccommodationName"],
                LinkedExistingAddOn: false),

            new ComplianceObligationDescriptor(
                ObligationId: GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
                CountryCode: CountryCode,
                Name: "Beherbergungsstatistik (Destatis / Länder)",
                Category: "statistics",
                Description: "Monthly arrivals and overnight stays by country of origin for establishments with >= 10 beds (BeherbStatG § 3). Pluggable channel with eSTATISTIK.core DATML-RAW XML built-in.",
                RequiredToCollect: GermanyComplianceFields.BeherbergungsstatistikGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "de-estatistik-core-datml-raw-xml",
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Monthly by the 10th of the following month (varies by Bundesland).",
                    Frequency: "Monthly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Beherbergungsstatistikgesetz (BeherbStatG) / eSTATISTIK.core",
                    OfficialSpecUrl: EStatistikCoreChannel.SpecUrl),
                RequiredSettingsKeys: ["Compliance.Germany.Beherbergungsstatistik.ReportingNumber", "Compliance.Germany.Beherbergungsstatistik.StateCode", "Compliance.Germany.Beherbergungsstatistik.TotalBeds"],
                LinkedExistingAddOn: false),

            new ComplianceObligationDescriptor(
                ObligationId: GermanyComplianceRegistration.EInvoiceObligationId,
                CountryCode: CountryCode,
                Name: "E-Rechnung (XRechnung / ZUGFeRD — EN 16931)",
                Category: "einvoice",
                Description: "Links to HotelDruid's built-in EN 16931 CII invoice generator (/api/billing/documents/{id}/einvoice) for Germany's B2B e-invoicing mandate (receive 2025, issue >€800k 2027, all B2B 2028; <=€250 exempt).",
                RequiredToCollect:
                [
                    new("BusinessEInvoice", "hotel", "Enable EN 16931 Business E-Invoice", "SystemConfiguration.BusinessEInvoice must be true.", true),
                    new("Compliance.Germany.EInvoice.VatId", "hotel", "German VAT ID (USt-IdNr.) or Tax Number", "DE + 9 digits or Steuernummer.", true, "DE123456789")
                ],
                Delivery: new ComplianceDeliverySpec(
                    Format: "en16931-cii-xml",
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Within 6 months of B2B service (§ 14 Abs. 2 UStG); normally issued on checkout.",
                    Frequency: "Per B2B invoice",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "BMF E-Rechnung FAQ & KoSIT XRechnung / EN 16931",
                    OfficialSpecUrl: "https://www.bundesfinanzministerium.de/Content/DE/FAQ/e-rechnung.html"),
                RequiredSettingsKeys: ["BusinessEInvoice", "Compliance.Germany.EInvoice.VatId"],
                LinkedExistingAddOn: true),

            new ComplianceObligationDescriptor(
                ObligationId: GermanyComplianceRegistration.CityTaxObligationId,
                CountryCode: CountryCode,
                Name: "Übernachtungssteuer / Bettensteuer / Kurtaxe",
                Category: "city-tax",
                Description: "Periodic municipal accommodation tax return CSV built on HotelDruid's CityTaxTotal data (Berlin 7.5% quarterly, Hamburg KTT quarterly, custom municipal, or Kurtaxe; Bavaria/Munich prohibits Bettensteuer under Art. 3 Abs. 3 BayKAG).",
                RequiredToCollect: GermanyComplianceFields.CityTaxGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "de-city-tax-periodic-csv",
                    FileExtension: ".csv",
                    ContentType: "text/csv; charset=utf-8",
                    DeadlineRule: "Quarterly by the 10th (Berlin) or 15th (Hamburg) of the following month, or per municipal statute.",
                    Frequency: "Quarterly or monthly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Senatsverwaltung für Finanzen Berlin — Übernachtungsteuer FAQ",
                    OfficialSpecUrl: GermanyCityTaxFormatter.BerlinSpecUrl),
                RequiredSettingsKeys: ["Compliance.Germany.CityTax.MunicipalityName"],
                LinkedExistingAddOn: false)
        ]);

    public bool IsPackEnabled(SystemConfiguration? config)
        => GermanyComplianceRegistration.IsPackEnabled(config);

    public bool IsObligationEnabled(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config))
            return false;
        var de = config!.Compliance!.Germany!;
        return obligationId.ToLowerInvariant() switch
        {
            GermanyComplianceRegistration.MeldescheinObligationId => de.Meldeschein?.Enabled == true,
            GermanyComplianceRegistration.BeherbergungsstatistikObligationId => de.Beherbergungsstatistik?.Enabled == true,
            GermanyComplianceRegistration.EInvoiceObligationId => de.EInvoice?.Enabled == true,
            GermanyComplianceRegistration.KassenSichVDsfinvkObligationId => de.KassenSichV?.Enabled == true,
            GermanyComplianceRegistration.KassenSichVElsterObligationId => de.KassenSichV?.Enabled == true && de.KassenSichV.ElsterRegistrationEnabled,
            GermanyComplianceRegistration.CityTaxObligationId => de.CityTax?.Enabled == true,
            _ => false
        };
    }

    public string? ValidatePackConfiguration(SystemConfiguration? config)
        => GermanyComplianceRegistration.ValidateSettings(config?.CountryCode, config?.Compliance?.Germany);

    public string? ValidateObligationConfiguration(SystemConfiguration? config, string obligationId)
    {
        var de = config?.Compliance?.Germany;
        return obligationId.ToLowerInvariant() switch
        {
            GermanyComplianceRegistration.MeldescheinObligationId => GermanyComplianceRegistration.ValidateMeldeschein(de?.Meldeschein),
            GermanyComplianceRegistration.BeherbergungsstatistikObligationId => GermanyComplianceRegistration.ValidateBeherbergungsstatistik(de?.Beherbergungsstatistik),
            GermanyComplianceRegistration.EInvoiceObligationId => ValidateLinkedEInvoiceConfig(config),
            GermanyComplianceRegistration.CityTaxObligationId => GermanyComplianceRegistration.ValidateCityTax(de?.CityTax),
            _ => $"Unknown Germany compliance obligation '{obligationId}'."
        };
    }

    public IReadOnlyList<ComplianceFieldRequirement> GetActiveGuestFields(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config))
            return Array.Empty<ComplianceFieldRequirement>();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fields = new List<ComplianceFieldRequirement>();
        void AddRange(IReadOnlyList<ComplianceFieldRequirement> list)
        {
            foreach (var f in list)
            {
                if (seen.Add(f.FieldKey))
                    fields.Add(f);
            }
        }

        if (IsObligationEnabled(config, GermanyComplianceRegistration.MeldescheinObligationId))
            AddRange(GermanyComplianceFields.MeldescheinGuestFields);
        if (IsObligationEnabled(config, GermanyComplianceRegistration.BeherbergungsstatistikObligationId))
            AddRange(GermanyComplianceFields.BeherbergungsstatistikGuestFields);
        if (IsObligationEnabled(config, GermanyComplianceRegistration.CityTaxObligationId))
            AddRange(GermanyComplianceFields.CityTaxGuestFields);

        return fields;
    }

    public ComplianceValidationResult ValidateObligation(string obligationId, ComplianceGenerationContext context)
    {
        return obligationId.ToLowerInvariant() switch
        {
            GermanyComplianceRegistration.MeldescheinObligationId => MeldescheinFormatter.Validate(context),
            GermanyComplianceRegistration.BeherbergungsstatistikObligationId => ResolveChannel(context).Validate(context),
            GermanyComplianceRegistration.EInvoiceObligationId => ValidateLinkedEInvoice(context),
            GermanyComplianceRegistration.KassenSichVDsfinvkObligationId => KassenSichVFormatter.Validate(obligationId, context),
            GermanyComplianceRegistration.KassenSichVElsterObligationId => KassenSichVFormatter.Validate(obligationId, context),
            GermanyComplianceRegistration.CityTaxObligationId => GermanyCityTaxFormatter.Validate(context),
            _ => throw new KeyNotFoundException($"Unknown Germany compliance obligation '{obligationId}'.")
        };
    }

    public ComplianceGeneratedDocument GenerateObligation(string obligationId, ComplianceGenerationContext context)
    {
        return obligationId.ToLowerInvariant() switch
        {
            GermanyComplianceRegistration.MeldescheinObligationId => MeldescheinFormatter.Generate(context),
            GermanyComplianceRegistration.BeherbergungsstatistikObligationId => ResolveChannel(context).Generate(context),
            GermanyComplianceRegistration.EInvoiceObligationId => throw new InvalidOperationException("German EN 16931 e-invoices (XRechnung/ZUGFeRD CII) are generated per invoice via /api/billing/documents/{id}/einvoice."),
            GermanyComplianceRegistration.KassenSichVDsfinvkObligationId => KassenSichVFormatter.GenerateDsfinvk(context),
            GermanyComplianceRegistration.KassenSichVElsterObligationId => KassenSichVFormatter.GenerateElsterRegistration(context),
            GermanyComplianceRegistration.CityTaxObligationId => GermanyCityTaxFormatter.Generate(context),
            _ => throw new KeyNotFoundException($"Unknown Germany compliance obligation '{obligationId}'.")
        };
    }

    public IReadOnlyList<McpToolDefinition> GetMcpTools(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config))
            return Array.Empty<McpToolDefinition>();

        return
        [
            new McpToolDefinition(
                Name: "compliance_de_validate",
                Title: "Validate Germany compliance obligation",
                Description: "Validate guest/hotel readiness for a Germany compliance obligation (meldeschein, beherbergungsstatistik, einvoice-de, city-tax-de) and list missing fields.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/validate",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('DE')."),
                    new("obligationId", "route", "string", true, "Obligation id: meldeschein, beherbergungsstatistik, einvoice-de, or city-tax-de.")
                ],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd), and regionalChannel.",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false), new("regionalChannel", "string", false)],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_de_generate",
                Title: "Generate Germany compliance document",
                Description: "Generate and store a Germany compliance export file (BMG Meldeschein XML, eSTATISTIK.core DATML-RAW XML, or municipal Übernachtungssteuer CSV). Refuses with HTTP 400 if required fields are missing.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/generate",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('DE')."),
                    new("obligationId", "route", "string", true, "Obligation id: meldeschein, beherbergungsstatistik, or city-tax-de.")
                ],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd), and regionalChannel.",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false), new("regionalChannel", "string", false)],
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_de_list_documents",
                Title: "List Germany compliance documents",
                Description: "List stored Germany compliance export history, optionally filtered by obligationId.",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/{countryCode}/documents",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('DE')."),
                    new("obligationId", "query", "string", false, "Optional obligation filter.")
                ],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_de_download_document",
                Title: "Download Germany compliance document",
                Description: "Download a previously generated Germany compliance export document by documentId.",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/{countryCode}/documents/{documentId}",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('DE')."),
                    new("documentId", "route", "string", true, "Generated document id.")
                ],
                ReadOnly: true,
                Idempotent: true,
                ExpectsTextResponse: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_de_run_due",
                Title: "Run due Germany compliance exports (one-shot)",
                Description: "One-shot idempotent runner for cron/scheduled tasks: checks all enabled Germany obligations as of asOfDate and generates due exports.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/run-due",
                Parameters: [new("countryCode", "route", "string", true, "Country code ('DE').")],
                HasBody: true,
                BodyDescription: "Optional asOfDate (yyyy-MM-dd).",
                BodyProperties: [new("asOfDate", "string", false)],
                AddOnId: PackId)
        ];
    }

    public IReadOnlyList<EventTypeDescriptor> GetEventTypes(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config))
            return Array.Empty<EventTypeDescriptor>();

        return
        [
            new(EventDocumentGenerated, "compliance", "Emitted when a Germany compliance export document (Meldeschein, Beherbergungsstatistik, or Übernachtungssteuer) is generated.", PackId),
            new(EventValidationFailed, "compliance", "Emitted when a Germany compliance export is refused due to missing required data.", PackId)
        ];
    }

    public IReadOnlyList<PrivacyRetentionHold> EvaluateRetention(PrivacyRetentionContext context, DateOnly asOfDate)
    {
        if (!IsPackEnabled(context.Configuration))
            return Array.Empty<PrivacyRetentionHold>();

        var holds = new List<PrivacyRetentionHold>();
        var refDate = context.ReferenceDate;

        // § 30 Abs. 4 BMG: Meldescheine retained 1 year from departure (must be destroyed within 3 months thereafter)
        if (context.Category == PrivacyRecordCategory.GuestRegistration
            && IsObligationEnabled(context.Configuration, GermanyComplianceRegistration.MeldescheinObligationId)
            && refDate is DateOnly departure)
        {
            var retainUntil = departure.AddYears(1);
            if (retainUntil >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    RuleId: "compliance-de:bmg-meldeschein-1y",
                    ProviderId: PackId,
                    Reason: "German Meldeschein records must be retained for 1 year from departure (§ 30 Abs. 4 BMG) and destroyed within 3 months thereafter.",
                    Action: PrivacyEraseAction.Retain,
                    RetainUntil: retainUntil,
                    RetentionYears: 1));
            }
        }

        // § 147 Abs. 3 & 4 AO / § 14b UStG (BEG IV since 1 Jan 2025): invoices & booking vouchers retained 8 years from year-end
        if ((context.Category == PrivacyRecordCategory.Invoice
             && IsObligationEnabled(context.Configuration, GermanyComplianceRegistration.EInvoiceObligationId))
            || ((context.Category == PrivacyRecordCategory.Booking || context.Category == PrivacyRecordCategory.Folio)
                && IsObligationEnabled(context.Configuration, GermanyComplianceRegistration.CityTaxObligationId)))
        {
            if (refDate is DateOnly fiscalDate)
            {
                var retainUntil = new DateOnly(fiscalDate.Year + 8, 12, 31);
                if (retainUntil >= asOfDate)
                {
                    holds.Add(new PrivacyRetentionHold(
                        RuleId: "compliance-de:ao-147-8y",
                        ProviderId: PackId,
                        Reason: "German invoices and tax-relevant booking vouchers must be retained for 8 years from calendar year-end (§ 147 Abs. 3–4 AO / § 14b UStG).",
                        Action: PrivacyEraseAction.Retain,
                        RetainUntil: retainUntil,
                        RetentionYears: 8));
                }
            }
        }

        return holds;
    }

    private IRegionalStatisticsChannel ResolveChannel(ComplianceGenerationContext context)
    {
        var requested = context.RegionalChannelOverride ?? context.Configuration.Compliance?.Germany?.Beherbergungsstatistik?.Channel;
        return _statChannels.Resolve(requested)
            ?? throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                new ComplianceMissingItem(
                    GermanyComplianceRegistration.BeherbergungsstatistikObligationId,
                    "hotel", "system", "Beherbergungsstatistik channel",
                    "Compliance.Germany.Beherbergungsstatistik.Channel",
                    $"Unknown Beherbergungsstatistik channel '{requested}'. Available channels: {string.Join(", ", _statChannels.All.Select(c => c.ChannelId))}.")
            ]));
    }

    private static string? ValidateLinkedEInvoiceConfig(SystemConfiguration? config)
    {
        var err = GermanyComplianceRegistration.ValidateEInvoice(config?.Compliance?.Germany?.EInvoice);
        if (err is not null)
            return err;
        if (config?.BusinessEInvoice != true)
            return "German E-Rechnung requires SystemConfiguration.BusinessEInvoice = true to enable EN 16931 CII export.";
        return null;
    }

    private static ComplianceValidationResult ValidateLinkedEInvoice(ComplianceGenerationContext context)
    {
        var err = ValidateLinkedEInvoiceConfig(context.Configuration);
        if (err is null)
            return ComplianceValidationResult.Valid();
        return new ComplianceValidationResult(false,
        [
            new ComplianceMissingItem(
                GermanyComplianceRegistration.EInvoiceObligationId,
                "hotel", "system", "E-Rechnung configuration", "Compliance.Germany.EInvoice", err)
        ]);
    }
}
