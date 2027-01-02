using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.UnitedKingdom;

public static class UkCompliancePackFactory
{
    public static ICountryCompliancePack Create() => new UkCompliancePack();
}

public sealed partial class UkCompliancePack : ICountryCompliancePack
{
    public const string EventDocumentGenerated = "compliance.gb.document_generated";
    public const string EventValidationFailed = "compliance.gb.validation_failed";

    public string CountryCode => UkComplianceRegistration.CountryCode;
    public string CountryName => "United Kingdom";
    public string PackId => UkComplianceRegistration.PackId;
    public string DisplayName => "United Kingdom Compliance Pack (Hotel Records 1972, HMRC MTD VAT, Scotland/Wales Visitor Levies, Occupancy Survey)";

    public CompliancePackDescriptor Describe() => new(
        CountryCode: CountryCode,
        CountryName: CountryName,
        PackId: PackId,
        DisplayName: DisplayName,
        Description: "Optional UK hospitality compliance pack: Immigration (Hotel Records) Order 1972, HMRC Making Tax Digital (MTD) for VAT digital records & 9-box bridging export (dated 20% VAT table), Scotland & Wales local visitor levies (Edinburgh 5% from 24 Jul 2026; Wales from Apr 2027), and optional voluntary VisitEngland/ONS occupancy survey. UK B2B e-invoicing is not currently mandatory (HMRC roadmap targets April 2029).",
        Obligations:
        [
            new ComplianceObligationDescriptor(
                ObligationId: UkComplianceRegistration.HotelRecordsObligationId,
                CountryCode: CountryCode,
                Name: "Immigration (Hotel Records) Order 1972 (SI 1972/1689)",
                Category: "police",
                Description: "Register of guests aged 16+ (name, nationality) plus passport number, place of issue, and next destination for non-British/non-Irish guests aged 16+. Kept 12 months for police/immigration inspection.",
                RequiredToCollect: UkComplianceFields.HotelRecordsGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: HotelRecords1972Formatter.Format,
                    FileExtension: ".xml",
                    ContentType: "application/xml; charset=utf-8",
                    DeadlineRule: "On arrival (next destination on or before departure); retained 12 months (SI 1972/1689 Art. 4–5).",
                    Frequency: "Daily / per arrival",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Immigration (Hotel Records) Order 1972 (SI 1972/1689)",
                    OfficialSpecUrl: HotelRecords1972Formatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.UnitedKingdom.HotelRecords1972.PremisesName"],
                LinkedExistingAddOn: false),
            new ComplianceObligationDescriptor(
                ObligationId: UkComplianceRegistration.MtdVatObligationId,
                CountryCode: CountryCode,
                Name: "HMRC Making Tax Digital (MTD) for VAT",
                Category: "tax",
                Description: "Digital VAT records and 9-box MTD VAT bridging JSON export (VAT Notice 700/22) behind pluggable IUkMtdVatProvider (ships with dry-run simulator; live HMRC OAuth2 submission requires HMRC-recognised MTD software). Dated VAT rate from GB.json#gb-vat (20%).",
                RequiredToCollect: Array.Empty<ComplianceFieldRequirement>(),
                Delivery: new ComplianceDeliverySpec(
                    Format: MtdVatBridgingFormatter.Format,
                    FileExtension: ".json",
                    ContentType: "application/json; charset=utf-8",
                    DeadlineRule: "1 month + 7 days after end of VAT period (quarterly or monthly); 6-year VAT record retention (VATA 1994 Sch. 11 para. 6).",
                    Frequency: "Quarterly / Monthly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "HMRC VAT Notice 700/22 (Making Tax Digital for VAT)",
                    OfficialSpecUrl: MtdVatBridgingFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.UnitedKingdom.MtdVat.VatRegistrationNumber"],
                LinkedExistingAddOn: false),
            new ComplianceObligationDescriptor(
                ObligationId: UkComplianceRegistration.VisitorLevyObligationId,
                CountryCode: CountryCode,
                Name: "Local Visitor Levies (Scotland / Wales)",
                Category: "tax",
                Description: "Periodic visitor levy CSV backed by dated runtime rate tables in GB.json (status 'verify'): Edinburgh 5% from 24 Jul 2026 capped at 5 consecutive nights (Visitor Levy (Scotland) Act 2024) and Wales optional local authority levy from Apr 2027 (Wales Act 2025).",
                RequiredToCollect: UkComplianceFields.VisitorLevyGuestFields,
                Delivery: new ComplianceDeliverySpec(
                    Format: UkVisitorLevyFormatter.Format,
                    FileExtension: ".csv",
                    ContentType: "text/csv; charset=utf-8",
                    DeadlineRule: "Quarterly to the relevant local authority / Welsh Revenue Authority (only where a local scheme is in force).",
                    Frequency: "Quarterly",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "Visitor Levy (Scotland) Act 2024 / Wales Visitor Accommodation Act 2025",
                    OfficialSpecUrl: UkVisitorLevyFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.UnitedKingdom.VisitorLevy.LocalAuthorityProfile", "Compliance.UnitedKingdom.VisitorLevy.LocalAuthorityName"],
                LinkedExistingAddOn: false),
            new ComplianceObligationDescriptor(
                ObligationId: UkComplianceRegistration.OccupancySurveyObligationId,
                CountryCode: CountryCode,
                Name: "VisitEngland / ONS Occupancy Survey (Voluntary)",
                Category: "statistics",
                Description: "Optional monthly room and bed occupancy summary CSV. Participation is voluntary unless an establishment receives a statutory ONS notice.",
                RequiredToCollect: Array.Empty<ComplianceFieldRequirement>(),
                Delivery: new ComplianceDeliverySpec(
                    Format: UkOccupancySurveyFormatter.Format,
                    FileExtension: ".csv",
                    ContentType: "text/csv; charset=utf-8",
                    DeadlineRule: "Voluntary monthly submission (if participating).",
                    Frequency: "Monthly (optional)",
                    TransmissionDryRunOnly: true,
                    OfficialSpecName: "VisitEngland / VisitBritain Occupancy Survey",
                    OfficialSpecUrl: UkOccupancySurveyFormatter.OfficialSpecUrl),
                RequiredSettingsKeys: ["Compliance.UnitedKingdom.OccupancySurvey.AvailableRooms", "Compliance.UnitedKingdom.OccupancySurvey.AvailableBeds"],
                LinkedExistingAddOn: false)
        ]);

    public bool IsPackEnabled(SystemConfiguration? config) => UkComplianceRegistration.IsPackEnabled(config);

    public bool IsObligationEnabled(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config)) return false;
        var uk = config!.Compliance!.UnitedKingdom!;
        return obligationId.ToLowerInvariant() switch
        {
            UkComplianceRegistration.HotelRecordsObligationId => uk.HotelRecords1972?.Enabled == true,
            UkComplianceRegistration.MtdVatObligationId => uk.MtdVat?.Enabled == true,
            UkComplianceRegistration.VisitorLevyObligationId => uk.VisitorLevy?.Enabled == true,
            UkComplianceRegistration.OccupancySurveyObligationId => uk.OccupancySurvey?.Enabled == true,
            _ => false
        };
    }

