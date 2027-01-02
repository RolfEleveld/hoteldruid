using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Austria;

public static class AustriaCompliancePackFactory
{
    public static ICountryCompliancePack Create() => new AustriaCompliancePack();
}

public sealed partial class AustriaCompliancePack : ICountryCompliancePack
{
    public const string EventDocumentGenerated = "compliance.at.document_generated";
    public const string EventValidationFailed = "compliance.at.validation_failed";

    public string CountryCode => AustriaComplianceRegistration.CountryCode;
    public string CountryName => "Austria";
    public string PackId => AustriaComplianceRegistration.PackId;
    public string DisplayName => "Austria Compliance Pack (Gästeverzeichnis, Statistik Austria, ebInterface/PEPPOL, RKSV, Ortstaxe)";

    public CompliancePackDescriptor Describe() => new(
        CountryCode: CountryCode,
        CountryName: CountryName,
        PackId: PackId,
        DisplayName: DisplayName,
        Description: "Optional Austrian hospitality compliance pack: MeldeG §§ 5, 10 Gästeverzeichnis (individual & collective Reisegruppen), monthly Statistik Austria Beherbergungsstatistik XML, federal B2G e-invoicing (ebInterface 6.1 + EN 16931/PEPPOL reuse), RKSV DEP + Beleg-QR behind pluggable IAustriaRksvSigner, and Bundesland Ortstaxe CSV backed by dated runtime rate tables.",
        Obligations:
        [
            new ComplianceObligationDescriptor(
                ObligationId: AustriaComplianceRegistration.GaesteverzeichnisObligationId,
                CountryCode: CountryCode,
                Name: "Gästeverzeichnis / Meldeschein (MeldeG §§ 5, 10)",
                Category: "police",
                Description: "Electronic Gästeverzeichnis supporting individual guest sheets and collective Reisegruppen (§ 10 Abs. 1a MeldeG). Travel document required for non-Austrian guests (§ 10 Abs. 2). Retained 7 years (§ 10 Abs. 5).",
                RequiredToCollect: AustriaComplianceFields.GaesteverzeichnisGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: GaesteverzeichnisFormatter.Format,
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Within 24 hours of arrival (§ 5 Abs. 1 MeldeG); retained 7 years (§ 10 Abs. 5 MeldeG).",
                    Frequency: "Daily / per arrival",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Meldegesetz 1991 §§ 5, 10 (Gästeverzeichnis)",
                    OfficialSpecUrl: GaesteverzeichnisFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Austria.Gaesteverzeichnis.MunicipalityCode", "Compliance.Austria.Gaesteverzeichnis.AccommodationName"],
                LinkedExistingAddOn: false),
            new ComplianceObligationDescriptor(
                ObligationId: AustriaComplianceRegistration.BeherbergungsstatistikObligationId,
                CountryCode: CountryCode,
                Name: "Statistik Austria — Beherbergungsstatistik",
                Category: "statistics",
                Description: "Monthly arrivals and overnight stays by guest country of residence for municipality / Statistik Austria eQuest-Web submission.",
                RequiredToCollect: AustriaComplianceFields.BeherbergungsstatistikGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: BeherbergungsstatistikAtFormatter.Format,
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Monthly, typically by the 10th of the following month (via municipality / eQuest-Web).",
                    Frequency: "Monthly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Statistik Austria Beherbergungsstatistik",
                    OfficialSpecUrl: BeherbergungsstatistikAtFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Austria.Beherbergungsstatistik.MunicipalityCode", "Compliance.Austria.Beherbergungsstatistik.EstablishmentCode", "Compliance.Austria.Beherbergungsstatistik.AvailableRooms", "Compliance.Austria.Beherbergungsstatistik.AvailableBeds"],
                LinkedExistingAddOn: false),
            new ComplianceObligationDescriptor(
                ObligationId: AustriaComplianceRegistration.EInvoiceObligationId,
                CountryCode: CountryCode,
                Name: "Austrian E-Invoicing (Federal B2G e-rechnung.gv.at — ebInterface 6.1 / PEPPOL EN 16931)",
                Category: "einvoicing",
                Description: "ebInterface 6.1 XML export for federal B2G (e-rechnung.gv.at); EN 16931 / PEPPOL BIS Billing 3.0 reuses /api/billing/documents/{id}/render?format=einvoice. Dated VAT from runtime table at-vat.",
                RequiredToCollect: Array.Empty<ComplianceFieldRequirement>(),
                Delivery: new ComplianceDeliverySpec(
                    Format: AustriaEInvoiceFormatter.Format,
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "Mandatory for federal B2G suppliers (e-rechnung.gv.at); 7-year retention (§ 132 BAO).",
                    Frequency: "Per invoice",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "e-rechnung.gv.at — ebInterface 6.1 / PEPPOL EN 16931",
                    OfficialSpecUrl: AustriaEInvoiceFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Austria.EInvoice.UidNumber"],
                LinkedExistingAddOn: false),
            new ComplianceObligationDescriptor(
                ObligationId: AustriaComplianceRegistration.RksvObligationId,
                CountryCode: CountryCode,
                Name: "Registrierkassenpflicht / RKSV (§ 131b BAO)",
                Category: "fiscal",
                Description: "RKSV Datenerfassungsprotokoll (DEP) JSON with chained JWS signatures, Beleg-QR payloads, and FinanzOnline registration metadata via pluggable IAustriaRksvSigner (ships with dry-run simulator; live POS requires certified Signaturerstellungseinheit e.g. A-Trust/PrimeSign).",
                RequiredToCollect: Array.Empty<ComplianceFieldRequirement>(),
                Delivery: new ComplianceDeliverySpec(
                    Format: AustriaRksvFormatter.Format,
                    FileExtension: ".json",
                    ContentType: "application/json; charset=utf-8",
                    DeadlineRule: "Immediate QR receipt at payment; quarterly DEP backup; 7-year retention (§ 132 BAO).",
                    Frequency: "Daily / quarterly DEP backup",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Registrierkassensicherheitsverordnung (RKSV) / § 131b BAO",
                    OfficialSpecUrl: AustriaRksvFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Austria.Rksv.TaxNumber", "Compliance.Austria.Rksv.CashRegisterId", "Compliance.Austria.Rksv.CertificateSerialNumber"],
                LinkedExistingAddOn: false),
            new ComplianceObligationDescriptor(
                ObligationId: AustriaComplianceRegistration.OrtstaxeObligationId,
                CountryCode: CountryCode,
                Name: "Ortstaxe / Nächtigungsabgabe / Aufenthaltsabgabe",
                Category: "tax",
                Description: "Periodic Ortstaxe CSV backed by dated runtime rate tables in AT.json (Vienna 3.2%->5.0%, Tyrol/Innsbruck, Salzburg; status 'verify').",
                RequiredToCollect: AustriaComplianceFields.OrtstaxeGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: AustriaOrtstaxeFormatter.Format,
                    FileExtension: ".csv",
                    ContentType: "text/csv; charset=utf-8",
                    DeadlineRule: "Monthly, typically by the 15th of the following month (varies by Bundesland/municipality).",
                    Frequency: "Monthly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Landes-Ortstaxen / Stadt Wien MA 6",
                    OfficialSpecUrl: AustriaOrtstaxeFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.Austria.Ortstaxe.MunicipalityProfile", "Compliance.Austria.Ortstaxe.MunicipalityName"],
                LinkedExistingAddOn: false)
        ]);

    public bool IsPackEnabled(SystemConfiguration? config) => AustriaComplianceRegistration.IsPackEnabled(config);

    public bool IsObligationEnabled(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config)) return false;
        var at = config!.Compliance!.Austria!;
        return obligationId.ToLowerInvariant() switch
        {
            AustriaComplianceRegistration.GaesteverzeichnisObligationId => at.Gaesteverzeichnis?.Enabled == true,
            AustriaComplianceRegistration.BeherbergungsstatistikObligationId => at.Beherbergungsstatistik?.Enabled == true,
            AustriaComplianceRegistration.EInvoiceObligationId => at.EInvoice?.Enabled == true,
            AustriaComplianceRegistration.RksvObligationId => at.Rksv?.Enabled == true,
            AustriaComplianceRegistration.OrtstaxeObligationId => at.Ortstaxe?.Enabled == true,
            _ => false
        };
    }

