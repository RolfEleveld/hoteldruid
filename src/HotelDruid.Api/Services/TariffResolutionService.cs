using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>Result of resolving which tariff applies to a room for a given stay and guest count.</summary>
public record TariffResolutionResult(
    string TariffId,
    string TariffName,
    int Nights,
    double BasePricePerNight,
    double AdjustedPricePerNight,
    double TotalPrice,
    string? AppliedSeasonName,
    string ApplicabilityMode,
    IReadOnlyList<TariffDailySegment>? DailySegments = null,
    string RateUnit = TariffRules.Daily
);

/// <summary>One night in a multi-tariff stay.</summary>
public record TariffDailySegment(
    DateOnly Date,
    string TariffId,
    string TariffName,
    double Price
);

public interface ITariffResolutionService
{
    /// <summary>
    /// Picks the best-matching active tariff assigned to <paramref name="roomId"/> for the given stay,
    /// applies any overlapping seasonal adjustment, and computes the total price.
    /// Returns null when the room has no assigned/active tariffs or the dates are invalid.
    /// </summary>
    Task<TariffResolutionResult?> ResolveAsync(string roomId, DateOnly arrivalDate, DateOnly departureDate, int guestCount);
}

/// <summary>
/// Resolves the applicable room-rate tariff. Highest Priority wins among matching tariffs
/// assigned to the room. Equal priority uses specificity, then tariff id order.
/// Daily, Weekly, and Monthly units share this path.
/// </summary>
public class TariffResolutionService : ITariffResolutionService
{
    private readonly IKeyValueStore _store;

    public TariffResolutionService(IKeyValueStore store)
    {
        _store = store;
    }

    public async Task<TariffResolutionResult?> ResolveAsync(string roomId, DateOnly arrivalDate, DateOnly departureDate, int guestCount)
    {
        if (string.IsNullOrWhiteSpace(roomId) || departureDate <= arrivalDate)
        {
            return null;
        }

        var effectiveGuestCount = Math.Max(1, guestCount);

        var assignmentIdx = await _store.GetIndexAsync("tariff_assignments");
        var assignedTariffIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in assignmentIdx)
        {
            var assignment = await _store.GetAsync<TariffAssignmentStorageModel>("tariff_assignments", kvp.Value);
            if (assignment is not null
                && string.Equals(assignment.TargetType, "Room", StringComparison.OrdinalIgnoreCase)
                && string.Equals(assignment.TargetId, roomId, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(assignment.TariffId))
            {
                assignedTariffIds.Add(assignment.TariffId!);
            }
        }

        if (assignedTariffIds.Count == 0)
        {
            return null;
        }

        TariffStorageModel? bestTariff = null;
        string? bestTariffId = null;
        var bestNights = 0;
        var bestUnits = 0;

        foreach (var tariffId in assignedTariffIds)
        {
            var tariff = await _store.GetAsync<TariffStorageModel>("tariffs", tariffId);
            if (tariff is null || !tariff.IsActive)
            {
                continue;
            }

            if (!TariffRules.TryMatchStay(tariff, arrivalDate, departureDate, effectiveGuestCount, out var nights, out var units))
            {
                continue;
            }

            if (!TariffRules.IsBetterCandidate(tariff, tariffId, bestTariff, bestTariffId))
            {
                continue;
            }

            bestTariff = tariff;
            bestTariffId = tariffId;
            bestNights = nights;
            bestUnits = units;
        }

        if (bestTariff is null || bestTariffId is null)
        {
            return null;
        }

        var unitPrice = bestTariff.PricePerNight;
        string? appliedSeasonName = null;

        var seasonIdx = await _store.GetIndexAsync("tariff_seasons");
        foreach (var kvp in seasonIdx)
        {
            var season = await _store.GetAsync<TariffSeasonStorageModel>("tariff_seasons", kvp.Value);
            if (season is null || !string.Equals(season.TariffId, bestTariffId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (arrivalDate < season.StartDate || arrivalDate > season.EndDate)
            {
                continue;
            }

            unitPrice = TariffRules.ApplySeason(unitPrice, season);
            appliedSeasonName = season.Name;
            break;
        }

        var extraGuests = Math.Max(0, effectiveGuestCount - 1);
        var perPersonPerNight = bestTariff.PricePerPerson ?? 0;
        var totalPrice = TariffRules.ComputeTotal(unitPrice, bestUnits, bestNights, effectiveGuestCount, bestTariff.PricePerPerson);
        var rateUnit = TariffRules.NormalizeRateUnit(bestTariff.RateUnit);
        var stayCharge = bestUnits * unitPrice;
        var nightlyStayShare = bestNights > 0 ? stayCharge / bestNights : 0;

        List<TariffDailySegment>? daily = null;
        if (bestNights > 1)
        {
            daily = new List<TariffDailySegment>();
            for (int i = 0; i < bestNights; i++)
            {
                var nightDate = arrivalDate.AddDays(i);
                daily.Add(new TariffDailySegment(
                    nightDate,
                    bestTariffId,
                    bestTariff.Name ?? string.Empty,
                    nightlyStayShare + (extraGuests * perPersonPerNight)));
            }
        }

        return new TariffResolutionResult(
            bestTariffId,
            bestTariff.Name ?? string.Empty,
            bestNights,
            bestTariff.PricePerNight,
            unitPrice,
            totalPrice,
            appliedSeasonName,
            bestTariff.ApplicabilityMode ?? "AnyDay",
            daily,
            rateUnit);
    }
}