    public string? ValidatePackConfiguration(SystemConfiguration? config)
        => UkComplianceRegistration.ValidateSettings(config?.CountryCode, config?.Compliance?.UnitedKingdom);

    public string? ValidateObligationConfiguration(SystemConfiguration? config, string obligationId)
    {
        if (!IsPackEnabled(config)) return "United Kingdom compliance pack is disabled.";
        var uk = config!.Compliance!.UnitedKingdom;
        return obligationId.ToLowerInvariant() switch
        {
            UkComplianceRegistration.HotelRecordsObligationId => UkComplianceRegistration.ValidateHotelRecords(uk?.HotelRecords1972),
            UkComplianceRegistration.MtdVatObligationId => UkComplianceRegistration.ValidateMtdVat(uk?.MtdVat),
            UkComplianceRegistration.VisitorLevyObligationId => UkComplianceRegistration.ValidateVisitorLevy(uk?.VisitorLevy),
            UkComplianceRegistration.OccupancySurveyObligationId => UkComplianceRegistration.ValidateOccupancySurvey(uk?.OccupancySurvey),
            _ => $"Unknown UK compliance obligation '{obligationId}'."
        };
    }

    public IReadOnlyList<ComplianceFieldRequirement> GetActiveGuestFields(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return Array.Empty<ComplianceFieldRequirement>();
        var fields = new List<ComplianceFieldRequirement>();
        if (IsObligationEnabled(config, UkComplianceRegistration.HotelRecordsObligationId))
            fields.AddRange(UkComplianceFields.HotelRecordsGuestFields);
        if (IsObligationEnabled(config, UkComplianceRegistration.VisitorLevyObligationId))
            fields.AddRange(UkComplianceFields.VisitorLevyGuestFields);
        return fields;
    }

