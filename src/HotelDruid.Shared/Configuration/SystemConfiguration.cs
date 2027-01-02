using System;
using System.Collections.Generic;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Shared.Configuration
{
    public class SystemConfiguration
    {
        public string Id { get; set; } = "system";
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;
        public string? DefaultCurrency { get; set; }
        public int? DefaultYear { get; set; }
        public string? AccountingStandard { get; set; }
        public Dictionary<string, string>? AccountCodes { get; set; }
        public string? RegistrationStandard { get; set; }

        /// <summary>Windows or IANA zone id. Empty means the computer that runs the hotel.</summary>
        public string? TimeZoneId { get; set; }
        public RegistrationProfile? RegistrationCustom { get; set; }
        public bool MessageAutomation { get; set; }
        /// <summary>Personal access tokens. Off until an administrator turns the feature on.</summary>
        public bool PersonalAccessTokensAllowed { get; set; }
        /// <summary>Channel management. Off until an administrator turns the feature on.</summary>
        public bool ChannelManagementAllowed { get; set; }
        /// <summary>Assure secure path and storage. Off until an administrator turns the feature on.</summary>
        public bool AssureSecurePathAndStorage { get; set; }
        /// <summary>Each encrypted backup gets its own salt. The export key stays the same.</summary>
        public bool ExportSaltPerBackup { get; set; } = true;
        public Dictionary<string, int>? InvoiceSequence { get; set; }
        /// <summary>Optional prefix printed in front of a billing document number.</summary>
        public string? BillingNumberPrefix { get; set; }
        /// <summary>Number pattern. Tokens: {prefix}, {year}, {sequence:00000}, {type}, {property}. Empty keeps 2026-00042.</summary>
        public string? BillingNumberFormat { get; set; }
        /// <summary>Receipts take a number of their own. Invoices already do. Off leaves a receipt without that number.</summary>
        public bool NumberReceipts { get; set; }
        /// <summary>A guest with a VAT number can be given an EN 16931 invoice beside the paper bill.</summary>
        public bool BusinessEInvoice { get; set; }
        public List<string>? AdminEmails { get; set; }
        /// <summary>Property default cancellation and no-show guideline. A tariff may replace it.</summary>
        public CancellationPolicyDto? CancellationPolicy { get; set; }
        /// <summary>Days from invoice issue to due date for a company or agency debtor. Empty uses 14.</summary>
        public int? DefaultPaymentTermsDays { get; set; }
        /// <summary>Whether VAT is charged on advance/prepayment invoices (Italy/EU default true). Per-property override via Settings["VatOnPrepayments:{propertyId}"].</summary>
        public bool? VatOnPrepayments { get; set; }
        /// <summary>Default dunning schedule and optional fee/interest settings. Fees and interest default off.</summary>
        public BillingDunningSettingsDto? Dunning { get; set; }
        /// <summary>Optional per-property dunning overrides keyed by sanitized property id.</summary>
        public Dictionary<string, BillingDunningSettingsDto>? DunningByProperty { get; set; }
        /// <summary>Optional Italian FatturaPA add-on settings. Inactive until enabled with valid Partita IVA and SDI registration ID.</summary>
        public FatturaPaSettingsDto? FatturaPa { get; set; }
        /// <summary>ISO 3166-1 alpha-2 country code for the hotel (e.g. "IT", "DE", "ES", "CH", "GB"). Empty disables country compliance packs.</summary>
        public string? CountryCode { get; set; }
        /// <summary>Optional per-country compliance add-on settings. Each pack stays unloaded and inactive until enabled for this hotel's country.</summary>
        public CountryComplianceSettingsDto? Compliance { get; set; }
        /// <summary>MCP tools/list mode: "compact" (default; discovery tools plus ten desk tools) or "full" (every action listed). A ?mode= query on /mcp overrides it.</summary>
        public string? McpToolListMode { get; set; }
        /// <summary>Core GDPR privacy retention defaults. Country add-ons can contribute additional IRetentionRuleProvider rules.</summary>
        public PrivacySettingsDto? Privacy { get; set; }
        public Dictionary<string, string>? Settings { get; set; }
        // Add more configuration fields as needed
    }
}
