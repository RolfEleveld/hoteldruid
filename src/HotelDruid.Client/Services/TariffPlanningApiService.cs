using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace HotelDruid.Client.Services;

public interface ITariffPlanningApiService
{
    Task<List<TariffRelationshipDto>> GetRelationshipsAsync();
    Task<TariffRelationshipDto?> GetRelationshipAsync(string tariffId);
    Task<TariffCoverageDto?> GetCoverageAsync(string tariffId);
    Task<List<TariffOverviewRowDto>?> GetOverviewAsync();
    Task<TariffAnalyticsDto?> GetAnalyticsAsync(string tariffId);
    Task<TariffContributionBreakdownDto?> PreviewAsync(TariffContributionPreviewRequest request);
    Task<List<TariffCostProfileDto>> GetCostProfilesAsync();
    Task<TariffCostProfileDto?> SaveCostProfileAsync(TariffCostProfileDto dto);
    Task<TariffCostProfileSuggestionDto?> SuggestCostDefaultsAsync();
    Task<TariffCostOverrideDto?> GetCostOverrideAsync(string tariffId);
    Task<TariffCostOverrideDto?> SaveCostOverrideAsync(TariffCostOverrideDto dto);
    Task<List<TariffChannelCommissionDto>> GetChannelCommissionsAsync();
    Task<TariffChannelCommissionDto?> SaveChannelCommissionAsync(TariffChannelCommissionDto dto);
    Task<TariffRollForwardResultDto?> RollForwardAsync(string tariffId, TariffRollForwardRequest request);
}

public record TariffBookerLinkDto(string BookerId, string Name, decimal? CommissionPercent, decimal? DiscountPercent);
public record TariffChannelLinkDto(string ChannelId, string ChannelName, string? OfferId, string? OfferName);
public record TariffRelationshipDto(
    string TariffId,
    bool IsBookerRelated,
    bool IsChannelBookingTariff,
    string Kind,
    List<TariffBookerLinkDto> Bookers,
    List<TariffChannelLinkDto> Channels);

public record TariffCoverageGapDto(DateOnly Start, DateOnly End, int Nights);
public record TariffCoverageHorizonDto(
    string Horizon,
    int Nights,
    int PricedNights,
    int GapNights,
    decimal CoveragePercent,
    List<TariffCoverageGapDto> Gaps);
public record TariffCoverageDto(string TariffId, List<TariffCoverageHorizonDto> Horizons);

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
    List<TariffChannelComparisonDto>? ChannelComparison);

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
    List<TariffMonthPointDto> FuturePlan,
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

public record TariffCostProfileSuggestionDto(
    decimal TargetOccupancyPercent,
    decimal PropertyFixedCostShare,
    decimal VariableCostPerRoomNight,
    decimal PriorYearOccupancyPercent,
    decimal PriorYearExpenses,
    int PriorYear);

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
    List<string> SeasonIds);