    public ComplianceValidationResult ValidateObligation(string obligationId, ComplianceGenerationContext context)
        => obligationId.ToLowerInvariant() switch
        {
            UkComplianceRegistration.HotelRecordsObligationId => HotelRecords1972Formatter.Validate(context),
            UkComplianceRegistration.MtdVatObligationId => MtdVatBridgingFormatter.Validate(context),
            UkComplianceRegistration.VisitorLevyObligationId => UkVisitorLevyFormatter.Validate(context),
            UkComplianceRegistration.OccupancySurveyObligationId => UkOccupancySurveyFormatter.Validate(context),
            _ => throw new KeyNotFoundException($"Unknown UK compliance obligation '{obligationId}'.")
        };

    public ComplianceGeneratedDocument GenerateObligation(string obligationId, ComplianceGenerationContext context)
        => obligationId.ToLowerInvariant() switch
        {
            UkComplianceRegistration.HotelRecordsObligationId => HotelRecords1972Formatter.Generate(context),
            UkComplianceRegistration.MtdVatObligationId => MtdVatBridgingFormatter.Generate(context),
            UkComplianceRegistration.VisitorLevyObligationId => UkVisitorLevyFormatter.Generate(context),
            UkComplianceRegistration.OccupancySurveyObligationId => UkOccupancySurveyFormatter.Generate(context),
            _ => throw new KeyNotFoundException($"Unknown UK compliance obligation '{obligationId}'.")
        };

    public IReadOnlyList<McpToolDefinition> GetMcpTools(SystemConfiguration? config)
    {
        if (!IsPackEnabled(config)) return Array.Empty<McpToolDefinition>();
        return
        [
            new McpToolDefinition(
                Name: "compliance_gb_validate",
                Title: "Validate UK compliance obligation",
                Description: "Validates a UK compliance obligation before generating.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/validate",
                Parameters: [new("countryCode", "route", "string", true, "Country code ('GB')."), new("obligationId", "route", "string", true, "Obligation id.")],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd).",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false)],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: PackId),
            new McpToolDefinition(
                Name: "compliance_gb_generate",
                Title: "Generate UK compliance document",
                Description: "Generates a UK compliance document in dry-run mode.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/obligations/{obligationId}/generate",
                Parameters: [new("countryCode", "route", "string", true, "Country code ('GB')."), new("obligationId", "route", "string", true, "Obligation id.")],
                HasBody: true,
                BodyDescription: "Optional periodFrom, periodTo (yyyy-MM-dd).",
                BodyProperties: [new("periodFrom", "string", false), new("periodTo", "string", false)],
                AddOnId: PackId),
            new McpToolDefinition(
                Name: "compliance_gb_run_due",
                Title: "Run due UK compliance obligations",
                Description: "One-shot run of all enabled UK compliance obligations.",
                HttpMethod: "POST",
                RouteTemplate: "/api/compliance/{countryCode}/run-due",
                Parameters: [new("countryCode", "route", "string", true, "Country code ('GB').")],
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
            new(EventDocumentGenerated, "UK compliance document generated (dry-run)", "compliance", PackId),
            new(EventValidationFailed, "UK compliance export refused due to missing data", "compliance", PackId)
        ];
    }

    public IReadOnlyList<PrivacyRetentionHold> EvaluateRetention(PrivacyRetentionContext context, DateOnly asOfDate)
    {
        if (!IsPackEnabled(context.Configuration)) return Array.Empty<PrivacyRetentionHold>();
        var holds = new List<PrivacyRetentionHold>();
        if (context.Category == PrivacyRecordCategory.GuestRegistration && context.ReferenceDate.HasValue)
        {
            var until = context.ReferenceDate.Value.AddMonths(12);
            if (asOfDate <= until)
                holds.Add(new("compliance-gb:hotel-records-12m", PackId, "UK Immigration (Hotel Records) Order 1972 records must be retained for 12 months.", PrivacyEraseAction.Retain, until, 1));
        }
        if (context.Category is PrivacyRecordCategory.Invoice or PrivacyRecordCategory.Payment && context.ReferenceDate.HasValue)
        {
            var until = context.ReferenceDate.Value.AddYears(6);
            if (asOfDate <= until)
                holds.Add(new("compliance-gb:hmrc-vat-6y", PackId, "UK HMRC VAT records must be retained for 6 years (VATA 1994 Sch. 11 para. 6).", PrivacyEraseAction.Retain, until, 6));
        }
        return holds;
    }
}
