namespace HotelDruid.Api.Models;

public static class TariffCostCollections
{
    public const string Profiles = "tariff_cost_profiles";
    public const string Overrides = "tariff_cost_overrides";
    public const string ChannelCommissions = "tariff_channel_commissions";
}

/// <summary>
/// Hotel-wide default or dated cost profile. Variable costs are stored ex-recoverable VAT.
/// Fixed costs are attributable amounts for the profile period (annual when the profile is the default).
/// </summary>
public class TariffCostProfileStorageModel
{
    public string? Name { get; set; }
    /// <summary>Hotel or RoomGroup.</summary>
    public string Scope { get; set; } = "Hotel";
    public string? RoomGroupId { get; set; }
    public List<string>? RoomIds { get; set; }
    /// <summary>Default, Month, Season, or Year.</summary>
    public string PeriodKind { get; set; } = "Default";
    public DateOnly? PeriodStart { get; set; }
    public DateOnly? PeriodEnd { get; set; }
    public decimal VariableCostPerRoomNight { get; set; }
    public decimal VariableCostPerGuestNight { get; set; }
    public decimal VariableCostPerStay { get; set; }
    /// <summary>True when stored variable costs already exclude recoverable VAT.</summary>
    public bool CostsExcludeRecoverableVat { get; set; } = true;
    public decimal RoomGroupFixedCosts { get; set; }
    public decimal PropertyFixedCostShare { get; set; }
    /// <summary>Target occupancy from 1 to 100.</summary>
    public decimal TargetOccupancyPercent { get; set; } = 70m;
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class TariffCostOverrideStorageModel
{
    public string? TariffId { get; set; }
    public decimal IncludedBreakfastPerGuestNight { get; set; }
    public decimal IncludedMealsPerGuestNight { get; set; }
    public decimal ExtraVariableCostPerNight { get; set; }
    public decimal ExtraVariableCostPerStay { get; set; }
    public string? DefaultChannel { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class TariffChannelCommissionStorageModel
{
    public string ChannelKey { get; set; } = "Direct";
    public string? DisplayName { get; set; }
    public decimal GrossCommissionPercent { get; set; }
    public decimal NetCommissionPercent { get; set; }
    public decimal FixedFeePerStay { get; set; }
    public DateTime? CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public record TariffCostProfileDto(
    string? Id,
    string? Name,
    string Scope,
    string? RoomGroupId,
    List<string>? RoomIds,
    string PeriodKind,
    DateOnly? PeriodStart,
    DateOnly? PeriodEnd,
    decimal VariableCostPerRoomNight,
    decimal VariableCostPerGuestNight,
    decimal VariableCostPerStay,
    bool CostsExcludeRecoverableVat,
    decimal RoomGroupFixedCosts,
    decimal PropertyFixedCostShare,
    decimal TargetOccupancyPercent,
    DateTime? CreatedAt,
    DateTime? UpdatedAt);

public record TariffCostOverrideDto(
    string? Id,
    string? TariffId,
    decimal IncludedBreakfastPerGuestNight,
    decimal IncludedMealsPerGuestNight,
    decimal ExtraVariableCostPerNight,
    decimal ExtraVariableCostPerStay,
    string? DefaultChannel,
    DateTime? CreatedAt,
    DateTime? UpdatedAt);

public record TariffChannelCommissionDto(
    string? Id,
    string ChannelKey,
    string? DisplayName,
    decimal GrossCommissionPercent,
    decimal NetCommissionPercent,
    decimal FixedFeePerStay,
    DateTime? CreatedAt,
    DateTime? UpdatedAt);

public record TariffContributionPreviewRequest(
    string? TariffId,
    decimal? QuotedRate,
    int Nights = 1,
    int GuestCount = 1,
    DateOnly? StayDate = null,
    string? RoomId = null,
    string? ChannelKey = null,
    string? BookerId = null,
    bool RateIsPerStay = false);

public record TariffChannelComparisonDto(
    string ChannelKey,
    string DisplayName,
    decimal NetRevenue,
    decimal Commission,
    decimal DbI,
    decimal DbII,
    decimal ContributionMarginPercent,
    string Advisory);

public record TariffContributionBreakdownDto(
    decimal QuotedRate,
    decimal GuestPaid,
    decimal VatAmount,
    decimal NetRevenue,
    decimal CityTaxExcluded,
    decimal VariableCosts,
    decimal Commission,
    decimal AllocatedFixedCosts,
    decimal DbIPerNight,
    decimal DbIIPerNight,
    decimal DbIPerStay,
    decimal DbIIPerStay,
    decimal ContributionMarginPercent,
    decimal FloorRate,
    decimal BreakEvenRate,
    decimal? BreakEvenOccupancyPercent,
    string Advisory,
    string? CostProfileId,
    string? ChannelKey,
    IReadOnlyList<TariffChannelComparisonDto> ChannelComparison);

public record TariffBookerLinkDto(
    string BookerId,
    string Name,
    decimal? CommissionPercent,
    decimal? DiscountPercent);

public record TariffChannelLinkDto(
    string ChannelId,
    string ChannelName,
    string? OfferId,
    string? OfferName);

public record TariffRelationshipDto(
    string TariffId,
    bool IsBookerRelated,
    bool IsChannelBookingTariff,
    string Kind,
    IReadOnlyList<TariffBookerLinkDto> Bookers,
    IReadOnlyList<TariffChannelLinkDto> Channels);

public record TariffCoverageHorizonDto(
    string Horizon,
    int Nights,
    int PricedNights,
    int GapNights,
    decimal CoveragePercent,
    IReadOnlyList<TariffCoverageGapDto> Gaps);

public record TariffCoverageGapDto(DateOnly Start, DateOnly End, int Nights);

public record TariffCoverageDto(
    string TariffId,
    IReadOnlyList<TariffCoverageHorizonDto> Horizons);

public record TariffMonthPointDto(
    int Year,
    int Month,
    decimal BookedRevenue,
    decimal BookedDbI,
    decimal BookedDbII,
    decimal PlannedRevenue,
    decimal PlannedDbI,
    decimal PlannedDbII,
    decimal PriorYearRevenue,
    decimal PriorYearDbI,
    decimal PriorYearDbII);

public record TariffSumContributionDto(
    decimal PastNetRevenue,
    decimal PastDbI,
    decimal PastDbII,
    decimal FutureNetRevenue,
    decimal FutureDbI,
    decimal FutureDbII,
    decimal TotalNetRevenue,
    decimal TotalDbI,
    decimal TotalDbII);

public record TariffAnalyticsDto(
    string TariffId,
    TariffSumContributionDto SumContribution,
    IReadOnlyList<TariffMonthPointDto> FuturePlan,
    decimal? AnnualGrowthRevenuePercent,
    decimal? AnnualGrowthDbIPercent,
    decimal? AnnualGrowthDbIIPercent,
    TariffContributionBreakdownDto? Preview,
    TariffCoverageDto Coverage,
    TariffRelationshipDto Relationship);

public record TariffOverviewRowDto(
    string TariffId,
    string Name,
    decimal BaseRate,
    bool IsActive,
    TariffRelationshipDto Relationship,
    TariffCoverageDto Coverage,
    string? Advisory,
    decimal? SumDbI,
    decimal? SumDbII,
    decimal? SumNetRevenue);

public record TariffRollForwardRequest(
    int Years = 1,
    int DayOffset = 0,
    decimal? PercentAdjustment = null,
    decimal? AmountAdjustment = null,
    bool CopyCostProfiles = false);

public record TariffRollForwardResultDto(
    string TariffId,
    int SeasonsAdded,
    int CostProfilesCopied,
    IReadOnlyList<string> SeasonIds);

public record TariffCostProfileSuggestionDto(
    decimal TargetOccupancyPercent,
    decimal PropertyFixedCostShare,
    decimal VariableCostPerRoomNight,
    decimal PriorYearOccupancyPercent,
    decimal PriorYearExpenses,
    int PriorYear);
