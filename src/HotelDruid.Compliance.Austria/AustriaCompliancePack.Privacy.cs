using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Austria;

public sealed partial class AustriaCompliancePack
{
    public ComplianceDocumentPrivacy? GetDocumentPrivacy(
        string obligationId, ComplianceGeneratedDocument document, ComplianceGenerationContext context)
    {
        var privacy = new ComplianceDocumentPrivacy();
        var id = obligationId.ToLowerInvariant();
        if (id == AustriaComplianceRegistration.GaesteverzeichnisObligationId)
        {
            var until = document.PeriodTo.AddYears(7);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-at:meldeg-7y", PackId,
                "Austrian Gästeverzeichnis must be retained for 7 years (§ 10 Abs. 5 MeldeG).",
                PrivacyEraseAction.Retain, until, 7);
            return privacy;
        }
        if (id is AustriaComplianceRegistration.EInvoiceObligationId or AustriaComplianceRegistration.RksvObligationId or AustriaComplianceRegistration.OrtstaxeObligationId)
        {
            var until = new DateOnly(document.PeriodTo.Year + 7, 12, 31);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-at:bao-132-7y", PackId,
                "Austrian fiscal, RKSV and Ortstaxe records must be retained for 7 years from year-end (§ 132 BAO).",
                PrivacyEraseAction.Retain, until, 7);
            return privacy;
        }
        return null;
    }
}
