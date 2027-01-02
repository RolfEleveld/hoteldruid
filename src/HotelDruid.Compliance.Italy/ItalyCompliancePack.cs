using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Italy;

/// <summary>
/// Entry point invoked through reflection by HotelDruid.Api's CountryComplianceLoader
/// only when the hotel enables the Italy compliance pack.
/// </summary>
public static class ItalyCompliancePackFactory
{
    public static ICountryCompliancePack Create() => new ItalyCompliancePack();
}

/// <summary>
/// Italy country compliance pack covering:
/// 1. Alloggiati Web (Polizia di Stato fixed-width 168-char schedine, <=24h, dry-run)
/// 2. ISTAT tourism statistics (pluggable regional channel; Ross1000 XML built-in, monthly)
/// 3. Imposta di soggiorno (periodic municipal CSV return + annual MEF declaration due 30 June)
/// 4. FatturaPA (links to the existing HotelDruid.Billing.FatturaPA add-on, SDI dry-run)
/// </summary>
public sealed partial class ItalyCompliancePack : ICountryCompliancePack
{
    public const string EventDocumentGenerated = "compliance.it.document_generated";
    public const string EventValidationFailed = "compliance.it.validation_failed";

    private readonly IstatRegionalChannelRegistry _istatChannels = new();

    public string CountryCode => ItalyComplianceRegistration.CountryCode;
    public string CountryName => "Italy";
    public string PackId => ItalyComplianceRegistration.PackId;
    public string DisplayName => "Italy Compliance Pack (Alloggiati Web, ISTAT, Imposta di Soggiorno, FatturaPA, Corrispettivi)";

