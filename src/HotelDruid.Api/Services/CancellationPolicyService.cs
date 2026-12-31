using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>Snapshots rate guidelines onto bookings and applies cancel, no-show, and late-arrival outcomes.</summary>
public sealed class CancellationPolicyService
{
    public const string OverrideCollection = "billing_policy_overrides";

    private readonly IKeyValueStore _store;
    private readonly ISystemConfigurationStore _configStore;
    private readonly ILedgerRepository _ledger;
    private readonly IFinancialPostingService _posting;
    private readonly IAccountChart _charts;
    private readonly BillingService _billing;
    private readonly ChannelCommissionService _commissions;
    private readonly IBillingClock _clock;

    public CancellationPolicyService(
        IKeyValueStore store,
        ISystemConfigurationStore configStore,
        ILedgerRepository ledger,
        IFinancialPostingService posting,
        IAccountChart charts,
        BillingService billing,
        ChannelCommissionService commissions,
        IBillingClock clock)
    {
        _store = store;
        _configStore = configStore;
        _ledger = ledger;
        _posting = posting;
        _charts = charts;
        _billing = billing;
        _commissions = commissions;
        _clock = clock;
    }

    public async Task SnapshotAsync(BookingStorageModel booking, CancellationPolicyDto? channelPolicy = null)
    {
        booking.OriginalStayAmount ??= booking.TariffTotalPrice;
        if (booking.CancellationPolicy is not null)
            return;

        if (channelPolicy is not null)
        {
            booking.CancellationPolicy = CancellationPolicyEvaluator.Normalize(channelPolicy);
            booking.CancellationPolicySource = "channel";
            return;
        }

        if (!string.IsNullOrWhiteSpace(booking.TariffId))
        {
            var tariff = await _store.GetAsync<TariffStorageModel>("tariffs", booking.TariffId);
            if (tariff?.CancellationPolicy is not null)
            {
                booking.CancellationPolicy = CancellationPolicyEvaluator.Normalize(tariff.CancellationPolicy);
                booking.CancellationPolicySource = "tariff";
                return;
            }
        }

        booking.CancellationPolicy = CancellationPolicyEvaluator.PropertyDefault();
        booking.CancellationPolicySource = "tariff-default";
        booking.OriginalStayAmount ??= booking.TariffTotalPrice;
    }