    public string? ValidatePackConfiguration(SystemConfiguration? config)
        => AustriaComplianceRegistration.ValidateSettings(config?.CountryCode, config?.Compliance?.Austria);

    public string? ValidateObligationConfiguration(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config)) return "Austria compliance pack is disabled.";
        var at = config!.Compliance!.Austria;
        return obligationId.ToLowerInvariant() switch
        {
            AustriaComplianceRegistration.GaesteverzeichnisObligationId => AustriaComplianceRegistration.ValidateGaesteverzeichnis(at?.Gaesteverzeichnis),
            AustriaComplianceRegistration.BeherbergungsstatistikObligationId => AustriaComplianceRegistration.ValidateBeherbergungsstatistik(at?.Beherbergungsstatistik),
            AustriaComplianceRegistration.EInvoiceObligationId => AustriaComplianceRegistration.ValidateEInvoice(at?.EInvoice),
            AustriaComplianceRegistration.RksvObligationId => AustriaComplianceRegistration.ValidateRksv(at?.Rksv),
            AustriaComplianceRegistration.OrtstaxeObligationId => AustriaComplianceRegistration.ValidateOrtstaxe(at?.Ortstaxe),
            _ => $"Unknown Austria compliance obligation '{obligationId}'."
        };
    }

    public IReadOnlyList<ComplianceFieldRequirement> GetActiveGuestFields(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return Array.Empty<ComplianceFieldRequirement>();
        var fields = new List<ComplianceFieldRequirement>();
        if (IsObligationEnabled(config, AustriaComplianceRegistration.GaesteverzeichnisObligationId))
            fields.AddRange(AustriaComplianceFields.GaesteverzeichnisGuestFields);
        if (IsObligationEnabled(config, AustriaComplianceRegistration.BeherbergungsstatistikObligationId))
            fields.AddRange(AustriaComplianceFields.BeherbergungsstatistikGuestFields);
        if (IsObligationEnabled(config, AustriaComplianceRegistration.OrtstaxeObligationId))
            fields.AddRange(AustriaComplianceFields.OrtstaxeGuestFields);
        return fields;
    }

    public ComplianceValidationResult ValidateObligation(string obligationId, ComplianceGenerationContext context)
        => obligationId.ToLowerInvariant() switch
        {
            AustriaComplianceRegistration.GaesteverzeichnisObligationId => GaesteverzeichnisFormatter.Validate(context),
            AustriaComplianceRegistration.BeherbergungsstatistikObligationId => BeherbergungsstatistikAtFormatter.Validate(context),
            AustriaComplianceRegistration.EInvoiceObligationId => AustriaEInvoiceFormatter.Validate(context),
            AustriaComplianceRegistration.RksvObligationId => AustriaRksvFormatter.Validate(context),
            AustriaComplianceRegistration.OrtstaxeObligationId => AustriaOrtstaxeFormatter.Validate(context),
            _ => throw new KeyNotFoundException($"Unknown Austria compliance obligation '{obligationId}'.")
        };

    public ComplianceGeneratedDocument GenerateObligation(string obligationId, ComplianceGenerationContext context)
        => obligationId.ToLowerInvariant() switch
        {
            AustriaComplianceRegistration.GaesteverzeichnisObligationId => GaesteverzeichnisFormatter.Generate(context),
            AustriaComplianceRegistration.BeherbergungsstatistikObligationId => BeherbergungsstatistikAtFormatter.Generate(context),
            AustriaComplianceRegistration.EInvoiceObligationId => AustriaEInvoiceFormatter.Generate(context),
            AustriaComplianceRegistration.RksvObligationId => AustriaRksvFormatter.Generate(context),
            AustriaComplianceRegistration.OrtstaxeObligationId => AustriaOrtstaxeFormatter.Generate(context),
            _ => throw new KeyNotFoundException($"Unknown Austria compliance obligation '{obligationId}'.")
        };

    public IReadOnlyList<McpToolDefinition> GetMcpTools(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return Array.Empty<McpToolDefinition>();
        return
        [
            new McpToolDefinition(
                Name: "compliance_at_validate",
                Title: "Validate Austria compliance obligation",
                Description: "Validates an Austria compliance obligation before generating.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/validate",
                Parameters: [new("countryCode", "route", "string", true, "Country code ('AT')."), new("obligationId", "route", "string", true, "Obligation id.")],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd).",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false)],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),
            new McpToolDefinition(
                Name: "compliance_at_generate",
                Title: "Generate Austria compliance document",
                Description: "Generates an Austria compliance document in dry-run mode.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/generate",
                Parameters: [new("countryCode", "route", "string", true, "Country code ('AT')."), new("obligationId", "route", "string", true, "Obligation id.")],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd).",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false)],
                AddOnId: PackId),
            new McpToolDefinition(
                Name: "compliance_at_run_due",
                Title: "Run due Austria compliance obligations",
                Description: "One-shot run of all enabled Austria compliance obligations.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/run-due",
                Parameters: [new("countryCode", "route", "string", true, "Country code ('AT').")],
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
            new(EventDocumentGenerated, "Austria compliance document generated (dry-run)", "compliance", PackId),
            new(EventValidationFailed, "Austria compliance export refused due to missing data", "compliance", PackId)
        ];
    }

    public IReadOnlyList<PrivacyRetentionHold> EvaluateRetention(PrivacyRetentionContext context, DateOnly asOfDate)
    {
        if (!IsPackEnabled(context.Configuration)) return Array.Empty<PrivacyRetentionHold>();
        var holds = new List<PrivacyRetentionHold>();
        if (context.Category == PrivacyRecordCategory.GuestRegistration && context.ReferenceDate.HasValue)
        {
            var until = context.ReferenceDate.Value.AddYears(7);
            if (asOfDate <= until)
                holds.Add(new("compliance-at:meldeg-7y", PackId, "Austrian Gästeverzeichnis must be retained for 7 years (§ 10 Abs. 5 MeldeG).", PrivacyEraseAction.Retain, until, 7));
        }
        if (context.Category is PrivacyRecordCategory.Invoice or PrivacyRecordCategory.Payment && context.ReferenceDate.HasValue)
        {
            var until = new DateOnly(context.ReferenceDate.Value.Year + 7, 12, 31);
            if (asOfDate <= until)
                holds.Add(new("compliance-at:bao-132-7y", PackId, "Austrian accounting, RKSV and e-invoice records must be retained for 7 years from year-end (§ 132 Abs. 1 BAO).", PrivacyEraseAction.Retain, until, 7));
        }
        return holds;
    }
}
