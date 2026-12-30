using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// OTA commission is one payable per reservation or group. A cancelled or no-show room
/// reduces the base to the policy outcome. Payment-detail exchange stays locked off.
/// </summary>
public sealed class ChannelCommissionService
{
    public const string Collection = "billing_commissions";

    private readonly IKeyValueStore _store;
    private readonly ILedgerRepository _ledger;
    private readonly IFinancialPostingService _posting;
    private readonly IAccountChart _charts;
    private readonly IBillingClock _clock;

    public ChannelCommissionService(
        IKeyValueStore store,
        ILedgerRepository ledger,
        IFinancialPostingService posting,
        IAccountChart charts,
        IBillingClock clock)
    {
        _store = store;
        _ledger = ledger;
        _posting = posting;
        _charts = charts;
        _clock = clock;
    }

    public async Task RefreshForBookingAsync(string bookingId, BookingStorageModel booking)
    {
        var key = GroupKeys.For(booking);
        if (key is null || string.IsNullOrWhiteSpace(booking.Source) || IsDeskSource(booking.Source))
            return;
        await RefreshAsync(key, booking.Source, booking.ExternalReference ?? booking.GroupCode);
    }

    public async Task<ChannelCommissionDto?> GetAsync(string groupKey)
    {
        var stored = await FindAsync(groupKey);
        return stored is null ? null : ToDto(stored.Value.Id, stored.Value.Row);
    }

    public async Task<ChannelCommissionDto> RefreshAsync(string groupKey, string? channel, string? externalReference)
    {
        var members = await MembersAsync(groupKey);
        var remaining = members.Sum(Chargeable);
        var original = members.Sum(OriginalStay);
        var terms = await TermsAsync(channel ?? members.FirstOrDefault().Booking?.Source);
        var commission = original <= 0
            ? 0
            : BillingMoney.Round(remaining / original * CommissionOn(original, terms), "EUR");
        if (remaining <= 0)
            commission = 0;

        var existing = await FindAsync(groupKey);
        var row = existing?.Row ?? new ChannelCommissionStorage { GroupKey = groupKey };
        var previous = row.CommissionAmount;
        row.Channel = channel ?? row.Channel;
        row.ExternalReference = externalReference ?? row.ExternalReference;
        row.BaseAmount = original;
        row.RemainingBase = remaining;
        row.Percent = terms.Percent;
        row.FixedFee = terms.FixedFee;
        row.CommissionAmount = commission;
        row.Status = "Payable";
        row.UpdatedUtc = _clock.UtcNow;

        string id;
        if (existing is null)
            id = await _store.CreateAsync(Collection, groupKey, row);
        else
        {
            id = existing.Value.Id;
            await _store.UpdateAsync(Collection, id, row);
        }

        await PostDeltaAsync(id, row, previous, commission);
        return ToDto(id, row);
    }

    public static decimal Prorate(decimal originalCommission, decimal originalBase, decimal remainingBase)
    {
        if (originalBase <= 0 || remainingBase <= 0)
            return 0;
        return BillingMoney.Round(originalCommission * remainingBase / originalBase, "EUR");
    }

    private async Task PostDeltaAsync(string id, ChannelCommissionStorage row, decimal previous, decimal next)
    {
        var delta = next - previous;
        if (delta == 0)
            return;

        var chart = await _charts.CurrentAsync();
        var amount = Math.Abs(delta);
        if (delta > 0)
        {
            await _posting.PostBalancedAsync(
                _clock.UtcNow,
                "channel_commission",
                "Channel commission " + (row.Channel ?? ""),
                amount,
                chart.OperatingExpense,
                "expense",
                HotelAccounts.ChannelPayable,
                "liability",
                sourceType: "channel-commission",
                sourceId: id + "-" + next.ToString("0.00"),
                payerName: row.Channel);
        }
        else
        {
            await _posting.PostBalancedAsync(
                _clock.UtcNow,
                "channel_commission_reversal",
                "Channel commission reduction " + (row.Channel ?? ""),
                amount,
                HotelAccounts.ChannelPayable,
                "liability",
                chart.OperatingExpense,
                "expense",
                sourceType: "channel-commission",
                sourceId: id + "-rev-" + next.ToString("0.00"),
                payerName: row.Channel);
        }

        _ = _ledger;
    }

