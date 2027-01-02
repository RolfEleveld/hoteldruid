using System.Text.RegularExpressions;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Switzerland;

public sealed partial class SwitzerlandCompliancePack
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
            foreach (var g in stay.Guests) yield return g.ClientId;
            if (!string.IsNullOrWhiteSpace(stay.LeadClientId)) yield return stay.LeadClientId;
        }

        if (id == SwitzerlandComplianceRegistration.MeldescheinObligationId)
        {
            var channelId = context.RegionalChannelOverride ?? context.Configuration.Compliance?.Switzerland?.Meldeschein?.CantonalChannel ?? ZurichKapoChannel.Id;
            var forceAll = string.Equals(channelId, TicinoPoliziaChannel.Id, StringComparison.OrdinalIgnoreCase);
            var guests = SwitzerlandMeldescheinCommon.SubjectGuests(context, forceAll).ToList();

            var matches = Regex.Matches(content, @"<meldeschein.*?</meldeschein>", RegexOptions.Singleline, TimeSpan.FromSeconds(5));
            for (var i = 0; i < Math.Min(matches.Count, guests.Count); i++)
                Add(matches[i].Index, matches[i].Length, [guests[i].Guest.ClientId]);

            var reference = guests.Count > 0 ? guests.Max(x => x.Stay.DepartureDate) : document.PeriodTo;
            if (reference < document.PeriodTo) reference = document.PeriodTo;
            var until = reference.AddYears(5);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-ch:cantonal-meldeschein-5y", PackId,
                "Swiss cantonal guest registration records (AIG Art. 16 / VZAE Art. 18) retained up to 5 years per cantonal police rules.",
                PrivacyEraseAction.Retain, until, 5);
            return privacy;
        }

        if (id == SwitzerlandComplianceRegistration.KurtaxeObligationId)
        {
            var stays = SwitzerlandKurtaxeFormatter.GetStaysInPeriod(context)
                .Where(s => SwitzerlandKurtaxeFormatter.ComputeNightsInPeriod(s, context.PeriodFrom, context.PeriodTo) > 0)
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

            var until = new DateOnly(document.PeriodTo.Year + 10, 12, 31);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-ch:or-958f-10y", PackId,
                "Swiss accounting and tax records must be retained for 10 years from calendar year-end (OR Art. 958f / MWSTG Art. 70).",
                PrivacyEraseAction.Retain, until, 10);
            return privacy;
        }

        if (id == SwitzerlandComplianceRegistration.QrBillObligationId)
        {
            var until = new DateOnly(document.PeriodTo.Year + 10, 12, 31);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-ch:or-958f-10y", PackId,
                "Swiss invoicing and QR-bill records must be retained for 10 years from calendar year-end (OR Art. 958f / MWSTG Art. 70).",
                PrivacyEraseAction.Retain, until, 10);
            return privacy;
        }

        // BFS HESTA is strictly aggregated monthly statistics (no personal data)
        return null;
    }
}
