using System.Globalization;
using System.Text;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.UnitedKingdom;

/// <summary>
/// Optional monthly occupancy summary for the VisitEngland / VisitScotland / Visit Wales / ONS
/// Accommodation Occupancy Survey. Note: participation is VOLUNTARY unless the establishment
/// receives a statutory ONS notice under the Statistics of Trade Act 1947.
/// </summary>
public static class UkOccupancySurveyFormatter
{
    public const string Format = "gb-occupancy-survey-csv";
    public const string OfficialSpecUrl = "https://www.visitbritain.org/research-insights/england-occupancy-survey";

    public static ComplianceValidationResult Validate(ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.UnitedKingdom?.OccupancySurvey;
        var cfgErr = UkComplianceRegistration.ValidateOccupancySurvey(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(UkComplianceRegistration.OccupancySurveyObligationId,
                "hotel", "system", "Hotel configuration", "Compliance.UnitedKingdom.OccupancySurvey", cfgErr));
        }
        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument Generate(ComplianceGenerationContext context)
    {
        var validation = Validate(context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.UnitedKingdom!.OccupancySurvey!;
        var days = Math.Max(1, context.PeriodTo.DayNumber - context.PeriodFrom.DayNumber + 1);
        var availableRoomNights = settings.AvailableRooms * days;
        var availableBedNights = settings.AvailableBeds * days;

        var occupiedRoomNights = 0;
        var occupiedBedNights = 0;
        foreach (var stay in context.Stays.Where(s =>
                     !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                     && !string.Equals(s.Status, "canceled", StringComparison.OrdinalIgnoreCase)
                     && s.ArrivalDate <= context.PeriodTo && s.DepartureDate > context.PeriodFrom))
        {
            var start = stay.ArrivalDate > context.PeriodFrom ? stay.ArrivalDate : context.PeriodFrom;
            var end = stay.DepartureDate < context.PeriodTo.AddDays(1) ? stay.DepartureDate : context.PeriodTo.AddDays(1);
            var n = Math.Max(0, end.DayNumber - start.DayNumber);
            occupiedRoomNights += n;
            occupiedBedNights += n * Math.Max(1, stay.Guests.Count > 0 ? stay.Guests.Count : stay.GuestCount);
        }

        var roomOccPct = availableRoomNights > 0 ? Math.Round(100m * occupiedRoomNights / availableRoomNights, 2) : 0m;
        var bedOccPct = availableBedNights > 0 ? Math.Round(100m * occupiedBedNights / availableBedNights, 2) : 0m;

        var sb = new StringBuilder();
        sb.AppendLine("Month,EstablishmentRef,AvailableRoomNights,OccupiedRoomNights,RoomOccupancyPercent,AvailableBedNights,OccupiedBedNights,BedOccupancyPercent,Mandatory");
        sb.AppendLine($"{context.PeriodFrom:yyyy-MM},{settings.EstablishmentReference ?? ""},{availableRoomNights},{occupiedRoomNights},{roomOccPct.ToString("0.00", CultureInfo.InvariantCulture)},{availableBedNights},{occupiedBedNights},{bedOccPct.ToString("0.00", CultureInfo.InvariantCulture)},Voluntary");

        var docId = $"gb-occupancy-{context.PeriodFrom:yyyyMM}-{context.UtcNow:yyyyMMddHHmmss}";
        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: UkComplianceRegistration.CountryCode,
            ObligationId: UkComplianceRegistration.OccupancySurveyObligationId,
            Format: Format,
            FileName: $"uk-occupancy-survey-{context.PeriodFrom:yyyy-MM}.csv",
            ContentType: "text/csv; charset=utf-8",
            Content: sb.ToString(),
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: 1,
            DryRun: true,
            Status: "dry-run-generated",
            Summary: new Dictionary<string, object?>
            {
                ["mandatory"] = false,
                ["occupiedRoomNights"] = occupiedRoomNights,
                ["roomOccupancyPercent"] = roomOccPct,
                ["bedOccupancyPercent"] = bedOccPct,
                ["transmissionMode"] = "dry-run"
            });
    }
}