    private async Task<(decimal Percent, decimal FixedFee)> TermsAsync(string? channel)
    {
        if (string.IsNullOrWhiteSpace(channel))
            return (0, 0);
        foreach (var id in (await _store.GetIndexAsync("tariff_channel_commissions")).Values.Distinct(StringComparer.Ordinal))
        {
            var row = await _store.GetAsync<TariffChannelCommissionStorageModel>("tariff_channel_commissions", id);
            if (row is null)
                continue;
            if (string.Equals(row.ChannelKey, channel, StringComparison.OrdinalIgnoreCase)
                || string.Equals(row.DisplayName, channel, StringComparison.OrdinalIgnoreCase))
                return (row.GrossCommissionPercent, Convert.ToDecimal(row.FixedFeePerStay));
        }

        return channel.Contains("booking", StringComparison.OrdinalIgnoreCase) ? (15, 0)
            : channel.Contains("expedia", StringComparison.OrdinalIgnoreCase) ? (18, 0)
            : channel.Contains("airbnb", StringComparison.OrdinalIgnoreCase) ? (15, 0)
            : (0, 0);
    }

    private static decimal CommissionOn(decimal stay, (decimal Percent, decimal FixedFee) terms)
        => BillingMoney.Round(stay * terms.Percent / 100m + terms.FixedFee, "EUR");

    private static decimal OriginalStay(Member member)
        => Convert.ToDecimal(member.Booking.OriginalStayAmount ?? member.Booking.TariffTotalPrice ?? 0);

    private static decimal Chargeable(Member member)
    {
        if (member.Booking.PolicyPenaltyAmount is not null)
            return member.Booking.PolicyPenaltyAmount.Value;
        if (BookingService.Closed(member.Booking.Status) && member.Booking.PolicyPenaltyAmount is null)
            return Convert.ToDecimal(member.Booking.TariffTotalPrice ?? 0);
        return Convert.ToDecimal(member.Booking.TariffTotalPrice ?? 0);
    }

    private async Task<List<Member>> MembersAsync(string groupKey)
    {
        var rows = new List<Member>();
        foreach (var id in (await _store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal))
        {
            var booking = await _store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null)
                continue;
            if (!GroupKeys.Matches(booking, groupKey) && !ChannelMatch(booking, groupKey))
                continue;

            rows.Add(new Member(id, booking, 0));
        }

        return rows;
    }

    private static bool ChannelMatch(BookingStorageModel booking, string groupKey)
    {
        if (!groupKey.StartsWith("o:", StringComparison.OrdinalIgnoreCase))
            return false;
        var rest = groupKey[2..];
        return string.Equals((booking.Source ?? "") + ":" + (booking.ExternalReference ?? ""), rest, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<(string Id, ChannelCommissionStorage Row)?> FindAsync(string groupKey)
    {
        foreach (var (name, id) in await _store.GetIndexAsync(Collection))
        {
            var row = await _store.GetAsync<ChannelCommissionStorage>(Collection, id);
            if (row is not null && string.Equals(row.GroupKey, groupKey, StringComparison.OrdinalIgnoreCase))
                return (id, row);
            _ = name;
        }

        return null;
    }

    private static bool IsDeskSource(string source)
        => source is "desk" or "phone" or "email" or "homepage";

    private static ChannelCommissionDto ToDto(string id, ChannelCommissionStorage row) => new(
        id, row.GroupKey, row.Channel, row.ExternalReference, row.BaseAmount, row.RemainingBase,
        row.Percent, row.FixedFee, row.CommissionAmount, row.Status);

    private readonly record struct Member(string Id, BookingStorageModel Booking, decimal Relieved);
}