    public async Task<PolicyPreviewDto> PreviewAsync(string bookingId, int year, string eventName)
    {
        var booking = await LoadAsync(bookingId, year);
        await SnapshotAsync(booking);
        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var stay = Convert.ToDecimal(booking.TariffTotalPrice ?? 0);
        var nights = Nights(booking);
        return CancellationPolicyEvaluator.Evaluate(
            booking.CancellationPolicy,
            eventName,
            booking.ArrivalDate ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(_clock.UtcNow, HotelTime.Zone(config.TimeZoneId))),
            _clock.UtcNow,
            config.TimeZoneId,
            stay,
            nights,
            booking.CancellationPolicySource);
    }

    public async Task<PolicyPreviewDto> ApplyAsync(string bookingId, int year, PolicyApplyRequest request, string? actor, bool administrator)
    {
        return await _billing.RunUnitAsync("hotel", () => ApplyLockedAsync(bookingId, year, request, actor, administrator));
    }

    private async Task<PolicyPreviewDto> ApplyLockedAsync(string bookingId, int year, PolicyApplyRequest request, string? actor, bool administrator)
    {
        var eventName = string.IsNullOrWhiteSpace(request.Event) ? StayPolicyEvent.Cancel : request.Event.Trim();
        var preview = await PreviewAsync(bookingId, year, eventName);
        var booking = await LoadAsync(bookingId, year);
        if (string.Equals(booking.PolicyOutcome, eventName, StringComparison.OrdinalIgnoreCase) && booking.PolicyPenaltyAmount is not null)
            return preview with { PenaltyAmount = booking.PolicyPenaltyAmount.Value, RefundAmount = Math.Max(0, preview.StayAmount - booking.PolicyPenaltyAmount.Value) };
        var penalty = preview.PenaltyAmount;
        if (request.OverrideAmount is not null)
        {
            if (!administrator)
                throw new BillingException("Only an administrator can override a policy penalty.", 403);
            if (string.IsNullOrWhiteSpace(request.OverrideReason))
                throw new BillingException("An override needs a reason.");
            penalty = Math.Max(0, request.OverrideAmount.Value);
            booking.PolicyOverrideAmount = penalty;
            booking.PolicyOverrideReason = request.OverrideReason.Trim();
            booking.PolicyOverrideBy = actor;
            await _store.CreateAsync(OverrideCollection, bookingId + "-" + Guid.NewGuid().ToString("N"), new PolicyOverrideStorage
            {
                BookingId = bookingId,
                Year = year,
                Event = eventName,
                Computed = preview.PenaltyAmount,
                OverrideAmount = penalty,
                Reason = request.OverrideReason.Trim(),
                Actor = actor,
                AtUtc = _clock.UtcNow
            });
        }

        if (string.Equals(eventName, StayPolicyEvent.LateArrival, StringComparison.OrdinalIgnoreCase))
        {
            if (!preview.LateArrivalEligible)
                throw new BillingException("This stay is outside the late-arrival grace window.");
            booking.Status = "LateArrival";
            booking.PolicyOutcome = StayPolicyEvent.LateArrival;
            booking.PolicyPenaltyAmount = penalty;
            if (!string.IsNullOrWhiteSpace(request.Notes))
                booking.Notes = request.Notes;
            await _store.UpdateAsync("bookings", bookingId, booking);
            await _commissions.RefreshForBookingAsync(bookingId, booking);
            return preview with { PenaltyAmount = penalty, RefundAmount = Math.Max(0, preview.StayAmount - penalty) };
        }

        var invoiced = await HasIssuedInvoiceAsync(bookingId, booking.Year);
        await AdjustStayChargeAsync(bookingId, booking, penalty, eventName);
        await AdjustCityTaxAsync(bookingId, booking, eventName);
        booking.PolicyOutcome = eventName;
        booking.PolicyPenaltyAmount = penalty;
        await _store.UpdateAsync("bookings", bookingId, booking);
        await _billing.EnsurePolicyChargesAsync(bookingId, booking.Year);
        if (invoiced)
            await _billing.CreditPolicyReliefAsync(bookingId, booking.Year, actor);
        await _commissions.RefreshForBookingAsync(bookingId, booking);
        return preview with { PenaltyAmount = penalty, RefundAmount = Math.Max(0, preview.StayAmount - penalty) };
    }

    private async Task AdjustStayChargeAsync(string bookingId, BookingStorageModel booking, decimal penalty, string eventName)
    {
        var stay = Convert.ToDecimal(booking.TariffTotalPrice ?? 0);
        var relieve = Math.Max(0, stay - penalty);
        if (relieve <= 0)
            return;

        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var chart = await _charts.CurrentAsync();
        var tax = TaxPolicy.From(config.Settings);
        var receivable = await ReceivableForBookingAsync(bookingId, booking.Year, chart);
        await _posting.RelieveGuestChargeAsync(
            _clock.UtcNow,
            "booking_policy_adjustment",
            eventName + " adjustment",
            relieve,
            tax.Stay,
            tax.Inclusive,
            receivable.Account,
            "asset",
            chart.RoomRevenue,
            "revenue",
            chart.OutputTax,
            bookingId: bookingId,
            sourceType: "booking-policy",
            sourceId: bookingId + "-" + eventName,
            debtorId: receivable.DebtorId);
        booking.TariffTotalPrice = Convert.ToDouble(penalty);
    }

    private async Task CreditIfInvoicedAsync(string bookingId, BookingStorageModel booking, decimal stay, decimal penalty, string? actor)
    {
        var issued = (await _billing.ListDocumentsAsync(bookingId, booking.Year))
            .Where(row => string.Equals(row.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(row.State))
            .OrderByDescending(row => row.IssuedUtc)
            .FirstOrDefault();
        if (issued?.Id is null)
            return;

        var credit = Math.Max(0, stay - penalty) + booking.PolicyCityTaxCredit;
        if (credit <= 0)
            return;

        var stayCredit = Math.Max(0, stay - penalty);
        var full = stayCredit + booking.PolicyCityTaxCredit + 0.009m >= issued.GrossTotal;
        var draft = await _billing.CreateCreditNoteAsync(issued.Id, new BillingCreditRequest(
            Full: full,
            Amount: stayCredit,
            Reason: booking.PolicyOutcome,
            CityTaxAmount: booking.PolicyCityTaxCredit));
        await _billing.IssueAsync(draft.Id!, new BillingIssueRequest(draft.Id, actor));
    }

    private async Task<bool> HasIssuedInvoiceAsync(string bookingId, int year)
        => (await _billing.ListDocumentsAsync(bookingId, year)).Any(row =>
            string.Equals(row.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            && BillingDocumentState.IsIssuedFamily(row.State));

    private async Task AdjustCityTaxAsync(string bookingId, BookingStorageModel booking, string eventName)
    {
        if (string.Equals(eventName, StayPolicyEvent.LateArrival, StringComparison.OrdinalIgnoreCase))
            return;

        var lines = await _ledger.GetEntriesForBookingAsync(bookingId, DateTime.MinValue, DateTime.MaxValue);
        var chart = await _charts.CurrentAsync();
        var posted = lines.Where(line => string.Equals(line.AccountCode, chart.CityTax, StringComparison.OrdinalIgnoreCase))
            .Sum(line => line.Credit - line.Debit);
        if (posted <= 0)
            return;

        var config = await _configStore.GetAsync() ?? new SystemConfiguration();
        var receivable = await ReceivableForBookingAsync(bookingId, booking.Year, chart);
        await _posting.PostBalancedAsync(
            _clock.UtcNow,
            "booking_city_tax_credit",
            eventName + " city tax",
            posted,
            chart.CityTax,
            "liability",
            receivable.Account,
            "asset",
            bookingId: bookingId,
            sourceType: "booking-policy-city-tax",
            sourceId: bookingId + "-" + eventName,
            debtorId: receivable.DebtorId);
        booking.PolicyCityTaxCredit = posted;
        _ = config;
    }

    private async Task<(string Account, string? DebtorId)> ReceivableForBookingAsync(string bookingId, int year, AccountChart chart)
    {
        var issued = (await _billing.ListDocumentsAsync(bookingId, year))
            .Where(row => string.Equals(row.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && BillingDocumentState.IsIssuedFamily(row.State)
                && !string.Equals(row.State, BillingDocumentState.Credited, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(row => row.IssuedUtc)
            .FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(issued?.DebtorId))
            return (chart.AccountsReceivable, issued.DebtorId);
        return (chart.GuestLedger, null);
    }

    private async Task<BookingStorageModel> LoadAsync(string bookingId, int year)
    {
        var booking = await _store.GetAsync<BookingStorageModel>("bookings", bookingId);
        if (booking is null || booking.Year != year)
            throw new BillingException("Booking not found.", 404);
        return booking;
    }

    private static int Nights(BookingStorageModel booking)
    {
        if (booking.ArrivalDate is null || booking.DepartureDate is null)
            return 1;
        return Math.Max(1, booking.DepartureDate.Value.DayNumber - booking.ArrivalDate.Value.DayNumber);
    }
}

public sealed class PolicyOverrideStorage
{
    public string? BookingId { get; set; }
    public int Year { get; set; }
    public string? Event { get; set; }
    public decimal Computed { get; set; }
    public decimal OverrideAmount { get; set; }
    public string? Reason { get; set; }
    public string? Actor { get; set; }
    public DateTime AtUtc { get; set; }
}
