using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.UnitedKingdom;

public sealed partial class UkCompliancePack
{
    public ComplianceDocumentPrivacy? GetDocumentPrivacy(
        string obligationId, ComplianceGeneratedDocument document, ComplianceGenerationContext context)
    {
        var privacy = new ComplianceDocumentPrivacy();
        var id = obligationId.ToLowerInvariant();
        if (id == UkComplianceRegistration.HotelRecordsObligationId)
        {
            var until = document.PeriodTo.AddMonths(12);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-gb:hotel-records-12m", PackId,
                "UK Immigration (Hotel Records) Order 1972 records must be retained for 12 months.",
                PrivacyEraseAction.Retain, until, 1);
            return privacy;
        }
        if (id is UkComplianceRegistration.MtdVatObligationId or UkComplianceRegistration.VisitorLevyObligationId)
        {
            var until = document.PeriodTo.AddYears(6);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-gb:hmrc-vat-6y", PackId,
                "UK HMRC VAT and visitor levy records must be retained for 6 years.",
                PrivacyEraseAction.Retain, until, 6);
            return privacy;
        }
        return null;
    }
}
