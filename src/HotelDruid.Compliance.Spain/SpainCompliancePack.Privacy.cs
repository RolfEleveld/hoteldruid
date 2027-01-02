using System.Text.RegularExpressions;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Spain;

public sealed partial class SpainCompliancePack
{
    public ComplianceDocumentPrivacy? GetDocumentPrivacy(
        string obligationId, ComplianceGeneratedDocument document, ComplianceGenerationContext context)
    {
        var content = document.Content;
        var privacy = new ComplianceDocumentPrivacy();
        var id = obligationId.ToLowerInvariant();

        void Add(int start, int length, IEnumerable<string> clients)
        {
            var ids = clients.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (ids.Count > 0)
                privacy.Segments.Add(new ComplianceDocumentSegment { ClientIds = ids, Start = start, Length = length });
        }

        static IEnumerable<string> StayClients(ComplianceStaySnapshot stay)
        {
            foreach (var g in stay.Guests)
                yield return g.ClientId;
            if (!string.IsNullOrWhiteSpace(stay.LeadClientId))
                yield return stay.LeadClientId;
        }

        if (id == SpainComplianceRegistration.HospedajesObligationId)
        {
            var stays = context.Stays.Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase) && s.ArrivalDate >= context.PeriodFrom && s.ArrivalDate <= context.PeriodTo).OrderBy(s => s.ArrivalDate).ThenBy(s => s.BookingId, StringComparer.Ordinal).ToList();
            var matches = Regex.Matches(content, @"<comunicacion.*?</comunicacion>", RegexOptions.Singleline, TimeSpan.FromSeconds(5));
            for (var i = 0; i < Math.Min(matches.Count, stays.Count); i++)
                Add(matches[i].Index, matches[i].Length, StayClients(stays[i]));

            var reference = stays.Count > 0 ? stays.Max(s => s.DepartureDate) : document.PeriodTo;
            if (reference < document.PeriodTo) reference = document.PeriodTo;
            var until = reference.AddYears(3);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-es:rd933-3y", PackId,
                "Spanish RD 933/2021 Art. 5.3 requires retaining guest and contract registration records for 3 years from the end of the stay.",
                PrivacyEraseAction.Retain, until, 3);
            return privacy;
        }

        if (id == SpainComplianceRegistration.TouristTaxObligationId)
        {
            var stays = SpainTouristTaxFormatter.GetStaysInPeriod(context)
                .Where(s => SpainTouristTaxFormatter.ComputeNightsInPeriod(s, context.PeriodFrom, context.PeriodTo) > 0)
                .ToList();
            var lines = new List<(int Start, int Length)>();
            var start = 0;
            var quoted = false;
            for (var i = 0; i < content.Length; i++)
            {
                if (content[i] == '"') quoted = !quoted;
                if (content[i] == '\n' && !quoted)
                {
                    lines.Add((start, i + 1 - start));
                    start = i + 1;
                }
            }
            if (start < content.Length) lines.Add((start, content.Length - start));
            for (var i = 0; i < Math.Min(lines.Count - 1, stays.Count); i++)
                Add(lines[i + 1].Start, lines[i + 1].Length, StayClients(stays[i]));

            var until = new DateOnly(document.PeriodTo.Year + 6, 12, 31);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-es:ccom-lgt-6y", PackId,
                "Spanish commercial and tax records must be retained for 6 years under Código de Comercio Art. 30 (and 4 years under LGT Art. 66–70).",
                PrivacyEraseAction.Retain, until, 6);
            return privacy;
        }

        if (id is SpainComplianceRegistration.VeriFactuObligationId or SpainComplianceRegistration.TicketBaiObligationId)
        {
            var until = new DateOnly(document.PeriodTo.Year + 6, 12, 31);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-es:ccom-lgt-6y", PackId,
                "Spanish invoicing and VeriFactu records must be retained for 6 years under Código de Comercio Art. 30 (and 4 years under LGT Art. 66–70).",
                PrivacyEraseAction.Retain, until, 6);
            return privacy;
        }

        // INE EOH is strictly aggregated monthly statistics (no personal data)
        return null;
    }
}
