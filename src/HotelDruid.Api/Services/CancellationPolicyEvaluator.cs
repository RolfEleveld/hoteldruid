using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// Evaluates a snapshotted cancellation policy against the hotel clock.
/// Arrival is midnight at the start of the arrival date in the hotel zone.
/// </summary>
public static class CancellationPolicyEvaluator
{
    public static CancellationPolicyDto PropertyDefault() => new(
        FreeCancelDays: 7,
        FreeCancelHours: 0,
        NonRefundable: false,
        NoShowChargeKind: CancellationChargeKind.FullStay,
        NoShowPercent: 100,
        NoShowNights: 0,
        LateArrivalGraceDays: 1,
        LateArrivalChargeKind: CancellationChargeKind.FirstNight,
        Tiers:
        [
            new CancellationTierDto(UntilDaysBefore: 2, ChargeKind: CancellationChargeKind.Percent, Percent: 50),
            new CancellationTierDto(UntilDaysBefore: 0, ChargeKind: CancellationChargeKind.FullStay)
        ]);

    public static CancellationPolicyDto Normalize(CancellationPolicyDto? policy)
    {
        var fallback = PropertyDefault();
        if (policy is null)
            return fallback;

        var tiers = (policy.Tiers ?? fallback.Tiers ?? [])
            .Select(tier => new CancellationTierDto(
                Math.Max(0, tier.UntilDaysBefore),
                Math.Max(0, tier.UntilHoursBefore),
                CancellationChargeKind.IsKnown(tier.ChargeKind) ? tier.ChargeKind : CancellationChargeKind.Percent,
                ClampPercent(tier.Percent),
                Math.Max(0, tier.Nights)))
            .OrderByDescending(tier => tier.UntilDaysBefore)
            .ThenByDescending(tier => tier.UntilHoursBefore)
            .ToList();

        return new CancellationPolicyDto(
            Math.Max(0, policy.FreeCancelDays),
            Math.Max(0, policy.FreeCancelHours),
            policy.NonRefundable,
            CancellationChargeKind.IsKnown(policy.NoShowChargeKind) ? policy.NoShowChargeKind : fallback.NoShowChargeKind,
            ClampPercent(policy.NoShowPercent <= 0 && string.Equals(policy.NoShowChargeKind, CancellationChargeKind.Percent, StringComparison.OrdinalIgnoreCase) ? 100 : policy.NoShowPercent),
            Math.Max(0, policy.NoShowNights),
            policy.LateArrivalGraceDays < 0 ? fallback.LateArrivalGraceDays : policy.LateArrivalGraceDays,
            CancellationChargeKind.IsKnown(policy.LateArrivalChargeKind) ? policy.LateArrivalChargeKind : fallback.LateArrivalChargeKind,
            tiers);
    }

