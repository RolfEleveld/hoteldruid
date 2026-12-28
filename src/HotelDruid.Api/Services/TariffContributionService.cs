using HotelDruid.Api.Models;
using HotelDruid.Channels;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public sealed class TariffContributionService : ITariffContributionService
{
    private readonly IKeyValueStore _store;
    private readonly ISystemConfigurationStore _config;
    private readonly ILedgerRepository _ledger;

    public TariffContributionService(
        IKeyValueStore store,
        ISystemConfigurationStore config,
        ILedgerRepository ledger)
    {
        _store = store;
        _config = config;
        _ledger = ledger;
    }

    public async Task<List<TariffCostProfileDto>> ListProfilesAsync()
    {
        var rows = await LoadIndexedAsync<TariffCostProfileStorageModel>(TariffCostCollections.Profiles);
        return rows.Select(r => ToProfileDto(r.Id, r.Doc)).OrderBy(r => r.Name).ToList();
    }

    public async Task<TariffCostProfileDto> SaveProfileAsync(TariffCostProfileDto dto)
    {
        ValidateProfile(dto);
        var storage = FromProfileDto(dto);
        storage.UpdatedAt = DateTime.UtcNow;
        if (string.IsNullOrWhiteSpace(dto.Id))
        {
            storage.CreatedAt = DateTime.UtcNow;
            var id = await _store.CreateAsync(TariffCostCollections.Profiles, Guid.NewGuid().ToString("N"), storage);
            return ToProfileDto(id, storage);
        }

        if (!await _store.ExistsAsync(TariffCostCollections.Profiles, dto.Id))
            throw new KeyNotFoundException("Cost profile not found");
        var existing = await _store.GetAsync<TariffCostProfileStorageModel>(TariffCostCollections.Profiles, dto.Id);
        storage.CreatedAt = existing?.CreatedAt ?? DateTime.UtcNow;
        await _store.UpdateAsync(TariffCostCollections.Profiles, dto.Id, storage);
        return ToProfileDto(dto.Id, storage);
    }

    public async Task<bool> DeleteProfileAsync(string id)
    {
        if (!await _store.ExistsAsync(TariffCostCollections.Profiles, id))
            return false;
        await _store.DeleteAsync(TariffCostCollections.Profiles, id);
        return true;
    }

    public async Task<TariffCostProfileSuggestionDto> SuggestDefaultsAsync()
    {
        var report = await PerformanceReportBuilder.BuildAsync(_store, _ledger);
        var today = await TodayAsync();
        var priorYear = today.Year - 1;
        var year = report.Years.LastOrDefault(y => y.Year == priorYear) ?? report.Years.LastOrDefault();
        var occupancy = year?.Occupancy ?? report.Occupancy;
        var expenses = year?.OperatingExpense ?? report.OperatingExpense;
        var occupied = year?.OccupiedNights ?? report.OccupiedNights;
        var target = occupancy <= 0 ? 70m : StayTax.Round(Math.Clamp(occupancy * 100m, 1m, 100m));
        var variable = occupied <= 0 ? 0m : StayTax.Round(expenses / Math.Max(occupied, 1) * 0.15m);
        return new TariffCostProfileSuggestionDto(
            target,
            StayTax.Round(expenses),
            variable,
            StayTax.Round(occupancy * 100m),
            StayTax.Round(expenses),
            year?.Year ?? priorYear);
    }

    public async Task<List<TariffCostOverrideDto>> ListOverridesAsync(string? tariffId)
    {
        var rows = await LoadIndexedAsync<TariffCostOverrideStorageModel>(TariffCostCollections.Overrides);
        return rows
            .Where(r => tariffId is null || string.Equals(r.Doc.TariffId, tariffId, StringComparison.OrdinalIgnoreCase))
            .Select(r => ToOverrideDto(r.Id, r.Doc))
            .ToList();
    }

    public async Task<TariffCostOverrideDto> SaveOverrideAsync(TariffCostOverrideDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.TariffId))
            throw new ArgumentException("TariffId is required");
        if (!await _store.ExistsAsync("tariffs", dto.TariffId))
            throw new ArgumentException("Tariff not found");

        var existingForTariff = (await ListOverridesAsync(dto.TariffId)).FirstOrDefault();
        var id = dto.Id ?? existingForTariff?.Id;
        var storage = new TariffCostOverrideStorageModel
        {
            TariffId = dto.TariffId,
            IncludedBreakfastPerGuestNight = dto.IncludedBreakfastPerGuestNight,
            IncludedMealsPerGuestNight = dto.IncludedMealsPerGuestNight,
            ExtraVariableCostPerNight = dto.ExtraVariableCostPerNight,
            ExtraVariableCostPerStay = dto.ExtraVariableCostPerStay,
            DefaultChannel = string.IsNullOrWhiteSpace(dto.DefaultChannel) ? "Direct" : dto.DefaultChannel.Trim(),
            UpdatedAt = DateTime.UtcNow
        };

        if (string.IsNullOrWhiteSpace(id))
        {
            storage.CreatedAt = DateTime.UtcNow;
            var created = await _store.CreateAsync(TariffCostCollections.Overrides, Guid.NewGuid().ToString("N"), storage);
            return ToOverrideDto(created, storage);
        }

        if (!await _store.ExistsAsync(TariffCostCollections.Overrides, id))
            throw new KeyNotFoundException("Cost override not found");
        var existing = await _store.GetAsync<TariffCostOverrideStorageModel>(TariffCostCollections.Overrides, id);
        storage.CreatedAt = existing?.CreatedAt ?? DateTime.UtcNow;
        await _store.UpdateAsync(TariffCostCollections.Overrides, id, storage);
        return ToOverrideDto(id, storage);
    }

    public async Task<bool> DeleteOverrideAsync(string id)
    {
        if (!await _store.ExistsAsync(TariffCostCollections.Overrides, id))
            return false;
        await _store.DeleteAsync(TariffCostCollections.Overrides, id);
        return true;
    }

    public async Task DeleteOverridesForTariffAsync(string tariffId)
    {
        foreach (var row in await ListOverridesAsync(tariffId))
        {
            if (row.Id is not null)
                await _store.DeleteAsync(TariffCostCollections.Overrides, row.Id);
        }
    }

    public async Task<List<TariffChannelCommissionDto>> ListCommissionsAsync()
    {
        await EnsureDefaultCommissionsAsync();
        var rows = await LoadIndexedAsync<TariffChannelCommissionStorageModel>(TariffCostCollections.ChannelCommissions);
        return rows.Select(r => ToCommissionDto(r.Id, r.Doc)).OrderBy(r => r.ChannelKey).ToList();
    }

    public async Task<TariffChannelCommissionDto> SaveCommissionAsync(TariffChannelCommissionDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.ChannelKey))
            throw new ArgumentException("ChannelKey is required");
        var storage = new TariffChannelCommissionStorageModel
        {
            ChannelKey = dto.ChannelKey.Trim(),
            DisplayName = string.IsNullOrWhiteSpace(dto.DisplayName) ? dto.ChannelKey.Trim() : dto.DisplayName.Trim(),
            GrossCommissionPercent = dto.GrossCommissionPercent,
            NetCommissionPercent = dto.NetCommissionPercent,
            FixedFeePerStay = dto.FixedFeePerStay,
            UpdatedAt = DateTime.UtcNow
        };

        if (string.IsNullOrWhiteSpace(dto.Id))
        {
            storage.CreatedAt = DateTime.UtcNow;
            var id = await _store.CreateAsync(TariffCostCollections.ChannelCommissions, storage.ChannelKey, storage);
            return ToCommissionDto(id, storage);
        }

        if (!await _store.ExistsAsync(TariffCostCollections.ChannelCommissions, dto.Id))
            throw new KeyNotFoundException("Channel commission not found");
        var existing = await _store.GetAsync<TariffChannelCommissionStorageModel>(TariffCostCollections.ChannelCommissions, dto.Id);
        storage.CreatedAt = existing?.CreatedAt ?? DateTime.UtcNow;
        await _store.UpdateAsync(TariffCostCollections.ChannelCommissions, dto.Id, storage);
        return ToCommissionDto(dto.Id, storage);
    }

    public async Task<bool> DeleteCommissionAsync(string id)
    {
        if (!await _store.ExistsAsync(TariffCostCollections.ChannelCommissions, id))
            return false;
        await _store.DeleteAsync(TariffCostCollections.ChannelCommissions, id);
        return true;
    }

    public async Task<TariffContributionBreakdownDto> PreviewAsync(TariffContributionPreviewRequest request)
    {
        var ctx = await LoadContextAsync();
        var nights = Math.Max(1, request.Nights);
        var guests = Math.Max(1, request.GuestCount);
        var stayDate = request.StayDate ?? ctx.Today;
        TariffStorageModel? tariff = null;
        if (!string.IsNullOrWhiteSpace(request.TariffId))
            tariff = await _store.GetAsync<TariffStorageModel>("tariffs", request.TariffId);

        var quotedNight = request.QuotedRate ?? (decimal)(tariff?.PricePerNight ?? 0);
        if (tariff is not null && request.QuotedRate is null)
            quotedNight = EffectiveNightlyRate(tariff, ctx.Seasons.Where(s => s.Doc.TariffId == request.TariffId).Select(s => s.Doc), stayDate);

        var quotedStay = request.RateIsPerStay ? quotedNight : quotedNight * nights;
        if (!request.RateIsPerStay && tariff?.PricePerPerson is > 0)
            quotedStay += (decimal)tariff.PricePerPerson.Value * nights * Math.Max(0, guests - 1);

        var ov = request.TariffId is null ? null : ctx.Overrides.FirstOrDefault(o => string.Equals(o.Doc.TariffId, request.TariffId, StringComparison.OrdinalIgnoreCase))?.Doc;
        var channelKey = request.ChannelKey ?? ov?.DefaultChannel ?? "Direct";
        var profile = SelectProfile(ctx.Profiles.Select(p => (p.Id, p.Doc)).ToList(), stayDate, request.RoomId, ctx.RoomTypes);
        var available = AvailableRoomNights(ctx, profile, stayDate);
        var allocated = TariffContributionMath.AllocatedFixed(profile);
        var channel = FindCommission(ctx.Commissions, channelKey);
        decimal? bookerComm = null, bookerDisc = null;
        if (!string.IsNullOrWhiteSpace(request.BookerId))
        {
            var booker = await _store.GetAsync<ClientStorageModel>("clients", request.BookerId);
            bookerComm = booker?.CommissionPercent;
            bookerDisc = booker?.DiscountPercent;
        }

        var breakdown = TariffContributionMath.Compute(new TariffContributionInputs(
            quotedStay, nights, guests, ctx.Tax, profile, ov, channel, bookerComm, bookerDisc, available, allocated));

        var comparison = new List<TariffChannelComparisonDto>();
        foreach (var preset in ctx.Commissions.Select(c => c.Doc).OrderBy(c => c.ChannelKey))
        {
            var row = TariffContributionMath.Compute(new TariffContributionInputs(
                quotedStay, nights, guests, ctx.Tax, profile, ov, preset, null, null, available, allocated));
            comparison.Add(new TariffChannelComparisonDto(
                preset.ChannelKey,
                preset.DisplayName ?? preset.ChannelKey,
                row.NetRevenue,
                row.Commission,
                row.DbIPerStay,
                row.DbIIPerStay,
                row.ContributionMarginPercent,
                row.Advisory));
        }

        return breakdown with
        {
            CostProfileId = profile is null ? null : ctx.Profiles.FirstOrDefault(p => ReferenceEquals(p.Doc, profile) || p.Doc == profile)?.Id,
            ChannelKey = channelKey,
            ChannelComparison = comparison
        };
    }

    public async Task<TariffRelationshipDto> RelationshipAsync(string tariffId)
    {
        var all = await RelationshipsAsync();
        return all.FirstOrDefault(r => string.Equals(r.TariffId, tariffId, StringComparison.OrdinalIgnoreCase))
            ?? new TariffRelationshipDto(tariffId, false, false, "Direct", [], []);
    }

    public async Task<List<TariffRelationshipDto>> RelationshipsAsync()
    {
        var tariffs = await LoadIndexedAsync<TariffStorageModel>("tariffs");
        var bookings = await LoadIndexedAsync<BookingStorageModel>("bookings");
        var clients = await LoadIndexedAsync<ClientStorageModel>("clients");
        var offers = await LoadIndexedAsync<ChannelOffer>(ChannelLimits.OffersCollection);
        var sets = await LoadIndexedAsync<ChannelSet>(ChannelLimits.SetsCollection);
        var channels = await LoadIndexedAsync<ChannelRecord>(ChannelLimits.ChannelsCollection);
        var clientById = clients.ToDictionary(c => c.Id, c => c.Doc, StringComparer.OrdinalIgnoreCase);

        var result = new List<TariffRelationshipDto>();
        foreach (var tariff in tariffs)
        {
            var bookers = new Dictionary<string, TariffBookerLinkDto>(StringComparer.OrdinalIgnoreCase);
            foreach (var booking in bookings)
            {
                if (booking.Doc.DeletedAt.HasValue)
                    continue;
                if (!string.Equals(booking.Doc.TariffId, tariff.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                var bookerId = booking.Doc.BookerId;
                if (string.IsNullOrWhiteSpace(bookerId))
                    continue;
                if (!clientById.TryGetValue(bookerId, out var client))
                    continue;
                var name = ClientName(client, bookerId);
                bookers[bookerId] = new TariffBookerLinkDto(bookerId, name, client.CommissionPercent, client.DiscountPercent);
            }

            foreach (var client in clients)
            {
                if (client.Doc.CommissionPercent is null && client.Doc.DiscountPercent is null)
                    continue;
                if (bookers.ContainsKey(client.Id))
                    continue;
            }

            var channelLinks = new List<TariffChannelLinkDto>();
            var tariffOffers = offers.Where(o => string.Equals(o.Doc.TariffId, tariff.Id, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var offer in tariffOffers)
            {
                var owningSets = sets.Where(s => s.Doc.OfferIds.Contains(offer.Id, StringComparer.OrdinalIgnoreCase)).ToList();
                if (owningSets.Count == 0)
                {
                    channelLinks.Add(new TariffChannelLinkDto(offer.Doc.Id, offer.Doc.Name, offer.Id, offer.Doc.Name));
                    continue;
                }

                foreach (var set in owningSets)
                {
                    var channel = channels.FirstOrDefault(c => string.Equals(c.Id, set.Doc.ChannelId, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c.Doc.Id, set.Doc.ChannelId, StringComparison.OrdinalIgnoreCase));
                    var channelName = channel?.Doc.Name ?? set.Doc.ChannelId;
                    channelLinks.Add(new TariffChannelLinkDto(set.Doc.ChannelId, channelName, offer.Id, offer.Doc.Name));
                }
            }

            foreach (var booking in bookings)
            {
                if (booking.Doc.DeletedAt.HasValue)
                    continue;
                if (!string.Equals(booking.Doc.TariffId, tariff.Id, StringComparison.OrdinalIgnoreCase))
                    continue;
                var source = booking.Doc.Source;
                if (string.IsNullOrWhiteSpace(source))
                    continue;
                if (IsChannelSource(source) && channelLinks.All(c => !c.ChannelName.Contains(source, StringComparison.OrdinalIgnoreCase)))
                    channelLinks.Add(new TariffChannelLinkDto(source, source, null, null));
            }

            var isBooker = bookers.Count > 0;
            var isChannel = channelLinks.Count > 0;
            var kind = isBooker && isChannel ? "BookerAndChannel" : isBooker ? "Booker" : isChannel ? "Channel" : "Direct";
            result.Add(new TariffRelationshipDto(tariff.Id, isBooker, isChannel, kind, bookers.Values.ToList(), channelLinks));
        }

        return result;
    }

    public async Task<TariffCoverageDto> CoverageAsync(string tariffId)
    {
        var tariff = await _store.GetAsync<TariffStorageModel>("tariffs", tariffId)
            ?? throw new KeyNotFoundException("Tariff not found");
        var seasons = (await LoadIndexedAsync<TariffSeasonStorageModel>("tariff_seasons"))
            .Where(s => string.Equals(s.Doc.TariffId, tariffId, StringComparison.OrdinalIgnoreCase))
            .Select(s => s.Doc)
            .ToList();
        var today = await TodayAsync();
        var horizons = new[]
        {
            ("370-night", 370),
            ("18-month", MonthsToNights(today, 18)),
            ("24-month", MonthsToNights(today, 24))
        };
        var rows = horizons.Select(h => BuildHorizon(tariff, seasons, today, h.Item1, h.Item2)).ToList();
        return new TariffCoverageDto(tariffId, rows);
    }

    public async Task<TariffAnalyticsDto> AnalyticsAsync(string tariffId)
    {
        var tariff = await _store.GetAsync<TariffStorageModel>("tariffs", tariffId)
            ?? throw new KeyNotFoundException("Tariff not found");
        var ctx = await LoadContextAsync();
        var today = ctx.Today;
        var bookings = ctx.Bookings.Where(b =>
            !b.Doc.DeletedAt.HasValue
            && string.Equals(b.Doc.TariffId, tariffId, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(b.Doc.Status, "Maintenance", StringComparison.OrdinalIgnoreCase)).ToList();

        decimal pastNet = 0, pastDbI = 0, pastDbII = 0, futureNet = 0, futureDbI = 0, futureDbII = 0;
        foreach (var booking in bookings)
        {
            var stay = await StayContributionAsync(ctx, tariff, booking.Doc);
            var departure = booking.Doc.ActualDepartureDate ?? booking.Doc.DepartureDate ?? today;
            if (departure <= today)
            {
                pastNet += stay.NetRevenue;
                pastDbI += stay.DbIPerStay;
                pastDbII += stay.DbIIPerStay;
            }
            else
            {
                futureNet += stay.NetRevenue;
                futureDbI += stay.DbIPerStay;
                futureDbII += stay.DbIIPerStay;
            }
        }

        var months = new List<TariffMonthPointDto>();
        var startMonth = new DateOnly(today.Year, today.Month, 1);
        for (var i = 0; i < 24; i++)
        {
            var monthStart = startMonth.AddMonths(i);
            var monthEnd = monthStart.AddMonths(1);
            decimal bookedRev = 0, bookedI = 0, bookedII = 0;
            foreach (var booking in bookings)
            {
                var arrival = booking.Doc.ArrivalDate;
                if (arrival is null || arrival < monthStart || arrival >= monthEnd)
                    continue;
                var stay = await StayContributionAsync(ctx, tariff, booking.Doc);
                bookedRev += stay.NetRevenue;
                bookedI += stay.DbIPerStay;
                bookedII += stay.DbIIPerStay;
            }

            var planned = await PlannedMonthAsync(ctx, tariff, tariffId, monthStart, monthEnd);
            var priorStart = monthStart.AddYears(-1);
            var priorEnd = monthEnd.AddYears(-1);
            decimal priorRev = 0, priorI = 0, priorII = 0;
            foreach (var booking in bookings)
            {
                var arrival = booking.Doc.ArrivalDate;
                if (arrival is null || arrival < priorStart || arrival >= priorEnd)
                    continue;
                var stay = await StayContributionAsync(ctx, tariff, booking.Doc);
                priorRev += stay.NetRevenue;
                priorI += stay.DbIPerStay;
                priorII += stay.DbIIPerStay;
            }

            months.Add(new TariffMonthPointDto(
                monthStart.Year, monthStart.Month,
                bookedRev, bookedI, bookedII,
                planned.Revenue, planned.DbI, planned.DbII,
                priorRev, priorI, priorII));
        }

        var nextYearPlanRev = months.Take(12).Sum(m => m.PlannedRevenue);
        var nextYearPlanI = months.Take(12).Sum(m => m.PlannedDbI);
        var nextYearPlanII = months.Take(12).Sum(m => m.PlannedDbII);
        var priorYearRev = months.Take(12).Sum(m => m.PriorYearRevenue);
        var priorYearI = months.Take(12).Sum(m => m.PriorYearDbI);
        var priorYearII = months.Take(12).Sum(m => m.PriorYearDbII);
        var bookedNext = months.Take(12).Sum(m => m.BookedRevenue);
        var growthBaseRev = bookedNext > 0 ? bookedNext : nextYearPlanRev;
        var growthBaseI = months.Take(12).Sum(m => m.BookedDbI);
        if (growthBaseI == 0) growthBaseI = nextYearPlanI;
        var growthBaseII = months.Take(12).Sum(m => m.BookedDbII);
        if (growthBaseII == 0) growthBaseII = nextYearPlanII;

        var preview = await PreviewAsync(new TariffContributionPreviewRequest(tariffId, (decimal)tariff.PricePerNight, 1, 1, today));
        return new TariffAnalyticsDto(
            tariffId,
            new TariffSumContributionDto(
                pastNet, pastDbI, pastDbII,
                futureNet, futureDbI, futureDbII,
                pastNet + futureNet, pastDbI + futureDbI, pastDbII + futureDbII),
            months,
            TariffContributionMath.GrowthPercent(growthBaseRev, priorYearRev),
            TariffContributionMath.GrowthPercent(growthBaseI, priorYearI),
            TariffContributionMath.GrowthPercent(growthBaseII, priorYearII),
            preview,
            await CoverageAsync(tariffId),
            await RelationshipAsync(tariffId));
    }

    public async Task<List<TariffOverviewRowDto>> OverviewAsync(bool includeFinancials)
    {
        var tariffs = await LoadIndexedAsync<TariffStorageModel>("tariffs");
        var relationships = await RelationshipsAsync();
        var rows = new List<TariffOverviewRowDto>();
        foreach (var tariff in tariffs.OrderByDescending(t => t.Doc.Priority).ThenBy(t => t.Doc.Name, StringComparer.OrdinalIgnoreCase))
        {
            var rel = relationships.FirstOrDefault(r => r.TariffId == tariff.Id)
                ?? new TariffRelationshipDto(tariff.Id, false, false, "Direct", [], []);
            var coverage = await CoverageAsync(tariff.Id);
            string? advisory = null;
            decimal? sumI = null, sumII = null, sumNet = null;
            if (includeFinancials)
            {
                var analytics = await AnalyticsAsync(tariff.Id);
                advisory = analytics.Preview?.Advisory;
                sumI = analytics.SumContribution.TotalDbI;
                sumII = analytics.SumContribution.TotalDbII;
                sumNet = analytics.SumContribution.TotalNetRevenue;
            }

            rows.Add(new TariffOverviewRowDto(
                tariff.Id,
                tariff.Doc.Name ?? "",
                (decimal)tariff.Doc.PricePerNight,
                tariff.Doc.IsActive,
                rel,
                coverage,
                advisory,
                sumI,
                sumII,
                sumNet));
        }

        return rows;
    }

    public async Task<TariffRollForwardResultDto> RollForwardAsync(string tariffId, TariffRollForwardRequest request, bool allowCostCopy)
    {
        var tariff = await _store.GetAsync<TariffStorageModel>("tariffs", tariffId)
            ?? throw new KeyNotFoundException("Tariff not found");
        var years = request.Years;
        var dayOffset = request.DayOffset;
        if (years == 0 && dayOffset == 0)
            years = 1;

        if (request.PercentAdjustment is not null || request.AmountAdjustment is not null)
        {
            tariff.PricePerNight = (double)TariffContributionMath.ApplyRateAdjustment((decimal)tariff.PricePerNight, request.PercentAdjustment, request.AmountAdjustment);
            if (tariff.PricePerPerson is not null)
                tariff.PricePerPerson = (double)TariffContributionMath.ApplyRateAdjustment((decimal)tariff.PricePerPerson.Value, request.PercentAdjustment, request.AmountAdjustment);
            await _store.UpdateAsync("tariffs", tariffId, tariff);
        }

        var seasons = (await LoadIndexedAsync<TariffSeasonStorageModel>("tariff_seasons"))
            .Where(s => string.Equals(s.Doc.TariffId, tariffId, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var added = new List<string>();
        foreach (var season in seasons.Where(s => string.Equals(s.Doc.AdjustmentType, "FixedOverride", StringComparison.OrdinalIgnoreCase)))
        {
            var start = TariffContributionMath.ShiftDate(season.Doc.StartDate, years, dayOffset);
            var end = TariffContributionMath.ShiftDate(season.Doc.EndDate, years, dayOffset);
            foreach (var existing in seasons)
            {
                if (TariffContributionMath.SeasonsOverlap(start, end, existing.Doc.StartDate, existing.Doc.EndDate))
                {
                    throw new InvalidOperationException(
                        $"Rolled-forward season '{season.Doc.Name}' ({start:yyyy-MM-dd} to {end:yyyy-MM-dd}) overlaps existing season '{existing.Doc.Name}' ({existing.Doc.StartDate:yyyy-MM-dd} to {existing.Doc.EndDate:yyyy-MM-dd}).");
                }
            }

            foreach (var pendingId in added)
            {
                var pending = await _store.GetAsync<TariffSeasonStorageModel>("tariff_seasons", pendingId);
                if (pending is not null && TariffContributionMath.SeasonsOverlap(start, end, pending.StartDate, pending.EndDate))
                {
                    throw new InvalidOperationException(
                        $"Rolled-forward season '{season.Doc.Name}' ({start:yyyy-MM-dd} to {end:yyyy-MM-dd}) overlaps another rolled-forward season.");
                }
            }

            var value = season.Doc.Value;
            if (request.PercentAdjustment is not null || request.AmountAdjustment is not null)
                value = (double)TariffContributionMath.ApplyRateAdjustment((decimal)value, request.PercentAdjustment, request.AmountAdjustment);

            var copy = new TariffSeasonStorageModel
            {
                TariffId = tariffId,
                Name = string.IsNullOrWhiteSpace(season.Doc.Name) ? $"Season {start:yyyy}" : $"{season.Doc.Name} {start:yyyy}",
                StartDate = start,
                EndDate = end,
                AdjustmentType = "FixedOverride",
                Value = value,
                CreatedAt = DateTime.UtcNow
            };
            var id = await _store.CreateAsync("tariff_seasons", Guid.NewGuid().ToString("N"), copy);
            added.Add(id);
        }

        var copied = 0;
        if (allowCostCopy && request.CopyCostProfiles)
        {
            var profiles = await LoadIndexedAsync<TariffCostProfileStorageModel>(TariffCostCollections.Profiles);
            foreach (var profile in profiles.Where(p => p.Doc.PeriodStart is not null && p.Doc.PeriodEnd is not null))
            {
                var start = TariffContributionMath.ShiftDate(profile.Doc.PeriodStart!.Value, years, dayOffset);
                var end = TariffContributionMath.ShiftDate(profile.Doc.PeriodEnd!.Value, years, dayOffset);
                var clone = new TariffCostProfileStorageModel
                {
                    Name = $"{profile.Doc.Name} {start:yyyy}",
                    Scope = profile.Doc.Scope,
                    RoomGroupId = profile.Doc.RoomGroupId,
                    RoomIds = profile.Doc.RoomIds is null ? null : [.. profile.Doc.RoomIds],
                    PeriodKind = profile.Doc.PeriodKind,
                    PeriodStart = start,
                    PeriodEnd = end,
                    VariableCostPerRoomNight = profile.Doc.VariableCostPerRoomNight,
                    VariableCostPerGuestNight = profile.Doc.VariableCostPerGuestNight,
                    VariableCostPerStay = profile.Doc.VariableCostPerStay,
                    CostsExcludeRecoverableVat = profile.Doc.CostsExcludeRecoverableVat,
                    RoomGroupFixedCosts = profile.Doc.RoomGroupFixedCosts,
                    PropertyFixedCostShare = profile.Doc.PropertyFixedCostShare,
                    TargetOccupancyPercent = profile.Doc.TargetOccupancyPercent,
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                };
                await _store.CreateAsync(TariffCostCollections.Profiles, Guid.NewGuid().ToString("N"), clone);
                copied++;
            }
        }

        return new TariffRollForwardResultDto(tariffId, added.Count, copied, added);
    }

    private async Task EnsureDefaultCommissionsAsync()
    {
        var existing = await LoadIndexedAsync<TariffChannelCommissionStorageModel>(TariffCostCollections.ChannelCommissions);
        if (existing.Count > 0)
            return;

        var presets = new (string Key, string Name, decimal Gross)[]
        {
            ("Direct", "Direct", 0m),
            ("Booking.com", "Booking.com", 15m),
            ("Expedia", "Expedia", 18m),
            ("Airbnb", "Airbnb", 15m),
            ("Google", "Google", 12m),
            ("Website", "Website", 0m)
        };
        foreach (var preset in presets)
        {
            var storage = new TariffChannelCommissionStorageModel
            {
                ChannelKey = preset.Key,
                DisplayName = preset.Name,
                GrossCommissionPercent = preset.Gross,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            await _store.CreateAsync(TariffCostCollections.ChannelCommissions, preset.Key, storage);
        }
    }

    private async Task<StayContext> LoadContextAsync()
    {
        var config = await _config.GetAsync();
        var today = HotelTime.Today(config?.TimeZoneId);
        return new StayContext(
            today,
            TaxPolicy.From(config?.Settings),
            await LoadIndexedAsync<TariffCostProfileStorageModel>(TariffCostCollections.Profiles),
            await LoadIndexedAsync<TariffCostOverrideStorageModel>(TariffCostCollections.Overrides),
            await ListCommissionRowsAsync(),
            await LoadIndexedAsync<TariffSeasonStorageModel>("tariff_seasons"),
            await LoadIndexedAsync<TariffAssignmentStorageModel>("tariff_assignments"),
            await LoadIndexedAsync<BookingStorageModel>("bookings"),
            await LoadIndexedAsync<RoomStorageModel>("rooms"),
            await LoadIndexedAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection));
    }

    private async Task<List<(string Id, TariffChannelCommissionStorageModel Doc)>> ListCommissionRowsAsync()
    {
        await EnsureDefaultCommissionsAsync();
        return await LoadIndexedAsync<TariffChannelCommissionStorageModel>(TariffCostCollections.ChannelCommissions);
    }

    private async Task<TariffContributionBreakdownDto> StayContributionAsync(StayContext ctx, TariffStorageModel tariff, BookingStorageModel booking)
    {
        var arrival = booking.ArrivalDate ?? ctx.Today;
        var departure = booking.DepartureDate ?? arrival.AddDays(1);
        var nights = Math.Max(1, departure.DayNumber - arrival.DayNumber);
        var guests = booking.ActualGuestCount ?? booking.ExpectedGuestCount ?? 1;
        var quoted = booking.TariffTotalPrice is > 0
            ? (decimal)booking.TariffTotalPrice.Value
            : EffectiveNightlyRate(tariff, ctx.Seasons.Where(s => s.Doc.TariffId == booking.TariffId).Select(s => s.Doc), arrival) * nights;
        var ov = ctx.Overrides.FirstOrDefault(o => string.Equals(o.Doc.TariffId, booking.TariffId, StringComparison.OrdinalIgnoreCase))?.Doc;
        var channelKey = ChannelKeyFromSource(booking.Source) ?? ov?.DefaultChannel ?? "Direct";
        var profile = SelectProfile(ctx.Profiles.Select(p => (p.Id, p.Doc)).ToList(), arrival, booking.RoomId, ctx.RoomTypes);
        decimal? bookerComm = null, bookerDisc = null;
        if (!string.IsNullOrWhiteSpace(booking.BookerId))
        {
            var booker = await _store.GetAsync<ClientStorageModel>("clients", booking.BookerId);
            if (booker?.CommissionPercent is not null || booker?.DiscountPercent is not null)
            {
                bookerComm = booker.CommissionPercent;
                bookerDisc = booker.DiscountPercent;
            }
        }

        return TariffContributionMath.Compute(new TariffContributionInputs(
            quoted,
            nights,
            guests,
            ctx.Tax,
            profile,
            ov,
            bookerComm is null && bookerDisc is null ? FindCommission(ctx.Commissions, channelKey) : null,
            bookerComm,
            bookerDisc,
            AvailableRoomNights(ctx, profile, arrival),
            TariffContributionMath.AllocatedFixed(profile)));
    }

    private async Task<(decimal Revenue, decimal DbI, decimal DbII)> PlannedMonthAsync(
        StayContext ctx, TariffStorageModel tariff, string tariffId, DateOnly monthStart, DateOnly monthEnd)
    {
        var assigned = ctx.Assignments
            .Where(a => string.Equals(a.Doc.TariffId, tariffId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Doc.TargetType, "Room", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(a.Doc.TargetId))
            .Select(a => a.Doc.TargetId!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (assigned.Count == 0)
            assigned = ctx.Rooms.Select(r => r.Id).ToList();

        var profile = SelectProfile(ctx.Profiles.Select(p => (p.Id, p.Doc)).ToList(), monthStart, assigned.FirstOrDefault(), ctx.RoomTypes);
        var target = TariffContributionMath.TargetOccupancy(profile);
        var available = 0;
        foreach (var roomId in assigned)
        {
            for (var day = monthStart; day < monthEnd; day = day.AddDays(1))
            {
                if (!IsMaintenanceNight(ctx, roomId, day))
                    available++;
            }
        }

        var plannedNights = (int)Math.Round(available * target, MidpointRounding.AwayFromZero);
        if (plannedNights <= 0)
            return (0, 0, 0);

        var nightly = EffectiveNightlyRate(tariff, ctx.Seasons.Where(s => s.Doc.TariffId == tariffId).Select(s => s.Doc), monthStart);
        var ov = ctx.Overrides.FirstOrDefault(o => string.Equals(o.Doc.TariffId, tariffId, StringComparison.OrdinalIgnoreCase))?.Doc;
        var channel = FindCommission(ctx.Commissions, ov?.DefaultChannel ?? "Direct");
        var stay = TariffContributionMath.Compute(new TariffContributionInputs(
            nightly, 1, 1, ctx.Tax, profile, ov, channel, null, null,
            AvailableRoomNights(ctx, profile, monthStart),
            TariffContributionMath.AllocatedFixed(profile)));
        return (stay.NetRevenue * plannedNights, stay.DbIPerStay * plannedNights, stay.DbIIPerStay * plannedNights);
    }

    private static TariffCoverageHorizonDto BuildHorizon(
        TariffStorageModel tariff,
        List<TariffSeasonStorageModel> seasons,
        DateOnly today,
        string name,
        int nights)
    {
        var gaps = new List<TariffCoverageGapDto>();
        var priced = 0;
        DateOnly? gapStart = null;
        for (var i = 0; i < nights; i++)
        {
            var day = today.AddDays(i);
            var rate = EffectiveNightlyRate(tariff, seasons, day);
            if (rate > 0)
            {
                priced++;
                if (gapStart is not null)
                {
                    var gapEnd = day.AddDays(-1);
                    gaps.Add(new TariffCoverageGapDto(gapStart.Value, gapEnd, gapEnd.DayNumber - gapStart.Value.DayNumber + 1));
                    gapStart = null;
                }
            }
            else if (gapStart is null)
            {
                gapStart = day;
            }
        }

        if (gapStart is not null)
        {
            var gapEnd = today.AddDays(nights - 1);
            gaps.Add(new TariffCoverageGapDto(gapStart.Value, gapEnd, gapEnd.DayNumber - gapStart.Value.DayNumber + 1));
        }

        var gapNights = nights - priced;
        var pct = nights == 0 ? 0 : StayTax.Round(priced * 100m / nights);
        return new TariffCoverageHorizonDto(name, nights, priced, gapNights, pct, gaps);
    }

    private static decimal EffectiveNightlyRate(TariffStorageModel tariff, IEnumerable<TariffSeasonStorageModel> seasons, DateOnly day)
    {
        var unit = tariff.PricePerNight;
        foreach (var season in seasons.Where(s => day >= s.StartDate && day <= s.EndDate).OrderBy(s => s.StartDate))
            unit = TariffRules.ApplySeason(unit, season);
        var rateUnit = TariffRules.NormalizeRateUnit(tariff.RateUnit);
        if (string.Equals(rateUnit, TariffRules.Weekly, StringComparison.OrdinalIgnoreCase))
            return (decimal)(unit / 7d);
        if (string.Equals(rateUnit, TariffRules.Monthly, StringComparison.OrdinalIgnoreCase))
            return (decimal)(unit / 30d);
        return (decimal)unit;
    }

    private static TariffCostProfileStorageModel? SelectProfile(
        List<(string Id, TariffCostProfileStorageModel Doc)> profiles,
        DateOnly day,
        string? roomId,
        List<(string Id, ChannelRoomType Doc)> roomTypes)
    {
        bool MatchesRoom(TariffCostProfileStorageModel p)
        {
            if (!string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase))
                return true;
            if (p.RoomIds is { Count: > 0 } && roomId is not null)
                return p.RoomIds.Contains(roomId, StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(p.RoomGroupId) && roomId is not null)
            {
                var group = roomTypes.FirstOrDefault(g => string.Equals(g.Id, p.RoomGroupId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(g.Doc.Id, p.RoomGroupId, StringComparison.OrdinalIgnoreCase));
                return group.Doc?.RoomIds.Contains(roomId, StringComparer.OrdinalIgnoreCase) == true;
            }
            return string.IsNullOrWhiteSpace(roomId);
        }

        bool MatchesPeriod(TariffCostProfileStorageModel p)
        {
            if (string.Equals(p.PeriodKind, "Default", StringComparison.OrdinalIgnoreCase) || p.PeriodStart is null || p.PeriodEnd is null)
                return string.Equals(p.PeriodKind, "Default", StringComparison.OrdinalIgnoreCase) || (p.PeriodStart is null && p.PeriodEnd is null);
            return day >= p.PeriodStart && day <= p.PeriodEnd;
        }

        var datedRoom = profiles.Select(p => p.Doc).Where(p => MatchesRoom(p) && MatchesPeriod(p) && p.PeriodStart is not null
            && string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase)).ToList();
        if (datedRoom.Count > 0)
            return datedRoom[0];
        var datedHotel = profiles.Select(p => p.Doc).Where(p => MatchesPeriod(p) && p.PeriodStart is not null
            && !string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase)).ToList();
        if (datedHotel.Count > 0)
            return datedHotel[0];
        var roomDefault = profiles.Select(p => p.Doc).FirstOrDefault(p => MatchesRoom(p)
            && string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase)
            && (p.PeriodStart is null || string.Equals(p.PeriodKind, "Default", StringComparison.OrdinalIgnoreCase)));
        if (roomDefault is not null)
            return roomDefault;
        return profiles.Select(p => p.Doc).FirstOrDefault(p =>
            !string.Equals(p.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(p.PeriodKind, "Default", StringComparison.OrdinalIgnoreCase) || p.PeriodStart is null));
    }

    private static int AvailableRoomNights(StayContext ctx, TariffCostProfileStorageModel? profile, DateOnly around)
    {
        DateOnly start, end;
        if (profile?.PeriodStart is not null && profile.PeriodEnd is not null)
        {
            start = profile.PeriodStart.Value;
            end = profile.PeriodEnd.Value.AddDays(1);
        }
        else
        {
            start = new DateOnly(around.Year, 1, 1);
            end = new DateOnly(around.Year + 1, 1, 1);
        }

        var roomIds = ctx.Rooms.Select(r => r.Id).ToList();
        if (profile is not null && string.Equals(profile.Scope, "RoomGroup", StringComparison.OrdinalIgnoreCase))
        {
            if (profile.RoomIds is { Count: > 0 })
                roomIds = profile.RoomIds;
            else if (!string.IsNullOrWhiteSpace(profile.RoomGroupId))
            {
                var group = ctx.RoomTypes.FirstOrDefault(g => string.Equals(g.Id, profile.RoomGroupId, StringComparison.OrdinalIgnoreCase));
                if (group.Doc?.RoomIds is { Count: > 0 })
                    roomIds = group.Doc.RoomIds;
            }
        }

        var available = 0;
        foreach (var roomId in roomIds)
        {
            for (var day = start; day < end; day = day.AddDays(1))
            {
                if (!IsMaintenanceNight(ctx, roomId, day))
                    available++;
            }
        }

        return available;
    }

    private static bool IsMaintenanceNight(StayContext ctx, string roomId, DateOnly day)
    {
        foreach (var booking in ctx.Bookings)
        {
            if (booking.Doc.DeletedAt.HasValue)
                continue;
            if (!string.Equals(booking.Doc.RoomId, roomId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(booking.Doc.Status, "Maintenance", StringComparison.OrdinalIgnoreCase))
                continue;
            if (booking.Doc.ArrivalDate is null || booking.Doc.DepartureDate is null)
                continue;
            if (day >= booking.Doc.ArrivalDate && day < booking.Doc.DepartureDate)
                return true;
        }

        return false;
    }

    private static TariffChannelCommissionStorageModel? FindCommission(
        List<(string Id, TariffChannelCommissionStorageModel Doc)> commissions,
        string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            key = "Direct";
        return commissions.Select(c => c.Doc).FirstOrDefault(c =>
            string.Equals(c.ChannelKey, key, StringComparison.OrdinalIgnoreCase)
            || string.Equals(c.DisplayName, key, StringComparison.OrdinalIgnoreCase));
    }

    private static string? ChannelKeyFromSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;
        if (source.Contains("booking", StringComparison.OrdinalIgnoreCase)) return "Booking.com";
        if (source.Contains("expedia", StringComparison.OrdinalIgnoreCase)) return "Expedia";
        if (source.Contains("airbnb", StringComparison.OrdinalIgnoreCase)) return "Airbnb";
        if (source.Contains("google", StringComparison.OrdinalIgnoreCase)) return "Google";
        if (source.Contains("website", StringComparison.OrdinalIgnoreCase) || source.Contains("homepage", StringComparison.OrdinalIgnoreCase)) return "Website";
        return null;
    }

    private static bool IsChannelSource(string source)
        => ChannelKeyFromSource(source) is not null
           || source.Contains("channel", StringComparison.OrdinalIgnoreCase);

    private static string ClientName(ClientStorageModel client, string fallback)
    {
        var name = $"{client.FirstName} {client.LastName}".Trim();
        if (!string.IsNullOrWhiteSpace(client.Nickname) && string.IsNullOrWhiteSpace(name))
            name = client.Nickname!;
        return string.IsNullOrWhiteSpace(name) ? fallback : name;
    }

    private static int MonthsToNights(DateOnly today, int months)
        => today.AddMonths(months).DayNumber - today.DayNumber;

    private async Task<DateOnly> TodayAsync()
    {
        var config = await _config.GetAsync();
        return HotelTime.Today(config?.TimeZoneId);
    }

    private async Task<List<(string Id, T Doc)>> LoadIndexedAsync<T>(string collection) where T : class
    {
        var rows = new List<(string Id, T Doc)>();
        Dictionary<string, string> index;
        try
        {
            index = await _store.GetIndexAsync(collection);
        }
        catch
        {
            return rows;
        }

        foreach (var (_, id) in index)
        {
            var doc = await _store.GetAsync<T>(collection, id);
            if (doc is not null)
                rows.Add((id, doc));
        }

        return rows;
    }

    private static void ValidateProfile(TariffCostProfileDto dto)
    {
        if (dto.TargetOccupancyPercent < 1m || dto.TargetOccupancyPercent > 100m)
            throw new ArgumentException("Target occupancy must be between 1 and 100.");
        if (dto.PeriodStart is not null && dto.PeriodEnd is not null && dto.PeriodEnd < dto.PeriodStart)
            throw new ArgumentException("Period end must be on or after period start.");
    }

    private static TariffCostProfileDto ToProfileDto(string id, TariffCostProfileStorageModel s) => new(
        id, s.Name, s.Scope, s.RoomGroupId, s.RoomIds, s.PeriodKind, s.PeriodStart, s.PeriodEnd,
        s.VariableCostPerRoomNight, s.VariableCostPerGuestNight, s.VariableCostPerStay, s.CostsExcludeRecoverableVat,
        s.RoomGroupFixedCosts, s.PropertyFixedCostShare, s.TargetOccupancyPercent, s.CreatedAt, s.UpdatedAt);

    private static TariffCostProfileStorageModel FromProfileDto(TariffCostProfileDto dto) => new()
    {
        Name = dto.Name,
        Scope = string.IsNullOrWhiteSpace(dto.Scope) ? "Hotel" : dto.Scope,
        RoomGroupId = dto.RoomGroupId,
        RoomIds = dto.RoomIds,
        PeriodKind = string.IsNullOrWhiteSpace(dto.PeriodKind) ? "Default" : dto.PeriodKind,
        PeriodStart = dto.PeriodStart,
        PeriodEnd = dto.PeriodEnd,
        VariableCostPerRoomNight = dto.VariableCostPerRoomNight,
        VariableCostPerGuestNight = dto.VariableCostPerGuestNight,
        VariableCostPerStay = dto.VariableCostPerStay,
        CostsExcludeRecoverableVat = dto.CostsExcludeRecoverableVat,
        RoomGroupFixedCosts = dto.RoomGroupFixedCosts,
        PropertyFixedCostShare = dto.PropertyFixedCostShare,
        TargetOccupancyPercent = dto.TargetOccupancyPercent
    };

    private static TariffCostOverrideDto ToOverrideDto(string id, TariffCostOverrideStorageModel s) => new(
        id, s.TariffId, s.IncludedBreakfastPerGuestNight, s.IncludedMealsPerGuestNight,
        s.ExtraVariableCostPerNight, s.ExtraVariableCostPerStay, s.DefaultChannel, s.CreatedAt, s.UpdatedAt);

    private static TariffChannelCommissionDto ToCommissionDto(string id, TariffChannelCommissionStorageModel s) => new(
        id, s.ChannelKey, s.DisplayName, s.GrossCommissionPercent, s.NetCommissionPercent, s.FixedFeePerStay, s.CreatedAt, s.UpdatedAt);

    private sealed record StayContext(
        DateOnly Today,
        TaxPolicy Tax,
        List<(string Id, TariffCostProfileStorageModel Doc)> Profiles,
        List<(string Id, TariffCostOverrideStorageModel Doc)> Overrides,
        List<(string Id, TariffChannelCommissionStorageModel Doc)> Commissions,
        List<(string Id, TariffSeasonStorageModel Doc)> Seasons,
        List<(string Id, TariffAssignmentStorageModel Doc)> Assignments,
        List<(string Id, BookingStorageModel Doc)> Bookings,
        List<(string Id, RoomStorageModel Doc)> Rooms,
        List<(string Id, ChannelRoomType Doc)> RoomTypes);
}
