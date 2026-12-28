using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

public interface ITariffContributionService
{
    Task<List<TariffCostProfileDto>> ListProfilesAsync();
    Task<TariffCostProfileDto> SaveProfileAsync(TariffCostProfileDto dto);
    Task<bool> DeleteProfileAsync(string id);
    Task<TariffCostProfileSuggestionDto> SuggestDefaultsAsync();

    Task<List<TariffCostOverrideDto>> ListOverridesAsync(string? tariffId);
    Task<TariffCostOverrideDto> SaveOverrideAsync(TariffCostOverrideDto dto);
    Task<bool> DeleteOverrideAsync(string id);

    Task<List<TariffChannelCommissionDto>> ListCommissionsAsync();
    Task<TariffChannelCommissionDto> SaveCommissionAsync(TariffChannelCommissionDto dto);
    Task<bool> DeleteCommissionAsync(string id);

    Task<TariffContributionBreakdownDto> PreviewAsync(TariffContributionPreviewRequest request);
    Task<TariffRelationshipDto> RelationshipAsync(string tariffId);
    Task<List<TariffRelationshipDto>> RelationshipsAsync();
    Task<TariffCoverageDto> CoverageAsync(string tariffId);
    Task<TariffAnalyticsDto> AnalyticsAsync(string tariffId);
    Task<List<TariffOverviewRowDto>> OverviewAsync(bool includeFinancials);
    Task<TariffRollForwardResultDto> RollForwardAsync(string tariffId, TariffRollForwardRequest request, bool allowCostCopy);
    Task DeleteOverridesForTariffAsync(string tariffId);

    /// <summary>
    /// DB I and DB II for each stay, using the same cost-profile lookup as tariff analytics.
    /// A stay without a tariff is omitted so the caller can flag it.
    /// </summary>
    Task<IReadOnlyDictionary<string, TariffContributionBreakdownDto>> ContributionsForStaysAsync(
        IReadOnlyList<(string Id, BookingStorageModel Booking)> stays);
}