    public CompliancePackDescriptor Describe() => new(
        CountryCode: CountryCode,
        CountryName: CountryName,
        PackId: PackId,
        DisplayName: DisplayName,
        Description: "Italian statutory hospitality compliance obligations: police guest registration, regional ISTAT tourism statistics, municipal/MEF city tax returns, and linked FatturaPA e-invoicing.",
        Obligations:
        [
            new ComplianceObligationDescriptor(
                ObligationId: ItalyComplianceRegistration.AlloggiatiObligationId,
                CountryCode: CountryCode,
                Name: "Alloggiati Web (Polizia di Stato)",
                Category: "police-registration",
                Description: "Daily police guest registration fixed-width 168-character file (schedine alloggiati). Live SOAP transmission remains dry-run/off.",
                RequiredToCollect: ItalyComplianceFields.AlloggiatiGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "alloggiati-web-fixed-168",
                    FileExtension: ".txt",
                    ContentType: "text/plain; charset=iso-8859-1",
                    DeadlineRule: "Within 24 hours of guest arrival (or immediately upon arrival for stays under 24 hours).",
                    Frequency: "Daily / per arrival",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Polizia di Stato — Tracciato Record Alloggiati Web (D.M. 7/01/2013 & D.M. 16/09/2021)",
                    OfficialSpecUrl: AlloggiatiWebFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Italy.AlloggiatiWeb.StructureCode", "Compliance.Italy.AlloggiatiWeb.Username"]),

            new ComplianceObligationDescriptor(
                ObligationId: ItalyComplianceRegistration.IstatObligationId,
                CountryCode: CountryCode,
                Name: "ISTAT Tourism Statistics (Ross1000)",
                Category: "tourism-statistics",
                Description: "Monthly/daily movement of arrivals and overnight stays by guest origin via pluggable regional channel (Ross1000 XML built-in).",
                RequiredToCollect: ItalyComplianceFields.IstatGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "ross1000-xml",
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Monthly by the 5th–10th of the following month (varies by Italian region).",
                    Frequency: "Monthly (daily movements)",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "ISTAT Movimento dei clienti / Ross1000 XML tracciato",
                    OfficialSpecUrl: IstatRoss1000Channel.SpecUrl),
                RequiredSettingsKeys: ["Compliance.Italy.Istat.StructureCode"]),

            new ComplianceObligationDescriptor(
                ObligationId: ItalyComplianceRegistration.CityTaxPeriodicObligationId,
                CountryCode: CountryCode,
                Name: "Imposta di Soggiorno — Periodic Municipal Return",
                Category: "city-tax",
                Description: "Monthly or quarterly municipal city tax return detailing taxable nights, exempt nights by exemption code, and tax collected.",
                RequiredToCollect: ItalyComplianceFields.CityTaxGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "italy-city-tax-periodic-csv",
                    FileExtension: ".csv",
                    ContentType: "text/csv; charset=utf-8",
                    DeadlineRule: "15th–16th of the month following the monthly/quarterly reporting period (per municipal regulation).",
                    Frequency: "Monthly or quarterly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "MEF / Municipal Imposta di Soggiorno Discipline",
                    OfficialSpecUrl: "https://www.finanze.gov.it/it/fiscalita/fiscalita-regionale-e-locale/TARI-Imposta-di-soggiorno-e-altri-tributi-comunali/imposta-di-soggiorno/Disciplina-del-tributo/"),
                RequiredSettingsKeys: ["Compliance.Italy.CityTax.MunicipalityName", "Compliance.Italy.CityTax.CadastralCode"]),

            new ComplianceObligationDescriptor(
                ObligationId: ItalyComplianceRegistration.CityTaxAnnualObligationId,
                CountryCode: CountryCode,
                Name: "Imposta di Soggiorno — Annual MEF Declaration",
                Category: "city-tax",
                Description: "Annual national MEF city tax declaration dataset (D.M. 29 aprile 2022) broken down by quarter (Q1–Q4).",
                RequiredToCollect: ItalyComplianceFields.CityTaxGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: "italy-mef-city-tax-annual-fixed-1900",
                    FileExtension: ".txt",
                    ContentType: "text/plain; charset=iso-8859-1",
                    DeadlineRule: "By 30 June of the following year (D.M. 29 aprile 2022).",
                    Frequency: "Annual",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "MEF Dichiarazione Imposta di Soggiorno — Specifica Tecnica v3 (13 giugno 2022)",
                    OfficialSpecUrl: ItalyCityTaxFormatter.MefSpecUrl),
                RequiredSettingsKeys: ["Compliance.Italy.CityTax.MunicipalityName", "Compliance.Italy.CityTax.CadastralCode", "Compliance.Italy.CityTax.TaxPayerFiscalCode"]),

new ComplianceObligationDescriptor(
                ObligationId: ItalyComplianceRegistration.CorrispettiviObligationId,
                CountryCode: CountryCode,
                Name: "Corrispettivi Telematici (COR10 XML)",
                Category: "fiscal-receipts",
                Description: "Daily B2C fiscal receipts export (DatiCorrispettivi v7.0, Formato COR10). Skipped automatically by run-due when a live/active Registratore Telematico (RT) device is enabled.",
                RequiredToCollect: Array.Empty<ComplianceFieldRequirement>(),
                Delivery: new ComplianceDeliverySpec(
                    Format: CorrispettiviFormatter.Format,
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Within 12 days of transaction date (Art. 2 c. 6-ter D.Lgs. 127/2015).",
                    Frequency: "Daily",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Agenzia delle Entrate — Allegato Tipi Dati per i Corrispettivi v7.0 (COR10)",
                    OfficialSpecUrl: CorrispettiviFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Italy.Corrispettivi.VatNumber"]),

            new ComplianceObligationDescriptor(
                ObligationId: ItalyComplianceRegistration.FatturaPaObligationId,
                CountryCode: CountryCode,
                Name: "FatturaPA E-Invoicing (Linked Add-On)",
                Category: "e-invoicing",
                Description: "Italian electronic invoicing (FPR12 v1.2.4, Natura N1 for city tax, virtual bollo > EUR 77.47) handled by the linked HotelDruid.Billing.FatturaPA add-on. Live SDI transmission stays dry-run.",
                RequiredToCollect:
                [
                    new("VatNumber", "guest", "VAT number / Codice Fiscale", "Buyer VAT or Codice Fiscale for FatturaPA XML.", false),
                    new("Street", "guest", "Billing street", "Required on FatturaPA buyer address (no placeholders).", true),
                    new("PostalCode", "guest", "Postal code (CAP)", "Required on FatturaPA buyer address.", true),
                    new("City", "guest", "City (Comune)", "Required on FatturaPA buyer address.", true),
                    new("Nation", "guest", "Country (Nazione)", "ISO-2 country code required on FatturaPA buyer address.", true)
                ],
                Delivery: new ComplianceDeliverySpec(
                    Format: "fatturapa-fpr12-xml",
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Within 12 days of transaction date (Art. 21 DPR 633/1972).",
                    Frequency: "Per invoice",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Agenzia delle Entrate — FatturaPA v1.2.4 (FPR12)",
                    OfficialSpecUrl: "https://www.agenziaentrate.gov.it/portale/normativa-prassi-e-regole-tecniche-fatture-elettroniche"),
                RequiredSettingsKeys: ["FatturaPa.PartitaIva", "FatturaPa.SdiRegistrationId"],
                LinkedExistingAddOn: true)
        ]);

