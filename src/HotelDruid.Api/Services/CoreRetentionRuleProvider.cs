using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Conservative configurable default retention rules in core.
/// Country compliance add-ons can register additional <see cref="IRetentionRuleProvider"/> instances
/// to layer national statutory holds (e.g. Italy Alloggiati Web / FatturaPA, Spain SES.HOSPEDAJES,
/// Germany AO / BMG) without modifying core privacy logic.
/// </summary>
public sealed class CoreRetentionRuleProvider : IRetentionRuleProvider
{
    public const int DefaultInvoiceRetentionYears = 10;
    public const int DefaultAccountingRetentionYears = 10;
    public const int DefaultDunningRetentionYears = 10;

    public string ProviderId => "core";
    public string DisplayName => "Core configurable defaults";

    public static int GetInvoiceYears(SystemConfiguration? config)
        => ClampYears(config?.Privacy?.InvoiceRetentionYears, DefaultInvoiceRetentionYears);

    public static int GetAccountingYears(SystemConfiguration? config)
        => ClampYears(config?.Privacy?.AccountingRetentionYears, DefaultAccountingRetentionYears);

    public static int GetDunningYears(SystemConfiguration? config)
        => ClampYears(config?.Privacy?.DunningRetentionYears, DefaultDunningRetentionYears);

    public static int? GetGuestRegistrationYears(SystemConfiguration? config, string? registrationStandard)
    {
        if (config?.Privacy?.GuestRegistrationRetentionYears is int configured)
            return configured > 0 ? configured : null;
        return FilingRetention.Years(registrationStandard ?? config?.RegistrationStandard);
    }

    public IReadOnlyList<PrivacyRetentionHold> Evaluate(PrivacyRetentionContext context, DateOnly asOfDate)
    {
        var holds = new List<PrivacyRetentionHold>();
        var config = context.Configuration;

        switch (context.Category)
        {
            case PrivacyRecordCategory.Booking:
                if (context.ReferenceDate is DateOnly departure && departure >= asOfDate)
                {
                    holds.Add(new PrivacyRetentionHold(
                        RuleId: "core:active-stay",
                        ProviderId: ProviderId,
                        Reason: "Active or upcoming stay cannot be erased before departure.",
                        Action: PrivacyEraseAction.Retain,
                        RetainUntil: departure,
                        RetentionYears: null));
                }
                break;

            case PrivacyRecordCategory.Invoice:
                if (context.IsIssuedFinancialDocument)
                {
                    var years = GetInvoiceYears(config);
                    if (years > 0)
                    {
                        var retainUntil = context.ReferenceDate?.AddYears(years);
                        if (retainUntil is null || asOfDate < retainUntil.Value)
                        {
                            holds.Add(new PrivacyRetentionHold(
                                RuleId: "core:invoice-retention",
                                ProviderId: ProviderId,
                                Reason: $"Issued financial documents are retained for {years} years under core accounting defaults.",
                                Action: PrivacyEraseAction.Retain,
                                RetainUntil: retainUntil,
                                RetentionYears: years));
                        }
                    }
                }
                break;

            case PrivacyRecordCategory.Ledger:
            {
                var years = GetAccountingYears(config);
                var retainUntil = years > 0 ? context.ReferenceDate?.AddYears(years) : null;
                holds.Add(new PrivacyRetentionHold(
                    RuleId: "core:ledger-immutable",
                    ProviderId: ProviderId,
                    Reason: years > 0
                        ? $"Immutable accounting ledger entries are retained for {years} years to preserve book balance."
                        : "Immutable accounting ledger entries cannot be deleted without breaking book balance.",
                    Action: PrivacyEraseAction.Retain,
                    RetainUntil: retainUntil,
                    RetentionYears: years > 0 ? years : null));
                break;
            }

            case PrivacyRecordCategory.Payment:
            case PrivacyRecordCategory.ChannelData:
            {
                var years = GetAccountingYears(config);
                if (years > 0)
                {
                    var retainUntil = context.ReferenceDate?.AddYears(years);
                    if (retainUntil is null || asOfDate < retainUntil.Value)
                    {
                        holds.Add(new PrivacyRetentionHold(
                            RuleId: "core:accounting-retention",
                            ProviderId: ProviderId,
                            Reason: $"Accounting and payment records are retained for {years} years under core defaults.",
                            Action: PrivacyEraseAction.Retain,
                            RetainUntil: retainUntil,
                            RetentionYears: years));
                    }
                }
                break;
            }

            case PrivacyRecordCategory.Dunning:
            {
                var years = GetDunningYears(config);
                if (years > 0)
                {
                    var retainUntil = context.ReferenceDate?.AddYears(years);
                    if (retainUntil is null || asOfDate < retainUntil.Value)
                    {
                        holds.Add(new PrivacyRetentionHold(
                            RuleId: "core:dunning-retention",
                            ProviderId: ProviderId,
                            Reason: $"Dunning notices are retained for {years} years alongside receivable records.",
                            Action: PrivacyEraseAction.Retain,
                            RetainUntil: retainUntil,
                            RetentionYears: years));
                    }
                }
                break;
            }

            case PrivacyRecordCategory.GuestRegistration:
            {
                var years = GetGuestRegistrationYears(config, context.RegistrationStandard);
                if (years is > 0)
                {
                    var retainUntil = context.ReferenceDate?.AddYears(years.Value);
                    if (retainUntil is null || asOfDate < retainUntil.Value)
                    {
                        holds.Add(new PrivacyRetentionHold(
                            RuleId: "core:guest-registration",
                            ProviderId: ProviderId,
                            Reason: $"Guest registration data is retained for {years.Value} year(s) after departure per active registration standard.",
                            Action: PrivacyEraseAction.Retain,
                            RetainUntil: retainUntil,
                            RetentionYears: years.Value));
                    }
                }
                break;
            }
        }

        return holds;
    }

    private static int ClampYears(int? configured, int fallback)
    {
        if (!configured.HasValue)
            return fallback;
        return Math.Clamp(configured.Value, 0, 100);
    }
}