    public static PolicyPreviewDto Evaluate(
        CancellationPolicyDto? policy,
        string eventName,
        DateOnly arrival,
        DateTime utcNow,
        string? timeZoneId,
        decimal stayAmount,
        int nights,
        string? policySource = null)
    {
        var rules = Normalize(policy);
        var zone = HotelTime.Zone(timeZoneId);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), zone);
        var arrivalLocal = arrival.ToDateTime(TimeOnly.MinValue);
        var stay = Math.Max(0, stayAmount);
        var nightCount = Math.Max(1, nights);
        var firstNight = BillingSafeDivide(stay, nightCount);
        var lateEligible = IsLateArrivalEligible(rules, arrival, localNow);

        if (string.Equals(eventName, StayPolicyEvent.LateArrival, StringComparison.OrdinalIgnoreCase))
        {
            if (!lateEligible)
            {
                return Preview(eventName, "NotEligible", stay, stay, 0, CancellationChargeKind.FullStay,
                    "The guest is outside the late-arrival grace window.", false, rules, policySource);
            }

            var penalty = Charge(rules.LateArrivalChargeKind, 100, 1, stay, firstNight, nightCount);
            return Preview(eventName, "LateArrival", stay, penalty, Math.Max(0, stay - penalty),
                rules.LateArrivalChargeKind, "Late arrival: the first night is charged and the rest of the stay continues.",
                true, rules, policySource);
        }

        if (string.Equals(eventName, StayPolicyEvent.NoShow, StringComparison.OrdinalIgnoreCase))
        {
            if (lateEligible && localNow.Date > arrivalLocal.Date)
            {
                return Preview(eventName, "LateArrivalWindow", stay, 0, stay, CancellationChargeKind.None,
                    "The guest may still arrive inside the grace window. Mark late arrival instead of no-show.",
                    true, rules, policySource);
            }

            var kind = rules.NoShowChargeKind ?? CancellationChargeKind.FullStay;
            var penalty = Charge(kind, rules.NoShowPercent, rules.NoShowNights, stay, firstNight, nightCount);
            return Preview(eventName, "NoShow", stay, penalty, Math.Max(0, stay - penalty), kind,
                "No-show charge from the snapshotted rate guideline.", false, rules, policySource);
        }

        if (rules.NonRefundable)
        {
            return Preview(eventName, "NonRefundable", stay, stay, 0, CancellationChargeKind.FullStay,
                "This rate is non-refundable.", lateEligible, rules, policySource);
        }

        var freeUntil = arrivalLocal.AddDays(-rules.FreeCancelDays).AddHours(-rules.FreeCancelHours);
        if (localNow < freeUntil)
        {
            return Preview(eventName, "FreeCancel", stay, 0, stay, CancellationChargeKind.None,
                "Cancelled inside the free-cancellation window.", lateEligible, rules, policySource);
        }

        foreach (var tier in rules.Tiers ?? [])
        {
            var tierUntil = arrivalLocal.AddDays(-tier.UntilDaysBefore).AddHours(-tier.UntilHoursBefore);
            if (localNow < tierUntil || (tier.UntilDaysBefore == 0 && tier.UntilHoursBefore == 0 && localNow < arrivalLocal.AddDays(1)))
            {
                var penalty = Charge(tier.ChargeKind, tier.Percent, tier.Nights, stay, firstNight, nightCount);
                return Preview(eventName, "Tier", stay, penalty, Math.Max(0, stay - penalty), tier.ChargeKind,
                    "Cancelled inside a charged window.", lateEligible, rules, policySource);
            }
        }

        return Preview(eventName, "AfterArrival", stay, stay, 0, CancellationChargeKind.FullStay,
            "Cancelled on or after arrival.", lateEligible, rules, policySource);
    }

    public static bool IsLateArrivalEligible(CancellationPolicyDto policy, DateOnly arrival, DateTime localNow)
    {
        var grace = Math.Max(0, policy.LateArrivalGraceDays);
        var lastDay = arrival.AddDays(grace);
        var today = DateOnly.FromDateTime(localNow);
        return today > arrival && today <= lastDay;
    }

    public static decimal Charge(string? kind, decimal percent, int chargedNights, decimal stay, decimal firstNight, int nights)
    {
        if (string.Equals(kind, CancellationChargeKind.None, StringComparison.OrdinalIgnoreCase))
            return 0;
        if (string.Equals(kind, CancellationChargeKind.FirstNight, StringComparison.OrdinalIgnoreCase))
            return Round(firstNight);
        if (string.Equals(kind, CancellationChargeKind.Nights, StringComparison.OrdinalIgnoreCase))
        {
            var take = Math.Clamp(chargedNights <= 0 ? 1 : chargedNights, 1, Math.Max(1, nights));
            return Round(firstNight * take);
        }

        if (string.Equals(kind, CancellationChargeKind.Percent, StringComparison.OrdinalIgnoreCase))
            return Round(stay * ClampPercent(percent) / 100m);
        return Round(stay);
    }

    private static PolicyPreviewDto Preview(
        string eventName,
        string outcome,
        decimal stay,
        decimal penalty,
        decimal refund,
        string? kind,
        string summary,
        bool lateEligible,
        CancellationPolicyDto policy,
        string? source)
        => new(eventName, outcome, stay, penalty, refund, kind, summary, lateEligible, policy, source);

    private static decimal BillingSafeDivide(decimal stay, int nights)
        => nights <= 0 ? stay : stay / nights;

    private static decimal ClampPercent(decimal percent)
        => percent < 0 ? 0 : percent > 100 ? 100 : percent;

    private static decimal Round(decimal value)
        => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}