    public bool IsPackEnabled(SystemConfiguration? config)
        => ItalyComplianceRegistration.IsPackEnabled(config);

    public bool IsObligationEnabled(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config))
            return false;

        var italy = config!.Compliance!.Italy!;
        return obligationId.ToLowerInvariant() switch
        {
            ItalyComplianceRegistration.AlloggiatiObligationId => italy.AlloggiatiWeb?.Enabled == true,
            ItalyComplianceRegistration.IstatObligationId => italy.Istat?.Enabled == true,
            ItalyComplianceRegistration.CityTaxPeriodicObligationId => italy.CityTax?.Enabled == true,
            ItalyComplianceRegistration.CityTaxAnnualObligationId => italy.CityTax?.Enabled == true,
            ItalyComplianceRegistration.CorrispettiviObligationId => italy.Corrispettivi?.Enabled == true,
            ItalyComplianceRegistration.FatturaPaObligationId => FatturaPaRegistration.IsEnabledWithValidRegistration(config.FatturaPa),
            _ => false
        };
    }

    public string? ValidatePackConfiguration(SystemConfiguration? config)
        => ItalyComplianceRegistration.ValidateSettings(config?.CountryCode, config?.Compliance?.Italy);

    public string? ValidateObligationConfiguration(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config))
            return "Italy compliance pack is not enabled.";

        var italy = config!.Compliance!.Italy!;
        return obligationId.ToLowerInvariant() switch
        {
            ItalyComplianceRegistration.AlloggiatiObligationId => ItalyComplianceRegistration.ValidateAlloggiati(italy.AlloggiatiWeb),
            ItalyComplianceRegistration.IstatObligationId => ItalyComplianceRegistration.ValidateIstat(italy.Istat),
            ItalyComplianceRegistration.CityTaxPeriodicObligationId => ItalyComplianceRegistration.ValidateCityTax(italy.CityTax),
            ItalyComplianceRegistration.CityTaxAnnualObligationId => ItalyComplianceRegistration.ValidateCityTax(italy.CityTax),
            ItalyComplianceRegistration.CorrispettiviObligationId => ItalyComplianceRegistration.ValidateCorrispettivi(italy.Corrispettivi),
            ItalyComplianceRegistration.FatturaPaObligationId => FatturaPaRegistration.ValidateSettings(config.FatturaPa),
            _ => $"Unknown Italy compliance obligation '{obligationId}'."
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

        if (IsObligationEnabled(config, ItalyComplianceRegistration.AlloggiatiObligationId))
            AddRange(ItalyComplianceFields.AlloggiatiGuestFields);
        if (IsObligationEnabled(config, ItalyComplianceRegistration.IstatObligationId))
            AddRange(ItalyComplianceFields.IstatGuestFields);
        if (IsObligationEnabled(config, ItalyComplianceRegistration.CityTaxPeriodicObligationId))
            AddRange(ItalyComplianceFields.CityTaxGuestFields);

        return fields;
    }

    public ComplianceValidationResult ValidateObligation(string obligationId, ComplianceGenerationContext context)
    {
        return obligationId.ToLowerInvariant() switch
        {
            ItalyComplianceRegistration.AlloggiatiObligationId => AlloggiatiWebFormatter.Validate(context),
            ItalyComplianceRegistration.IstatObligationId => ResolveIstatChannel(context).Validate(context),
            ItalyComplianceRegistration.CityTaxPeriodicObligationId => ItalyCityTaxFormatter.Validate(obligationId, context),
            ItalyComplianceRegistration.CityTaxAnnualObligationId => ItalyCityTaxFormatter.Validate(obligationId, context),
            ItalyComplianceRegistration.CorrispettiviObligationId => CorrispettiviFormatter.Validate(context),
            ItalyComplianceRegistration.FatturaPaObligationId => ValidateLinkedFatturaPa(context),
            _ => throw new KeyNotFoundException($"Unknown Italy compliance obligation '{obligationId}'.")
        };
    }

    public ComplianceGeneratedDocument GenerateObligation(string obligationId, ComplianceGenerationContext context)
    {
        return obligationId.ToLowerInvariant() switch
        {
            ItalyComplianceRegistration.AlloggiatiObligationId => AlloggiatiWebFormatter.Generate(context),
            ItalyComplianceRegistration.IstatObligationId => ResolveIstatChannel(context).Generate(context),
            ItalyComplianceRegistration.CityTaxPeriodicObligationId => ItalyCityTaxFormatter.GeneratePeriodic(context),
            ItalyComplianceRegistration.CityTaxAnnualObligationId => ItalyCityTaxFormatter.GenerateAnnualMef(context),
            ItalyComplianceRegistration.CorrispettiviObligationId => CorrispettiviFormatter.Generate(context),
            ItalyComplianceRegistration.FatturaPaObligationId => throw new InvalidOperationException("FatturaPA XML documents are generated per invoice via /api/billing/documents/{id}/fatturapa."),
            _ => throw new KeyNotFoundException($"Unknown Italy compliance obligation '{obligationId}'.")
        };
    }

    public IReadOnlyList<McpToolDefinition> GetMcpTools(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config))
            return Array.Empty<McpToolDefinition>();

        return
        [
            new McpToolDefinition(
                Name: "compliance_it_validate",
                Title: "Validate Italy compliance obligation",
                Description: "Validate readiness and missing required fields for an enabled Italy compliance obligation (alloggiati-web, istat-statistics, city-tax-periodic, city-tax-annual, fatturapa) over a date range.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/validate",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('IT')."),
                    new("obligationId", "route", "string", true, "Obligation id: alloggiati-web, istat-statistics, city-tax-periodic, city-tax-annual, or fatturapa.")
                ],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd), and regionalChannel.",
                BodyProperties:
                [
                    new("periodFrom", "string", false),
                    new("periodTo", "string", false),
                    new("regionalChannel", "string", false)
                ],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_generate",
                Title: "Generate Italy compliance document",
                Description: "Generate and store an Italy compliance export file (Alloggiati Web 168-char TXT, ISTAT Ross1000 XML, Imposta di Soggiorno periodic CSV or annual MEF 1,900-char fixed-width TXT). Refuses with HTTP 400 if required fields are missing.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/generate",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('IT')."),
                    new("obligationId", "route", "string", true, "Obligation id: alloggiati-web, istat-statistics, city-tax-periodic, or city-tax-annual.")
                ],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd), and regionalChannel.",
                BodyProperties:
                [
                    new("periodFrom", "string", false),
                    new("periodTo", "string", false),
                    new("regionalChannel", "string", false)
                ],
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_list_documents",
                Title: "List Italy compliance documents",
                Description: "List stored Italy compliance export history, optionally filtered by obligationId.",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/{countryCode}/documents",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('IT')."),
                    new("obligationId", "query", "string", false, "Optional obligation filter.")
                ],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_download_document",
                Title: "Download Italy compliance document",
                Description: "Download a previously generated Italy compliance export document by documentId.",
                HttpMethod: "GET",
                RouteTemplate: "/api/compliance/{countryCode}/documents/{documentId}",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('IT')."),
                    new("documentId", "route", "string", true, "Generated document id.")
                ],
                ReadOnly: true,
                Idempotent: true,
                ExpectsTextResponse: true,
                AddOnId: PackId),

            new McpToolDefinition(
                Name: "compliance_it_run_due",
                Title: "Run due Italy compliance exports (one-shot)",
                Description: "One-shot idempotent runner for cron/scheduled tasks: checks all enabled Italy obligations as of asOfDate and generates due exports.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/run-due",
                Parameters:
                [
                    new("countryCode", "route", "string", true, "Country code ('IT').")
                ],
                HasBody: true,
                BodyDescription: "Optional asOfDate (yyyy-MM-dd).",
                BodyProperties:
                [
                    new("asOfDate", "string", false)
                ],
                AddOnId: PackId),
            ..GetRtMcpTools(config)
        ];
    }

    public IReadOnlyList<EventTypeDescriptor> GetEventTypes(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config))
            return Array.Empty<EventTypeDescriptor>();

        return
        [
            new(EventDocumentGenerated, "compliance", "Emitted when an Italy compliance export document (Alloggiati Web, ISTAT, or City Tax) is generated.", PackId),
            new(EventValidationFailed, "compliance", "Emitted when an Italy compliance export is refused due to missing required data.", PackId),
            ..GetRtEventTypes(config)
        ];
    }

    public IReadOnlyList<PrivacyRetentionHold> EvaluateRetention(PrivacyRetentionContext context, DateOnly asOfDate)
    {
        if (!IsPackEnabled(context.Configuration))
            return Array.Empty<PrivacyRetentionHold>();

        var holds = new List<PrivacyRetentionHold>();
        var refDate = context.ReferenceDate;

        // Art. 109 TULPS / D.M. 7 gennaio 2013: Alloggiati Web receipts & guest registration data kept 5 years
        if (context.Category == PrivacyRecordCategory.GuestRegistration
            && IsObligationEnabled(context.Configuration, ItalyComplianceRegistration.AlloggiatiObligationId)
            && refDate is DateOnly departure)
        {
            var retainUntil = departure.AddYears(5);
            if (retainUntil >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    RuleId: "compliance-it:alloggiati-5y",
                    ProviderId: PackId,
                    Reason: "Italian Alloggiati Web police registration receipts/records must be retained for 5 years (Art. 109 TULPS / D.M. 7 gennaio 2013).",
                    Action: PrivacyEraseAction.Retain,
                    RetainUntil: retainUntil,
                    RetentionYears: 5));
            }
        }

        // L. 296/2006 art. 1 c. 161: Municipal Imposta di Soggiorno tax assessment period is 5 years
        if ((context.Category == PrivacyRecordCategory.Booking || context.Category == PrivacyRecordCategory.Folio)
            && IsObligationEnabled(context.Configuration, ItalyComplianceRegistration.CityTaxPeriodicObligationId)
            && refDate is DateOnly stayRef)
        {
            var retainUntil = new DateOnly(stayRef.Year + 5, 12, 31);
            if (retainUntil >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    RuleId: "compliance-it:city-tax-5y",
                    ProviderId: PackId,
                    Reason: "Italian Imposta di Soggiorno municipal assessment records must be retained for 5 years (L. 296/2006 art. 1 c. 161).",
                    Action: PrivacyEraseAction.Retain,
                    RetainUntil: retainUntil,
                    RetentionYears: 5));
            }
        }

        // Art. 2220 c.c.: Italian statutory accounting & FatturaPA invoices kept 10 years
        if (context.Category == PrivacyRecordCategory.Invoice
            && IsObligationEnabled(context.Configuration, ItalyComplianceRegistration.FatturaPaObligationId)
            && refDate is DateOnly invDate)
        {
            var retainUntil = invDate.AddYears(10);
            if (retainUntil >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    RuleId: "compliance-it:fatturapa-10y",
                    ProviderId: PackId,
                    Reason: "Italian FatturaPA electronic invoices must be retained for 10 years (Art. 2220 Codice Civile).",
                    Action: PrivacyEraseAction.Retain,
                    RetainUntil: retainUntil,
                    RetentionYears: 10));
            }
        }

        // Art. 2220 c.c. / D.Lgs. 127/2015: Italian RT documenti commerciali & daily closures kept 10 years
        if ((context.Category == PrivacyRecordCategory.Invoice || context.Category == PrivacyRecordCategory.Folio)
            && ItalyComplianceRegistration.IsRtEnabled(context.Configuration)
            && refDate is DateOnly rtDate)
        {
            var retainUntil = rtDate.AddYears(10);
            if (retainUntil >= asOfDate)
            {
                holds.Add(new PrivacyRetentionHold(
                    RuleId: "compliance-it:rt-10y",
                    ProviderId: PackId,
                    Reason: "Italian Registratore Telematico (RT) fiscal receipt and Z-report records must be retained for 10 years (Art. 2220 c.c. / D.Lgs. 127/2015).",
                    Action: PrivacyEraseAction.Retain,
                    RetainUntil: retainUntil,
                    RetentionYears: 10));
            }
        }

        return holds;
    }

    private IRegionalStatisticsChannel ResolveIstatChannel(ComplianceGenerationContext context)
    {
        var requested = context.RegionalChannelOverride ?? context.Configuration.Compliance?.Italy?.Istat?.RegionalChannel;
        return _istatChannels.Resolve(requested)
            ?? throw new ComplianceValidationException(new ComplianceValidationResult(false,
            [
                new ComplianceMissingItem(
                    ItalyComplianceRegistration.IstatObligationId,
                    "hotel",
                    "system",
                    "ISTAT regional channel",
                    "Compliance.Italy.Istat.RegionalChannel",
                    $"Unknown ISTAT regional channel '{requested}'. Available channels: {string.Join(", ", _istatChannels.All.Select(c => c.ChannelId))}.")
            ]));
    }

    private static ComplianceValidationResult ValidateLinkedFatturaPa(ComplianceGenerationContext context)
    {
        var err = FatturaPaRegistration.ValidateSettings(context.Configuration.FatturaPa);
        if (err is null)
            return ComplianceValidationResult.Valid();
        return new ComplianceValidationResult(false,
        [
            new ComplianceMissingItem(
                ItalyComplianceRegistration.FatturaPaObligationId,
                "hotel",
                "system",
                "FatturaPA configuration",
                "FatturaPa",
                err)
        ]);
    }
}
