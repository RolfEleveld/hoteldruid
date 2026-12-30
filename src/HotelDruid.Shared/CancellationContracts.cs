namespace HotelDruid.Shared;

/// <summary>How a cancellation or no-show window charges the stay.</summary>
public static class CancellationChargeKind
{
    public const string None = "None";
    public const string Percent = "Percent";
    public const string Nights = "Nights";
    public const string FullStay = "FullStay";
    public const string FirstNight = "FirstNight";

    public static readonly IReadOnlyList<string> All = [None, Percent, Nights, FullStay, FirstNight];

    public static bool IsKnown(string? kind)
        => All.Any(item => string.Equals(item, kind, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The desk event that a snapshotted policy is evaluated against.</summary>
public static class StayPolicyEvent
{
    public const string Cancel = "Cancel";
    public const string NoShow = "NoShow";
    public const string LateArrival = "LateArrival";
}

/// <summary>
/// One cancellation window. The window applies when the hotel-local moment is still
/// at least <see cref="UntilDaysBefore"/> days and <see cref="UntilHoursBefore"/> hours before arrival midnight.
/// Tiers are read from the longest remaining window to the shortest.
/// </summary>
public record CancellationTierDto(
    int UntilDaysBefore = 0,
    int UntilHoursBefore = 0,
    string? ChargeKind = null,
    decimal Percent = 0,
    int Nights = 0);

/// <summary>
/// Rate guideline snapshotted onto a booking. Empty fields fall back to the property default.
/// </summary>
public record CancellationPolicyDto(
    int FreeCancelDays = 7,
    int FreeCancelHours = 0,
    bool NonRefundable = false,
    string? NoShowChargeKind = null,
    decimal NoShowPercent = 100,
    int NoShowNights = 0,
    int LateArrivalGraceDays = 1,
    string? LateArrivalChargeKind = null,
    List<CancellationTierDto>? Tiers = null);

public record PolicyPreviewDto(
    string? Event = null,
    string? Outcome = null,
    decimal StayAmount = 0,
    decimal PenaltyAmount = 0,
    decimal RefundAmount = 0,
    string? ChargeKind = null,
    string? Summary = null,
    bool LateArrivalEligible = false,
    CancellationPolicyDto? Policy = null,
    string? PolicySource = null);

public record PolicyApplyRequest(
    string? Event = null,
    string? Notes = null,
    decimal? OverrideAmount = null,
    string? OverrideReason = null);

public record GroupFolioDto(
    string? GroupKey = null,
    string? GroupCode = null,
    string? GroupName = null,
    string? Channel = null,
    string? ExternalReference = null,
    string? LeadBookingId = null,
    int Year = 0,
    string? ExtrasRouting = null,
    List<BookingPartyDto>? Parties = null,
    List<GroupFolioRoomDto>? Rooms = null,
    decimal StayTotal = 0,
    decimal ExtraTotal = 0,
    decimal CityTaxTotal = 0,
    decimal PrepaidAmount = 0,
    decimal PenaltyTotal = 0,
    decimal CommissionAmount = 0,
    string? CommissionChannel = null);

public record GroupFolioRoomDto(
    string? BookingId = null,
    int Year = 0,
    string? RoomName = null,
    string? GuestName = null,
    DateOnly? ArrivalDate = null,
    DateOnly? DepartureDate = null,
    string? Status = null,
    decimal StayAmount = 0,
    decimal ExtraAmount = 0,
    decimal PenaltyAmount = 0,
    bool IndividuallyInvoiced = false);

public record GroupFolioWriteDto(
    string? ExtrasRouting = null,
    List<BookingPartyDto>? Parties = null,
    string? PayerId = null);

public record GroupInvoiceRequest(
    string? GroupKey = null,
    string? GroupCode = null,
    string? Channel = null,
    string? ExternalReference = null,
    string? PayerId = null,
    int Year = 0);

public record BillingCreditRequest(
    bool Full = true,
    decimal? Amount = null,
    string? Reason = null,
    List<BillingLineDto>? Lines = null,
    decimal? CityTaxAmount = null);

public record ChannelCommissionDto(
    string? Id = null,
    string? GroupKey = null,
    string? Channel = null,
    string? ExternalReference = null,
    decimal BaseAmount = 0,
    decimal RemainingBase = 0,
    decimal Percent = 0,
    decimal FixedFee = 0,
    decimal CommissionAmount = 0,
    string? Status = null);

/// <summary>Where extras go on a group bill. Room charges always go to the group payer.</summary>
public static class GroupExtrasRouting
{
    public const string Guest = "Guest";
    public const string Group = "Group";

    public static string Normalize(string? value)
        => string.Equals(value, Group, StringComparison.OrdinalIgnoreCase) ? Group : Guest;
}
