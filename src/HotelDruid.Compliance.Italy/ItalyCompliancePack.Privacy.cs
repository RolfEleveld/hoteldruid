using System.Text.RegularExpressions;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy;

public sealed partial class ItalyCompliancePack
{
    public ComplianceDocumentPrivacy? GetDocumentPrivacy(
        string obligationId, ComplianceGeneratedDocument document, ComplianceGenerationContext context)
    {
        var content = document.Content;
        var privacy = new ComplianceDocumentPrivacy();
        var id = obligationId.ToLowerInvariant();

        List<(int Start, int Length)> Lines()
        {
            var result = new List<(int, int)>();
            var start = 0;
            var quoted = false;
            var csv = id == ItalyComplianceRegistration.CityTaxPeriodicObligationId;
            for (var i = 0; i < content.Length; i++)
            {
                if (csv && content[i] == '"')
                    quoted = !quoted;
                if (content[i] == '\n' && !quoted)
                {
                    result.Add((start, i + 1 - start));
                    start = i + 1;
                }
            }
            if (start < content.Length)
                result.Add((start, content.Length - start));
            return result;
        }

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

        if (id == ItalyComplianceRegistration.AlloggiatiObligationId)
        {
            var stays = context.Stays
                .Where(s => !Cancelled(s) && s.ArrivalDate >= context.PeriodFrom && s.ArrivalDate <= context.PeriodTo)
                .OrderBy(s => s.ArrivalDate)
                .ThenBy(s => s.BookingId, StringComparer.Ordinal)
                .ToList();
            var guests = stays.SelectMany(s => AlloggiatiWebFormatter.OrderGuestsForSchedina(s.Guests)).ToList();
            var lines = Lines();
            if (lines.Count != guests.Count)
                throw new InvalidOperationException("Alloggiati Web privacy index does not match the generated records.");
            for (var i = 0; i < lines.Count; i++)
                Add(lines[i].Start, lines[i].Length, [guests[i].ClientId]);

            var reference = stays.Count > 0 ? stays.Max(s => s.DepartureDate) : document.PeriodTo;
            if (reference < document.PeriodTo)
                reference = document.PeriodTo;
            var until = reference.AddYears(5);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-it:alloggiati-5y", PackId,
                "Italian Alloggiati Web police registration receipts/records must be retained for 5 years (Art. 109 TULPS / D.M. 7 gennaio 2013).",
                PrivacyEraseAction.Retain, until, 5);
            return privacy;
        }

        if (id == ItalyComplianceRegistration.IstatObligationId)
        {
            if (document.Format != "ross1000-xml")
            {
                // A custom regional channel has no per-subject mapping. Do not export the whole document,
                // and remove the whole document if one of its guests requests erasure.
                var all = context.Stays
                    .Where(s => !Cancelled(s) && s.ArrivalDate <= context.PeriodTo && s.DepartureDate >= context.PeriodFrom)
                    .SelectMany(StayClients)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (all.Count > 0)
                    privacy.Segments.Add(new ComplianceDocumentSegment { ClientIds = all, Start = 0, Length = content.Length, Opaque = true });
                return privacy;
            }

            var stays = context.Stays
                .Where(s => !Cancelled(s) && s.ArrivalDate <= context.PeriodTo && s.DepartureDate >= context.PeriodFrom)
                .OrderBy(s => s.ArrivalDate)
                .ThenBy(s => s.BookingId, StringComparer.Ordinal)
                .ToList();
            var expected = new List<(string Kind, string ClientId)>();
            for (var day = context.PeriodFrom; day <= context.PeriodTo; day = day.AddDays(1))
            {
                foreach (var g in stays.Where(s => s.ArrivalDate == day).SelectMany(s => s.Guests))
                    expected.Add(("arrivo", g.ClientId));
                foreach (var g in stays.Where(s => s.DepartureDate == day).SelectMany(s => s.Guests))
                    expected.Add(("partenza", g.ClientId));
            }

            var matches = Regex.Matches(content, @"<(arrivo|partenza)>.*?</\1>", RegexOptions.Singleline, TimeSpan.FromSeconds(5));
            if (matches.Count != expected.Count)
                throw new InvalidOperationException("ISTAT privacy index does not match the generated records.");
            for (var i = 0; i < matches.Count; i++)
            {
                if (matches[i].Groups[1].Value != expected[i].Kind)
                    throw new InvalidOperationException("ISTAT privacy index order does not match the generated records.");
                Add(matches[i].Index, matches[i].Length, [expected[i].ClientId]);
            }
            return privacy;
        }

        if (id is ItalyComplianceRegistration.CityTaxPeriodicObligationId or ItalyComplianceRegistration.CityTaxAnnualObligationId)
        {
            if (id == ItalyComplianceRegistration.CityTaxPeriodicObligationId)
            {
                var stays = context.Stays
                    .Where(s => !Cancelled(s) && s.ArrivalDate <= context.PeriodTo && s.DepartureDate > context.PeriodFrom)
                    .OrderBy(s => s.ArrivalDate)
                    .ThenBy(s => s.BookingId, StringComparer.Ordinal)
                    .Where(s => Math.Max(0,
                        (s.DepartureDate < context.PeriodTo.AddDays(1) ? s.DepartureDate : context.PeriodTo.AddDays(1)).DayNumber
                        - (s.ArrivalDate > context.PeriodFrom ? s.ArrivalDate : context.PeriodFrom).DayNumber) > 0)
                    .ToList();
                var lines = Lines();
                if (lines.Count - 1 != stays.Count)
                    throw new InvalidOperationException("City tax privacy index does not match the generated records.");
                for (var i = 0; i < stays.Count; i++)
                    Add(lines[i + 1].Start, lines[i + 1].Length, StayClients(stays[i]));
            }

            var year = id == ItalyComplianceRegistration.CityTaxAnnualObligationId ? document.PeriodFrom.Year : document.PeriodTo.Year;
            var until = new DateOnly(year + 5, 12, 31);
            privacy.DeleteAfter = until;
            privacy.LegalHold = new PrivacyRetentionHold(
                "compliance-it:city-tax-5y", PackId,
                "Italian Imposta di Soggiorno municipal assessment records must be retained for 5 years (L. 296/2006 art. 1 c. 161).",
                PrivacyEraseAction.Retain, until, 5);
            return privacy;
        }

        return null;

        static bool Cancelled(ComplianceStaySnapshot s) => string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase);
    }
}