public sealed class TariffPlanningApiService : ITariffPlanningApiService
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public TariffPlanningApiService(HttpClient http) => _http = http;

    public async Task<List<TariffRelationshipDto>> GetRelationshipsAsync()
        => await GetOrDefault("/api/tariffs/relationships", new List<TariffRelationshipDto>()) ?? [];

    public Task<TariffRelationshipDto?> GetRelationshipAsync(string tariffId)
        => GetOrDefault<TariffRelationshipDto?>($"/api/tariffs/{Uri.EscapeDataString(tariffId)}/relationships", null);

    public Task<TariffCoverageDto?> GetCoverageAsync(string tariffId)
        => GetOrDefault<TariffCoverageDto?>($"/api/tariffs/{Uri.EscapeDataString(tariffId)}/coverage", null);

    public async Task<List<TariffOverviewRowDto>?> GetOverviewAsync()
    {
        try
        {
            var response = await _http.GetAsync("/api/tariffs/overview");
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
                return null;
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadFromJsonAsync<List<TariffOverviewRowDto>>(Json);
        }
        catch
        {
            return null;
        }
    }

    public async Task<TariffAnalyticsDto?> GetAnalyticsAsync(string tariffId)
    {
        try
        {
            var response = await _http.GetAsync($"/api/tariffs/{Uri.EscapeDataString(tariffId)}/analytics");
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadFromJsonAsync<TariffAnalyticsDto>(Json);
        }
        catch
        {
            return null;
        }
    }

    public async Task<TariffContributionBreakdownDto?> PreviewAsync(TariffContributionPreviewRequest request)
    {
        try
        {
            var response = await _http.PostAsJsonAsync("/api/tariffs/contribution-preview", request);
            if (!response.IsSuccessStatusCode)
                return null;
            return await response.Content.ReadFromJsonAsync<TariffContributionBreakdownDto>(Json);
        }
        catch
        {
            return null;
        }
    }

    public async Task<List<TariffCostProfileDto>> GetCostProfilesAsync()
        => await GetOrDefault("/api/tariffs/cost-profiles", new List<TariffCostProfileDto>()) ?? [];

    public async Task<TariffCostProfileDto?> SaveCostProfileAsync(TariffCostProfileDto dto)
    {
        var response = string.IsNullOrWhiteSpace(dto.Id)
            ? await _http.PostAsJsonAsync("/api/tariffs/cost-profiles", dto)
            : await _http.PutAsJsonAsync($"/api/tariffs/cost-profiles/{Uri.EscapeDataString(dto.Id)}", dto);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<TariffCostProfileDto>(Json);
    }

    public Task<TariffCostProfileSuggestionDto?> SuggestCostDefaultsAsync()
        => GetOrDefault<TariffCostProfileSuggestionDto?>("/api/tariffs/cost-profiles/suggest-defaults", null);

    public async Task<TariffCostOverrideDto?> GetCostOverrideAsync(string tariffId)
    {
        var list = await GetOrDefault($"/api/tariffs/cost-overrides?tariffId={Uri.EscapeDataString(tariffId)}", new List<TariffCostOverrideDto>());
        return list?.FirstOrDefault();
    }

    public async Task<TariffCostOverrideDto?> SaveCostOverrideAsync(TariffCostOverrideDto dto)
    {
        var response = string.IsNullOrWhiteSpace(dto.Id)
            ? await _http.PostAsJsonAsync("/api/tariffs/cost-overrides", dto)
            : await _http.PutAsJsonAsync($"/api/tariffs/cost-overrides/{Uri.EscapeDataString(dto.Id)}", dto);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<TariffCostOverrideDto>(Json);
    }

    public async Task<List<TariffChannelCommissionDto>> GetChannelCommissionsAsync()
        => await GetOrDefault("/api/tariffs/channel-commissions", new List<TariffChannelCommissionDto>()) ?? [];

    public async Task<TariffChannelCommissionDto?> SaveChannelCommissionAsync(TariffChannelCommissionDto dto)
    {
        var response = string.IsNullOrWhiteSpace(dto.Id)
            ? await _http.PostAsJsonAsync("/api/tariffs/channel-commissions", dto)
            : await _http.PutAsJsonAsync($"/api/tariffs/channel-commissions/{Uri.EscapeDataString(dto.Id)}", dto);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<TariffChannelCommissionDto>(Json);
    }

    public async Task<TariffRollForwardResultDto?> RollForwardAsync(string tariffId, TariffRollForwardRequest request)
    {
        var response = await _http.PostAsJsonAsync($"/api/tariffs/{Uri.EscapeDataString(tariffId)}/roll-forward", request);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(body) ? response.ReasonPhrase : body);
        }
        return await response.Content.ReadFromJsonAsync<TariffRollForwardResultDto>(Json);
    }

    private async Task<T?> GetOrDefault<T>(string url, T? fallback)
    {
        try
        {
            var response = await _http.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                return fallback;
            return await response.Content.ReadFromJsonAsync<T>(Json) ?? fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
