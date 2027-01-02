using System.Text.RegularExpressions;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Germany;

public sealed partial class GermanyCompliancePack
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

        if (id == GermanyComplianceRegistration.MeldescheinObligationId)
        {
            var stays = MeldescheinFormatter.GetArrivalsInPeriod(context).ToList();
            var foreignGuests = stays
                .SelectMany(s => s.Guests)
                .Where(g => !GermanyComplianceFields.IsGermanNational(g.Nationality))
                .ToList();

            var matches = Regex.Matches(content, @"<meldeschein\b.*?</meldeschein>", RegexOptions.Singleline, TimeSpan.FromSeconds(5));
            if (matches.Count != foreignGuests.Count)
                throw new InvalidOperationException("German Meldeschein privacy index does not match generated records.");
            for (var i = 0; i < matches.Count; i++)
                Add(matches[i].Index, matches[i].Length, [foreignGuests[i].ClientId]);

            var reference = stays.Count > 0 ? stays.Max(s => s.DepartureDate) : document.PeriodTo;
            if (reference < document.PeriodTo)
                reference = document.PeriodTo;
            // § 30 Abs. 4 BMG: retain 1 year from departure, then destroy within 3 months.
            var until = reference.AddYears(1);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-de:bmg-meldeschein-1y", PackId,
                "German Meldeschein records must be retained for 1 year from departure (§ 30 Abs. 4 BMG) and destroyed within 3 months thereafter.",
                PrivacyEraseAction.Retain, until, 1);
            return privacy;
        }

        if (id == GermanyComplianceRegistration.CityTaxObligationId)
        {
            var stays = GermanyCityTaxFormatter.GetStaysInPeriod(context)
                .Where(s => GermanyCityTaxFormatter.ComputeNightsInPeriod(s, context.PeriodFrom, context.PeriodTo) > 0)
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
            if (start < content.Length)
                lines.Add((start, content.Length - start));

            if (lines.Count - 1 != stays.Count)
                throw new InvalidOperationException("German city tax privacy index does not match generated records.");
            for (var i = 0; i < stays.Count; i++)
                Add(lines[i + 1].Start, lines[i + 1].Length, StayClients(stays[i]));

            var until = new DateOnly(document.PeriodTo.Year + 8, 12, 31);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-de:ao-147-8y", PackId,
                "German municipal accommodation tax records must be retained for 8 years from calendar year-end (§ 147 Abs. 3–4 AO).",
                PrivacyEraseAction.Retain, until, 8);
            return privacy;
        }

        // Beherbergungsstatistik DATML-RAW XML contains only aggregate country counts (no per-guest PII).
        return privacy;
    }
}
