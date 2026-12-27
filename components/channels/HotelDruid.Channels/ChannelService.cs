namespace HotelDruid.Channels;

public sealed class ChannelService
{
    private readonly ChannelFileStore _store;
    private readonly IChannelFeatureSwitch _feature;
    private readonly IChannelPatSwitch _pats;
    private readonly StandInConnector _standIn;
    private readonly IChannelHotelCatalog _catalog;
    private readonly IChannelBookingSink _bookings;

    public ChannelService(
        ChannelFileStore store,
        IChannelFeatureSwitch feature,
        IChannelPatSwitch pats,
        StandInConnector standIn,
        IChannelHotelCatalog catalog,
        IChannelBookingSink bookings)
    {
        _store = store;
        _feature = feature;
        _pats = pats;
        _standIn = standIn;
        _catalog = catalog;
        _bookings = bookings;
    }

    public ChannelFileStore Store => _store;
    public StandInConnector StandIn => _standIn;

    public Task<bool> FeatureAllowedAsync() => _feature.AllowedAsync();
    public Task<bool> PatAllowedAsync() => _pats.AllowedAsync();

    public async Task EnsureReadyAsync()
    {
        if (!await _feature.AllowedAsync())
            return;

        var key = await _store.GetAsync<ChannelHotelKey>(ChannelLimits.KeysCollection, ChannelLimits.HotelKeyId);
        if (key is null || string.IsNullOrWhiteSpace(key.PublicKeyPem) || string.IsNullOrWhiteSpace(key.PrivateKeyPem))
            await _store.SaveAsync(ChannelLimits.KeysCollection, ChannelLimits.HotelKeyId, ChannelKeys.Create());

        var standIn = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, ChannelLimits.StandInChannelId);
        if (standIn is null)
        {
            await _store.SaveAsync(ChannelLimits.ChannelsCollection, ChannelLimits.StandInChannelId, new ChannelRecord
            {
                Id = ChannelLimits.StandInChannelId,
                Name = "Stand-in",
                Connector = ChannelLimits.StandInConnector,
                Enabled = true,
                NeedsApproval = true,
                CreatedAt = DateTimeOffset.UtcNow
            });
        }

        var settings = await ReadSettingsAsync();
        await _store.SaveAsync(ChannelLimits.AgentCollection, ChannelLimits.AgentSettingsKey, settings);
    }

    public async Task<ChannelStatus> StatusAsync()
    {
        var allowed = await _feature.AllowedAsync();
        if (allowed)
            await EnsureReadyAsync();

        var settings = await ReadSettingsAsync();
        var state = await _store.GetAsync<ChannelAgentState>(ChannelLimits.AgentCollection, ChannelLimits.AgentStateKey)
            ?? new ChannelAgentState();
        var key = allowed
            ? await _store.GetAsync<ChannelHotelKey>(ChannelLimits.KeysCollection, ChannelLimits.HotelKeyId)
            : null;
        var channels = allowed
            ? (await _store.ListAsync<ChannelRecord>(ChannelLimits.ChannelsCollection)).OrderBy(row => row.Name).ToList()
            : [];

        return new ChannelStatus
        {
            Allowed = allowed,
            PatAllowed = await _pats.AllowedAsync(),
            AuthMode = settings.AuthMode,
            HotelUrl = settings.HotelUrl,
            PatFilePresent = _store.PatFilePresent(settings.PatPath),
            PublicKeyPem = key?.PublicKeyPem,
            KeyCreatedAt = key?.CreatedAt,
            Agent = state,
            Channels = channels
        };
    }

    public async Task<(ChannelAgentSettings? Settings, string? Error)> SaveSettingsAsync(ChannelAgentSettings incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");

        var mode = (incoming.AuthMode ?? "").Trim().ToLowerInvariant();
        if (mode is not (ChannelLimits.AuthServiceAccount or ChannelLimits.AuthPat))
            return (null, "auth-mode");
        if (mode == ChannelLimits.AuthPat && !await _pats.AllowedAsync())
            return (null, "pat-off");

        var previous = await ReadSettingsAsync();
        var settings = new ChannelAgentSettings
        {
            AuthMode = mode,
            HotelUrl = string.IsNullOrWhiteSpace(incoming.HotelUrl)
                ? ChannelLimits.DefaultHotelUrl
                : incoming.HotelUrl.Trim().TrimEnd('/'),
            PatPath = string.IsNullOrWhiteSpace(incoming.PatPath) ? previous.PatPath : incoming.PatPath.Trim(),
            HostedUrl = incoming.HostedUrl is null
                ? previous.HostedUrl
                : (string.IsNullOrWhiteSpace(incoming.HostedUrl) ? null : incoming.HostedUrl.Trim().TrimEnd('/')),
            HostedTokenPath = incoming.HostedTokenPath is null
                ? previous.HostedTokenPath
                : (string.IsNullOrWhiteSpace(incoming.HostedTokenPath) ? null : incoming.HostedTokenPath.Trim()),
            AvailabilityHorizonDays = ChannelSnapshotHash.ClampHorizon(
                incoming.AvailabilityHorizonDays > 0
                    ? incoming.AvailabilityHorizonDays
                    : previous.AvailabilityHorizonDays)
        };
        await _store.SaveAsync(ChannelLimits.AgentCollection, ChannelLimits.AgentSettingsKey, settings);
        return (settings, null);
    }

    public async Task<(ChannelRecord? Channel, string? Error)> SaveChannelAsync(ChannelRecord incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var id = string.IsNullOrWhiteSpace(incoming.Id) ? Guid.NewGuid().ToString("N") : incoming.Id.Trim();
        var existing = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, id);
        var record = existing ?? new ChannelRecord { Id = id, CreatedAt = DateTimeOffset.UtcNow };
        record.Name = string.IsNullOrWhiteSpace(incoming.Name) ? record.Name : incoming.Name.Trim();
        if (string.IsNullOrWhiteSpace(record.Name))
            return (null, "name-required");
        record.Connector = ChannelHorizonStandards.NormalizeConnector(incoming.Connector);
        if (!ChannelHorizonStandards.IsAllowedConnector(record.Connector))
            return (null, "connector-unknown");
        record.Enabled = incoming.Enabled;
        record.NeedsApproval = incoming.NeedsApproval;
        record.AvailabilityHorizonDays = ChannelHorizonStandards.IsKnown(record.Connector)
            ? ChannelHorizonStandards.ClampKnown(incoming.AvailabilityHorizonDays)
            : (incoming.AvailabilityHorizonDays > 0
                ? ChannelSnapshotHash.ClampHorizon(incoming.AvailabilityHorizonDays)
                : 0);
        await _store.SaveAsync(ChannelLimits.ChannelsCollection, record.Id, record);
        return (record, null);
    }

    public async Task<ChannelBookingMapping?> BookingMappingAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        var mapping = await _store.GetAsync<ChannelBookingMapping>(ChannelLimits.BookingMappingCollection, ChannelLimits.BookingMappingKey)
            ?? new ChannelBookingMapping();
        return LockPaymentDetails(mapping);
    }

    public async Task<(ChannelBookingMapping? Mapping, string? Error)> SaveBookingMappingAsync(ChannelBookingMapping incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var channelId = (incoming.ChannelId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(channelId))
            return (null, "channel-required");
        var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, channelId);
        if (channel is null)
            return (null, "channel-missing");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.BookingHotelId))
            return (null, "booking-hotel-required");

        var roomTypes = (await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection))
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var offers = (await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection))
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roomTypeMap = CleanMap(incoming.RoomTypeMap);
        var ratePlanMap = CleanMap(incoming.RatePlanMap);
        if (roomTypeMap.Keys.Any(id => !roomTypes.Contains(id)))
            return (null, "room-type-missing");
        if (ratePlanMap.Keys.Any(id => !offers.Contains(id)))
            return (null, "offer-missing");

        var mapping = new ChannelBookingMapping
        {
            HotelId = string.IsNullOrWhiteSpace(incoming.HotelId) ? "hotel" : incoming.HotelId.Trim(),
            ChannelId = channelId,
            BookingHotelId = (incoming.BookingHotelId ?? "").Trim(),
            Username = (incoming.Username ?? "").Trim(),
            CurrencyCode = string.IsNullOrWhiteSpace(incoming.CurrencyCode) ? "EUR" : incoming.CurrencyCode.Trim(),
            HorizonDays = ChannelHorizonStandards.ClampKnown(incoming.HorizonDays),
            RoomTypeMap = roomTypeMap,
            RatePlanMap = ratePlanMap,
            Enabled = incoming.Enabled,
            DryRun = incoming.DryRun,
            ExchangePaymentDetails = ChannelLimits.ExchangeOtaPaymentDetails,
            ExchangePaymentDetailsLocked = true
        };
        await _store.SaveAsync(ChannelLimits.BookingMappingCollection, ChannelLimits.BookingMappingKey, mapping);
        return (mapping, null);
    }

    public async Task QueueNoShowReportAsync(
        string bookingId,
        string? source,
        string? externalReference,
        string? groupCode,
        string? roomReference)
    {
        if (!await _feature.AllowedAsync())
            return;
        if (string.IsNullOrWhiteSpace(bookingId) || string.IsNullOrWhiteSpace(source))
            return;

        var channelId = source.Trim();
        if (!await IsBookingChannelAsync(channelId))
            return;

        var reference = FirstReference(groupCode, externalReference);
        if (string.IsNullOrWhiteSpace(reference))
            return;

        await EnsureReadyAsync();
        var id = ReportId(bookingId);
        var existing = await _store.GetAsync<ChannelBookingReport>(ChannelLimits.BookingReportsCollection, id);
        if (existing is not null
            && existing.Status is ChannelLimits.ReportPending or ChannelLimits.ReportSent or ChannelLimits.ReportDryRun)
            return;

        await _store.SaveAsync(ChannelLimits.BookingReportsCollection, id, new ChannelBookingReport
        {
            Id = id,
            ChannelId = channelId,
            BookingId = bookingId.Trim(),
            BookingReference = reference,
            RoomReservationId = string.IsNullOrWhiteSpace(roomReference) ? null : roomReference.Trim(),
            Kind = ChannelLimits.ReportNoShow,
            WaivedFees = false,
            Status = ChannelLimits.ReportPending,
            CreatedAt = DateTimeOffset.UtcNow
        });
        await WriteAvailabilitySnapshotsAsync();
    }

    public async Task<ChannelBookingStatus?> BookingStatusAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        var mapping = await BookingMappingAsync() ?? new ChannelBookingMapping();
        var delivery = await _store.GetAsync<ChannelBookingDeliveryState>(ChannelLimits.BookingStateCollection, ChannelLimits.BookingStateKey)
            ?? new ChannelBookingDeliveryState { ChannelId = mapping.ChannelId };
        var reports = (await _store.ListAsync<ChannelBookingReport>(ChannelLimits.BookingReportsCollection))
            .OrderByDescending(row => row.CreatedAt)
            .Take(20)
            .ToList();
        return new ChannelBookingStatus
        {
            Mapping = mapping,
            Delivery = delivery,
            Reports = reports
        };
    }

    public async Task<(ChannelBookingDeliveryState? State, string? Error)> SaveBookingDeliveryStateAsync(ChannelBookingDeliveryState incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();
        var state = new ChannelBookingDeliveryState
        {
            ChannelId = (incoming.ChannelId ?? "").Trim(),
            LastSuccessUtc = incoming.LastSuccessUtc,
            LastAttemptUtc = incoming.LastAttemptUtc,
            LastFailureUtc = incoming.LastFailureUtc,
            LastError = string.IsNullOrWhiteSpace(incoming.LastError) ? null : incoming.LastError.Trim(),
            LastDryRun = incoming.LastDryRun,
            LastPollUtc = incoming.LastPollUtc,
            LastPollSuccessUtc = incoming.LastPollSuccessUtc,
            LastPollError = string.IsNullOrWhiteSpace(incoming.LastPollError) ? null : incoming.LastPollError.Trim(),
            LastPollCount = incoming.LastPollCount,
            LastReportUtc = incoming.LastReportUtc,
            LastReportSuccessUtc = incoming.LastReportSuccessUtc,
            LastReportError = string.IsNullOrWhiteSpace(incoming.LastReportError) ? null : incoming.LastReportError.Trim(),
            LastReportStatus = string.IsNullOrWhiteSpace(incoming.LastReportStatus) ? null : incoming.LastReportStatus.Trim(),
            LastReportDryRun = incoming.LastReportDryRun
        };
        await _store.SaveAsync(ChannelLimits.BookingStateCollection, ChannelLimits.BookingStateKey, state);
        return (state, null);
    }

    public async Task<ChannelGoogleMapping?> GoogleMappingAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        return await _store.GetAsync<ChannelGoogleMapping>(ChannelLimits.GoogleMappingCollection, ChannelLimits.GoogleMappingKey)
            ?? new ChannelGoogleMapping();
    }

    public async Task<(ChannelGoogleMapping? Mapping, string? Error)> SaveGoogleMappingAsync(ChannelGoogleMapping incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var channelId = (incoming.ChannelId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(channelId))
            return (null, "channel-required");
        var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, channelId);
        if (channel is null)
            return (null, "channel-missing");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.GoogleHotelId))
            return (null, "google-hotel-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.PartnerId) && string.IsNullOrWhiteSpace(incoming.AccountId))
            return (null, "partner-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.LandingPageBaseUrl))
            return (null, "landing-page-required");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.PropertyName))
            return (null, "property-name-required");

        var roomTypes = (await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection))
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var offers = (await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection))
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roomTypeMap = CleanMap(incoming.RoomTypeMap);
        var ratePlanMap = CleanMap(incoming.RatePlanMap);
        if (roomTypeMap.Keys.Any(id => !roomTypes.Contains(id)))
            return (null, "room-type-missing");
        if (ratePlanMap.Keys.Any(id => !offers.Contains(id)))
            return (null, "offer-missing");

        var mapping = new ChannelGoogleMapping
        {
            HotelId = string.IsNullOrWhiteSpace(incoming.HotelId) ? "hotel" : incoming.HotelId.Trim(),
            ChannelId = channelId,
            PartnerId = (incoming.PartnerId ?? "").Trim(),
            AccountId = (incoming.AccountId ?? "").Trim(),
            GoogleHotelId = (incoming.GoogleHotelId ?? "").Trim(),
            LandingPageBaseUrl = (incoming.LandingPageBaseUrl ?? "").Trim(),
            PropertyName = (incoming.PropertyName ?? "").Trim(),
            Address = (incoming.Address ?? "").Trim(),
            City = (incoming.City ?? "").Trim(),
            CountryCode = (incoming.CountryCode ?? "").Trim(),
            CurrencyCode = string.IsNullOrWhiteSpace(incoming.CurrencyCode) ? "EUR" : incoming.CurrencyCode.Trim(),
            Latitude = incoming.Latitude,
            Longitude = incoming.Longitude,
            Phone = (incoming.Phone ?? "").Trim(),
            HorizonDays = ChannelHorizonStandards.ClampKnown(incoming.HorizonDays),
            RoomTypeMap = roomTypeMap,
            RatePlanMap = ratePlanMap,
            Enabled = incoming.Enabled,
            DryRun = incoming.DryRun
        };
        await _store.SaveAsync(ChannelLimits.GoogleMappingCollection, ChannelLimits.GoogleMappingKey, mapping);
        return (mapping, null);
    }

    public async Task<ChannelGoogleStatus?> GoogleStatusAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        var mapping = await GoogleMappingAsync() ?? new ChannelGoogleMapping();
        var delivery = await _store.GetAsync<ChannelGoogleDeliveryState>(ChannelLimits.GoogleStateCollection, ChannelLimits.GoogleStateKey)
            ?? new ChannelGoogleDeliveryState { ChannelId = mapping.ChannelId };
        return new ChannelGoogleStatus { Mapping = mapping, Delivery = delivery };
    }

    public async Task<(ChannelGoogleDeliveryState? State, string? Error)> SaveGoogleDeliveryStateAsync(ChannelGoogleDeliveryState incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();
        var state = new ChannelGoogleDeliveryState
        {
            ChannelId = (incoming.ChannelId ?? "").Trim(),
            LastSuccessUtc = incoming.LastSuccessUtc,
            LastAttemptUtc = incoming.LastAttemptUtc,
            LastFailureUtc = incoming.LastFailureUtc,
            LastError = string.IsNullOrWhiteSpace(incoming.LastError) ? null : incoming.LastError.Trim(),
            LastDryRun = incoming.LastDryRun
        };
        await _store.SaveAsync(ChannelLimits.GoogleStateCollection, ChannelLimits.GoogleStateKey, state);
        return (state, null);
    }

    public async Task<ChannelExpediaMapping?> ExpediaMappingAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        return await _store.GetAsync<ChannelExpediaMapping>(ChannelLimits.ExpediaMappingCollection, ChannelLimits.ExpediaMappingKey)
            ?? new ChannelExpediaMapping();
    }

    public async Task<(ChannelExpediaMapping? Mapping, string? Error)> SaveExpediaMappingAsync(ChannelExpediaMapping incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var channelId = (incoming.ChannelId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(channelId))
            return (null, "channel-required");
        var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, channelId);
        if (channel is null)
            return (null, "channel-missing");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.PropertyId))
            return (null, "property-required");

        var roomTypes = (await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection))
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var offers = (await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection))
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roomTypeMap = CleanMap(incoming.RoomTypeMap);
        var ratePlanMap = CleanMap(incoming.RatePlanMap);
        if (roomTypeMap.Keys.Any(id => !roomTypes.Contains(id)))
            return (null, "room-type-missing");
        if (ratePlanMap.Keys.Any(id => !offers.Contains(id)))
            return (null, "offer-missing");

        var mapping = new ChannelExpediaMapping
        {
            HotelId = string.IsNullOrWhiteSpace(incoming.HotelId) ? "hotel" : incoming.HotelId.Trim(),
            ChannelId = channelId,
            PropertyId = (incoming.PropertyId ?? "").Trim(),
            Username = (incoming.Username ?? "").Trim(),
            CurrencyCode = string.IsNullOrWhiteSpace(incoming.CurrencyCode) ? "EUR" : incoming.CurrencyCode.Trim(),
            HorizonDays = ChannelHorizonStandards.ClampKnown(incoming.HorizonDays),
            RoomTypeMap = roomTypeMap,
            RatePlanMap = ratePlanMap,
            Enabled = incoming.Enabled,
            DryRun = incoming.DryRun
        };
        await _store.SaveAsync(ChannelLimits.ExpediaMappingCollection, ChannelLimits.ExpediaMappingKey, mapping);
        return (mapping, null);
    }

    public async Task<ChannelExpediaStatus?> ExpediaStatusAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        var mapping = await ExpediaMappingAsync() ?? new ChannelExpediaMapping();
        var delivery = await _store.GetAsync<ChannelExpediaDeliveryState>(ChannelLimits.ExpediaStateCollection, ChannelLimits.ExpediaStateKey)
            ?? new ChannelExpediaDeliveryState { ChannelId = mapping.ChannelId };
        return new ChannelExpediaStatus { Mapping = mapping, Delivery = delivery };
    }

    public async Task<(ChannelExpediaDeliveryState? State, string? Error)> SaveExpediaDeliveryStateAsync(ChannelExpediaDeliveryState incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();
        var state = new ChannelExpediaDeliveryState
        {
            ChannelId = (incoming.ChannelId ?? "").Trim(),
            LastSuccessUtc = incoming.LastSuccessUtc,
            LastAttemptUtc = incoming.LastAttemptUtc,
            LastFailureUtc = incoming.LastFailureUtc,
            LastError = string.IsNullOrWhiteSpace(incoming.LastError) ? null : incoming.LastError.Trim(),
            LastDryRun = incoming.LastDryRun,
            LastPollUtc = incoming.LastPollUtc,
            LastPollSuccessUtc = incoming.LastPollSuccessUtc,
            LastPollError = string.IsNullOrWhiteSpace(incoming.LastPollError) ? null : incoming.LastPollError.Trim(),
            LastPollCount = incoming.LastPollCount
        };
        await _store.SaveAsync(ChannelLimits.ExpediaStateCollection, ChannelLimits.ExpediaStateKey, state);
        return (state, null);
    }

    public async Task<ChannelAirbnbMapping?> AirbnbMappingAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        return await _store.GetAsync<ChannelAirbnbMapping>(ChannelLimits.AirbnbMappingCollection, ChannelLimits.AirbnbMappingKey)
            ?? new ChannelAirbnbMapping();
    }

    public async Task<(ChannelAirbnbMapping? Mapping, string? Error)> SaveAirbnbMappingAsync(ChannelAirbnbMapping incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var channelId = (incoming.ChannelId ?? "").Trim();
        if (string.IsNullOrWhiteSpace(channelId))
            return (null, "channel-required");
        var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, channelId);
        if (channel is null)
            return (null, "channel-missing");
        if (incoming.Enabled && string.IsNullOrWhiteSpace(incoming.ListingId))
            return (null, "listing-required");

        var roomTypes = (await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection))
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var offers = (await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection))
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roomTypeMap = CleanMap(incoming.RoomTypeMap);
        var ratePlanMap = CleanMap(incoming.RatePlanMap);
        if (roomTypeMap.Keys.Any(id => !roomTypes.Contains(id)))
            return (null, "room-type-missing");
        if (ratePlanMap.Keys.Any(id => !offers.Contains(id)))
            return (null, "offer-missing");

        var mapping = new ChannelAirbnbMapping
        {
            HotelId = string.IsNullOrWhiteSpace(incoming.HotelId) ? "hotel" : incoming.HotelId.Trim(),
            ChannelId = channelId,
            ListingId = (incoming.ListingId ?? "").Trim(),
            ClientId = (incoming.ClientId ?? "").Trim(),
            CurrencyCode = string.IsNullOrWhiteSpace(incoming.CurrencyCode) ? "EUR" : incoming.CurrencyCode.Trim(),
            HorizonDays = ChannelHorizonStandards.ClampKnown(incoming.HorizonDays),
            RoomTypeMap = roomTypeMap,
            RatePlanMap = ratePlanMap,
            Enabled = incoming.Enabled,
            DryRun = incoming.DryRun
        };
        await _store.SaveAsync(ChannelLimits.AirbnbMappingCollection, ChannelLimits.AirbnbMappingKey, mapping);
        return (mapping, null);
    }

    public async Task<ChannelAirbnbStatus?> AirbnbStatusAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        var mapping = await AirbnbMappingAsync() ?? new ChannelAirbnbMapping();
        var delivery = await _store.GetAsync<ChannelAirbnbDeliveryState>(ChannelLimits.AirbnbStateCollection, ChannelLimits.AirbnbStateKey)
            ?? new ChannelAirbnbDeliveryState { ChannelId = mapping.ChannelId };
        return new ChannelAirbnbStatus { Mapping = mapping, Delivery = delivery };
    }

    public async Task<(ChannelAirbnbDeliveryState? State, string? Error)> SaveAirbnbDeliveryStateAsync(ChannelAirbnbDeliveryState incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();
        var state = new ChannelAirbnbDeliveryState
        {
            ChannelId = (incoming.ChannelId ?? "").Trim(),
            LastSuccessUtc = incoming.LastSuccessUtc,
            LastAttemptUtc = incoming.LastAttemptUtc,
            LastFailureUtc = incoming.LastFailureUtc,
            LastError = string.IsNullOrWhiteSpace(incoming.LastError) ? null : incoming.LastError.Trim(),
            LastDryRun = incoming.LastDryRun,
            LastPollUtc = incoming.LastPollUtc,
            LastPollSuccessUtc = incoming.LastPollSuccessUtc,
            LastPollError = string.IsNullOrWhiteSpace(incoming.LastPollError) ? null : incoming.LastPollError.Trim(),
            LastPollCount = incoming.LastPollCount
        };
        await _store.SaveAsync(ChannelLimits.AirbnbStateCollection, ChannelLimits.AirbnbStateKey, state);
        return (state, null);
    }

    public async Task<IReadOnlyList<ChannelBookingReport>> ListBookingReportsAsync()
    {
        if (!await _feature.AllowedAsync())
            return [];
        var rows = await _store.ListAsync<ChannelBookingReport>(ChannelLimits.BookingReportsCollection);
        return rows
            .Where(row => row.Status is ChannelLimits.ReportPending or ChannelLimits.ReportFailed or ChannelLimits.ReportDryRun)
            .OrderBy(row => row.CreatedAt)
            .ToList();
    }

    public async Task<(ChannelBookingReport? Report, string? Error)> CompleteBookingReportAsync(
        string id,
        ChannelHostBookingReportResult result)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        var report = await _store.GetAsync<ChannelBookingReport>(ChannelLimits.BookingReportsCollection, id);
        if (report is null)
            return (null, "report-missing");

        var status = (result.Status ?? "").Trim().ToLowerInvariant();
        if (status is not (ChannelLimits.ReportSent or ChannelLimits.ReportDryRun or ChannelLimits.ReportFailed))
            status = string.IsNullOrWhiteSpace(result.Error) ? ChannelLimits.ReportSent : ChannelLimits.ReportFailed;
        report.Status = status;
        report.Error = string.IsNullOrWhiteSpace(result.Error) ? null : result.Error.Trim();
        report.CompletedAt = DateTimeOffset.UtcNow;
        await _store.SaveAsync(ChannelLimits.BookingReportsCollection, report.Id, report);
        return (report, null);
    }

    private async Task<bool> IsBookingChannelAsync(string channelId)
    {
        var mapping = await _store.GetAsync<ChannelBookingMapping>(ChannelLimits.BookingMappingCollection, ChannelLimits.BookingMappingKey);
        if (mapping is not null && string.Equals(mapping.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))
            return true;
        var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, channelId);
        return channel is not null
            && string.Equals(ChannelHorizonStandards.NormalizeConnector(channel.Connector), ChannelLimits.BookingConnector, StringComparison.OrdinalIgnoreCase);
    }

    private static ChannelBookingMapping LockPaymentDetails(ChannelBookingMapping mapping)
    {
        mapping.ExchangePaymentDetails = ChannelLimits.ExchangeOtaPaymentDetails;
        mapping.ExchangePaymentDetailsLocked = true;
        return mapping;
    }

    private static string ReportId(string bookingId)
    {
        var chars = bookingId.Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray();
        var id = new string(chars);
        return string.IsNullOrWhiteSpace(id) ? "noshow" : id;
    }

    private static string FirstReference(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return "";
    }

    public async Task<(StandInRequest? Request, string? Error)> QueueStandInAsync(StandInRequest incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();
        if (!ChannelReservationRules.TryStay(incoming.Arrival, incoming.Departure, out _, out _, out var dateError))
            return (null, dateError);
        incoming.ChannelId = string.IsNullOrWhiteSpace(incoming.ChannelId)
            ? ChannelLimits.StandInChannelId
            : incoming.ChannelId.Trim();
        var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, incoming.ChannelId);
        if (channel is null || !channel.Enabled)
            return (null, "channel-missing");

        var reference = string.IsNullOrWhiteSpace(incoming.BookingReference) ? null : incoming.BookingReference.Trim();
        if (reference is not null)
        {
            var existing = await FindStandInByReferenceAsync(incoming.ChannelId, reference);
            if (existing is not null)
                return (existing, null);
            var delivered = await FindDeliveryByReferenceAsync(incoming.ChannelId, reference);
            if (delivered is not null)
            {
                return (new StandInRequest
                {
                    Id = delivered.Id,
                    ChannelId = delivered.ChannelId,
                    BookingReference = delivered.BookingReference,
                    Arrival = delivered.Arrival,
                    Departure = delivered.Departure,
                    LastName = delivered.LastName,
                    FirstName = delivered.FirstName,
                    Email = delivered.Email,
                    Guests = delivered.Guests,
                    OfferId = delivered.OfferId,
                    RoomTypeId = delivered.RoomTypeId,
                    RoomId = delivered.RoomId,
                    Kind = delivered.Kind,
                    Status = ChannelLimits.StatusDelivered,
                    CreatedAt = delivered.ReceivedAt
                }, null);
            }
        }

        return (await _standIn.QueueAsync(incoming), null);
    }

    public async Task<ChannelAgentWork> WorkAsync()
    {
        var allowed = await _feature.AllowedAsync();
        if (!allowed)
            return new ChannelAgentWork { Allowed = false };

        await EnsureReadyAsync();
        var settings = await ReadSettingsAsync();
        var channels = (await _store.ListAsync<ChannelRecord>(ChannelLimits.ChannelsCollection))
            .Where(row => row.Enabled)
            .ToList();
        var queued = new List<StandInRequest>();
        foreach (var channel in channels.Where(row =>
            string.Equals(row.Connector, ChannelLimits.StandInConnector, StringComparison.OrdinalIgnoreCase)))
        {
            queued.AddRange(await _standIn.PullQueuedAsync(channel.Id));
        }

        return new ChannelAgentWork
        {
            Allowed = true,
            AuthMode = settings.AuthMode,
            Channels = channels,
            Queued = queued,
            RoomTypes = (await ListRoomTypesAsync()).ToList(),
            Offers = (await ListOffersAsync()).ToList(),
            Sets = (await ListSetsAsync()).ToList(),
            Availability = (await LiveAvailabilityAsync()).ToList()
        };
    }

    public async Task<ChannelTickResult> TickAsync(string authMode)
    {
        if (!await _feature.AllowedAsync())
        {
            var off = await WriteStateAsync(authMode, "feature-off", 0, "feature-off");
            return new ChannelTickResult { Ok = false, Result = "feature-off", Error = "feature-off", State = off };
        }

        await EnsureReadyAsync();
        var settings = await ReadSettingsAsync();
        var expected = settings.AuthMode;
        if (!string.Equals(authMode, expected, StringComparison.OrdinalIgnoreCase))
        {
            var mismatch = await WriteStateAsync(authMode, "auth-mismatch", 0, "auth-mismatch");
            return new ChannelTickResult { Ok = false, Result = "auth-mismatch", Error = "auth-mismatch", State = mismatch };
        }

        if (expected == ChannelLimits.AuthPat && !await _pats.AllowedAsync())
        {
            var patOff = await WriteStateAsync(authMode, "pat-off", 0, "pat-off");
            return new ChannelTickResult { Ok = false, Result = "pat-off", Error = "pat-off", State = patOff };
        }

        var work = await WorkAsync();
        var delivered = 0;
        foreach (var request in work.Queued)
        {
            var (delivery, error) = await AcceptReservationAsync(FromStandIn(request), request.Id);
            if (delivery is null)
            {
                var failed = await WriteStateAsync(authMode, error ?? "reservation-failed", delivered, error ?? "reservation-failed");
                return new ChannelTickResult { Ok = false, Result = error ?? "reservation-failed", Error = error, Deliveries = delivered, State = failed };
            }

            await _standIn.MarkDeliveredAsync(request);
            delivered++;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var channel in work.Channels)
        {
            channel.LastSyncAt = now;
            await _store.SaveAsync(ChannelLimits.ChannelsCollection, channel.Id, channel);
        }

        await WriteAvailabilitySnapshotsAsync();

        var state = await WriteStateAsync(authMode, "ok", delivered, null);
        return new ChannelTickResult { Ok = true, Result = "ok", Deliveries = delivered, State = state };
    }

    public async Task<IReadOnlyList<ChannelDelivery>> ListDeliveriesAsync()
    {
        if (!await _feature.AllowedAsync())
            return [];
        var rows = await _store.ListAsync<ChannelDelivery>(ChannelLimits.DeliveriesCollection);
        return rows.OrderByDescending(row => row.ReceivedAt).ToList();
    }

    public async Task<IReadOnlyList<ChannelDelivery>> ListReservationsAsync()
        => await ListDeliveriesAsync();

    public async Task<(ChannelDelivery? Delivery, string? Error)> AcceptReservationAsync(
        ChannelIncomingReservation incoming,
        string? deliveryId = null)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var eventName = ChannelReservationRules.NormalizeEvent(incoming.Event);
        incoming.Event = eventName;
        DateOnly arrival = default;
        DateOnly departure = default;
        if (eventName != ChannelLimits.EventCancelled
            || !string.IsNullOrWhiteSpace(incoming.Arrival)
            || !string.IsNullOrWhiteSpace(incoming.Departure))
        {
            if (!ChannelReservationRules.TryStay(incoming.Arrival, incoming.Departure, out arrival, out departure, out var dateError))
                return (null, dateError);
        }

        var channelId = string.IsNullOrWhiteSpace(incoming.ChannelId)
            ? ChannelLimits.StandInChannelId
            : incoming.ChannelId.Trim();
        var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, channelId);
        if (channel is null || !channel.Enabled)
            return (null, "channel-missing");

        var reference = string.IsNullOrWhiteSpace(incoming.BookingReference)
            ? (string.IsNullOrWhiteSpace(incoming.Id) ? Guid.NewGuid().ToString("N")[..8] : incoming.Id.Trim())
            : incoming.BookingReference.Trim();
        var kind = ChannelReservationRules.NormalizeKind(incoming.Kind);
        var guests = incoming.Guests < 1 ? 1 : incoming.Guests;
        var id = string.IsNullOrWhiteSpace(deliveryId)
            ? (string.IsNullOrWhiteSpace(incoming.Id) ? Guid.NewGuid().ToString("N") : incoming.Id.Trim())
            : deliveryId.Trim();

        var stored = await _store.GetAsync<ChannelDelivery>(ChannelLimits.DeliveriesCollection, id);
        if (stored is not null && (!string.IsNullOrWhiteSpace(stored.BookingId)
            || string.Equals(stored.Status, ChannelLimits.StatusCancelled, StringComparison.OrdinalIgnoreCase)))
        {
            stored.Duplicate = true;
            return (stored, null);
        }

        if (eventName == ChannelLimits.EventCancelled)
            return await CancelIncomingAsync(id, channel, reference, incoming, arrival, departure, kind, guests);

        var rooms = RoomsOf(incoming);
        var existingStays = await _bookings.ListExistingAsync(channel.Id, reference);
        if (rooms.Count > 1 || existingStays.Count > 1)
        {
            if (eventName == ChannelLimits.EventModified || existingStays.Count > 0 && eventName == ChannelLimits.EventNew)
            {
                if (eventName == ChannelLimits.EventNew && existingStays.Count > 0)
                {
                    var duplicate = DeliveryFrom(id, channel.Id, reference, incoming, arrival, departure, kind, guests, existingStays[0]);
                    duplicate.Duplicate = true;
                    duplicate.Status = ChannelLimits.StatusDuplicate;
                    await _store.SaveAsync(ChannelLimits.DeliveriesCollection, duplicate.Id, duplicate);
                    return (duplicate, null);
                }

                return await SaveGroupAsync(id, channel, reference, incoming, rooms, kind, existingStays, modify: true);
            }

            return await SaveGroupAsync(id, channel, reference, incoming, rooms, kind, existingStays, modify: false);
        }

        var existingBooking = existingStays.FirstOrDefault() ?? await _bookings.FindExistingAsync(channel.Id, reference);
        if (eventName == ChannelLimits.EventModified && existingBooking?.BookingId is not null)
            return await ModifyIncomingAsync(id, channel, reference, incoming, arrival, departure, kind, guests, existingBooking);

        if (eventName == ChannelLimits.EventNew)
        {
            var existingDelivery = await FindDeliveryByReferenceAsync(channel.Id, reference);
            if (existingDelivery is not null && !string.Equals(existingDelivery.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                return (new ChannelDelivery
                {
                    Id = existingDelivery.Id,
                    ChannelId = existingDelivery.ChannelId,
                    BookingReference = existingDelivery.BookingReference,
                    Arrival = existingDelivery.Arrival,
                    Departure = existingDelivery.Departure,
                    Kind = existingDelivery.Kind,
                    Event = existingDelivery.Event,
                    Status = ChannelLimits.StatusDuplicate,
                    LastName = existingDelivery.LastName,
                    FirstName = existingDelivery.FirstName,
                    Email = existingDelivery.Email,
                    Guests = existingDelivery.Guests,
                    OfferId = existingDelivery.OfferId,
                    RoomTypeId = existingDelivery.RoomTypeId,
                    RoomId = existingDelivery.RoomId,
                    BookingId = existingDelivery.BookingId,
                    ConfirmationCode = existingDelivery.ConfirmationCode,
                    Duplicate = true,
                    Note = existingDelivery.Note,
                    ReceivedAt = existingDelivery.ReceivedAt
                }, null);
            }

            if (existingBooking?.BookingId is not null)
            {
                var duplicate = DeliveryFrom(id, channel.Id, reference, incoming, arrival, departure, kind, guests, existingBooking);
                duplicate.Duplicate = true;
                duplicate.Status = ChannelLimits.StatusDuplicate;
                await _store.SaveAsync(ChannelLimits.DeliveriesCollection, duplicate.Id, duplicate);
                return (duplicate, null);
            }
        }

        var assignment = await AssignRoomAsync(channel, incoming, arrival, departure, guests);
        var confirm = ChannelReservationRules.InstantConfirm(kind, channel.NeedsApproval)
            && !string.IsNullOrWhiteSpace(assignment.RoomId)
            && assignment.Conflict is null;

        var accepted = await _bookings.AcceptAsync(new ChannelBookingAcceptRequest
        {
            ChannelId = channel.Id,
            ChannelName = channel.Name,
            BookingReference = reference,
            Arrival = arrival,
            Departure = departure,
            LastName = string.IsNullOrWhiteSpace(incoming.LastName) ? "Guest" : incoming.LastName.Trim(),
            FirstName = string.IsNullOrWhiteSpace(incoming.FirstName) ? null : incoming.FirstName.Trim(),
            Email = string.IsNullOrWhiteSpace(incoming.Email) ? null : incoming.Email.Trim(),
            Guests = guests,
            RoomId = assignment.RoomId,
            TariffId = assignment.TariffId,
            Confirm = confirm,
            Note = GuestNote(incoming, assignment.Note),
            Event = eventName,
            RoomReference = incoming.Rooms.FirstOrDefault()?.BookingReference
        });

        var delivery = DeliveryFrom(id, channel.Id, reference, incoming, arrival, departure, kind, guests, accepted);
        delivery.OfferId = assignment.OfferId ?? incoming.OfferId;
        delivery.RoomTypeId = assignment.RoomTypeId ?? incoming.RoomTypeId;
        if (assignment.Conflict is not null && string.IsNullOrWhiteSpace(delivery.BookingId))
            delivery.Status = ChannelLimits.StatusConflict;
        else if (assignment.Conflict is not null && delivery.Status != ChannelLimits.StatusConfirmed)
            delivery.Status = ChannelLimits.StatusConflict;
        else if (string.IsNullOrWhiteSpace(delivery.Status) || delivery.Status == ChannelLimits.StatusReceived)
            delivery.Status = string.IsNullOrWhiteSpace(delivery.BookingId)
                ? ChannelLimits.StatusReceived
                : (confirm ? ChannelLimits.StatusConfirmed : ChannelLimits.StatusWaiting);
        if (assignment.Conflict is not null)
            delivery.Note = assignment.Note;
        await _store.SaveAsync(ChannelLimits.DeliveriesCollection, delivery.Id, delivery);
        await WriteAvailabilitySnapshotsAsync();
        return (delivery, null);
    }

    private async Task<(ChannelDelivery? Delivery, string? Error)> ModifyIncomingAsync(
        string id,
        ChannelRecord channel,
        string reference,
        ChannelIncomingReservation incoming,
        DateOnly arrival,
        DateOnly departure,
        string kind,
        int guests,
        ChannelBookingAcceptResult existing)
    {
        if (string.IsNullOrWhiteSpace(incoming.RoomId))
            incoming.RoomId = existing.RoomId;

        var assignment = await AssignRoomAsync(channel, incoming, arrival, departure, guests, existing.BookingId);
        if (assignment.Conflict is not null)
        {
            var kept = DeliveryFrom(id, channel.Id, reference, incoming, arrival, departure, kind, guests, existing);
            kept.Event = ChannelLimits.EventModified;
            kept.Status = ChannelLimits.StatusConflict;
            kept.Note = assignment.Note;
            kept.RoomId = existing.RoomId;
            kept.BookingId = existing.BookingId;
            kept.ConfirmationCode = existing.ConfirmationCode;
            kept.Duplicate = false;
            await _store.SaveAsync(ChannelLimits.DeliveriesCollection, kept.Id, kept);
            return (kept, null);
        }

        var confirm = ChannelReservationRules.InstantConfirm(kind, channel.NeedsApproval)
            && !string.IsNullOrWhiteSpace(assignment.RoomId);
        var updated = await _bookings.UpdateAsync(new ChannelBookingAcceptRequest
        {
            ChannelId = channel.Id,
            ChannelName = channel.Name,
            BookingReference = reference,
            BookingId = existing.BookingId,
            Arrival = arrival,
            Departure = departure,
            LastName = string.IsNullOrWhiteSpace(incoming.LastName) ? "Guest" : incoming.LastName.Trim(),
            FirstName = string.IsNullOrWhiteSpace(incoming.FirstName) ? null : incoming.FirstName.Trim(),
            Email = string.IsNullOrWhiteSpace(incoming.Email) ? null : incoming.Email.Trim(),
            Guests = guests,
            RoomId = assignment.RoomId,
            TariffId = assignment.TariffId,
            Confirm = confirm,
            Note = GuestNote(incoming, assignment.Note),
            Event = ChannelLimits.EventModified
        });

        var delivery = DeliveryFrom(id, channel.Id, reference, incoming, arrival, departure, kind, guests, updated);
        delivery.Event = ChannelLimits.EventModified;
        delivery.OfferId = assignment.OfferId ?? incoming.OfferId;
        delivery.RoomTypeId = assignment.RoomTypeId ?? incoming.RoomTypeId;
        if (updated.Status == ChannelLimits.StatusConflict)
            delivery.Status = ChannelLimits.StatusConflict;
        await _store.SaveAsync(ChannelLimits.DeliveriesCollection, delivery.Id, delivery);
        await WriteAvailabilitySnapshotsAsync();
        return (delivery, null);
    }

    private async Task<(ChannelDelivery? Delivery, string? Error)> CancelIncomingAsync(
        string id,
        ChannelRecord channel,
        string reference,
        ChannelIncomingReservation incoming,
        DateOnly arrival,
        DateOnly departure,
        string kind,
        int guests)
    {
        var groupKey = ChannelReservationRules.GroupKey(incoming.BookingReference, RoomsOf(incoming).FirstOrDefault()?.BookingReference);
        if (string.IsNullOrWhiteSpace(groupKey))
            groupKey = reference;
        var cancelled = await _bookings.CancelAsync(channel.Id, groupKey, GuestNote(incoming, null));
        var delivery = DeliveryFrom(id, channel.Id, reference, incoming, arrival, departure, kind, guests, cancelled);
        delivery.Event = ChannelLimits.EventCancelled;
        delivery.Status = ChannelLimits.StatusCancelled;
        await _store.SaveAsync(ChannelLimits.DeliveriesCollection, delivery.Id, delivery);
        await WriteAvailabilitySnapshotsAsync();
        return (delivery, null);
    }

    private async Task<(ChannelDelivery? Delivery, string? Error)> SaveGroupAsync(
        string id,
        ChannelRecord channel,
        string reference,
        ChannelIncomingReservation incoming,
        IReadOnlyList<ChannelIncomingRoomStay> rooms,
        string kind,
        IReadOnlyList<ChannelBookingAcceptResult> existingStays,
        bool modify)
    {
        var groupKey = ChannelReservationRules.GroupKey(
            string.IsNullOrWhiteSpace(incoming.GroupCode) ? incoming.BookingReference : incoming.GroupCode,
            rooms.FirstOrDefault()?.BookingReference);
        if (string.IsNullOrWhiteSpace(groupKey))
            groupKey = reference;
        var groupName = string.IsNullOrWhiteSpace(incoming.GroupName)
            ? (string.IsNullOrWhiteSpace(incoming.LastName) ? groupKey : incoming.LastName.Trim())
            : incoming.GroupName.Trim();
        await _bookings.EnsureGroupAsync(groupKey, groupName);

        var byIndex = existingStays
            .GroupBy(stay => stay.RoomIndex ?? 1)
            .ToDictionary(group => group.Key, group => group.First());
        string? clientId = existingStays.Select(stay => stay.ClientId).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
        ChannelBookingAcceptResult? first = existingStays.FirstOrDefault();
        var conflict = false;
        var keptIndexes = new HashSet<int>();

        foreach (var room in rooms)
        {
            if (!ChannelReservationRules.TryStay(room.Arrival, room.Departure, out var arrival, out var departure, out var dateError))
                return (null, dateError);

            keptIndexes.Add(room.Index);
            byIndex.TryGetValue(room.Index, out var existing);
            var roomIncoming = new ChannelIncomingReservation
            {
                ChannelId = incoming.ChannelId,
                BookingReference = groupKey,
                Arrival = room.Arrival,
                Departure = room.Departure,
                LastName = incoming.LastName,
                FirstName = incoming.FirstName,
                Email = incoming.Email,
                Phone = incoming.Phone,
                Note = incoming.Note,
                Guests = room.Guests < 1 ? 1 : room.Guests,
                OfferId = room.OfferId ?? incoming.OfferId,
                RoomTypeId = room.RoomTypeId ?? incoming.RoomTypeId,
                RoomId = string.IsNullOrWhiteSpace(room.RoomId) ? existing?.RoomId : room.RoomId,
                Kind = kind,
                Event = incoming.Event
            };
            var assignment = await AssignRoomAsync(
                channel,
                roomIncoming,
                arrival,
                departure,
                roomIncoming.Guests,
                existing?.BookingId);
            if (assignment.Conflict is not null)
            {
                conflict = true;
                if (existing?.BookingId is not null)
                {
                    first ??= existing;
                    continue;
                }
            }

            var request = new ChannelBookingAcceptRequest
            {
                ChannelId = channel.Id,
                ChannelName = channel.Name,
                BookingReference = groupKey,
                BookingId = existing?.BookingId,
                Arrival = arrival,
                Departure = departure,
                LastName = string.IsNullOrWhiteSpace(incoming.LastName) ? "Guest" : incoming.LastName.Trim(),
                FirstName = string.IsNullOrWhiteSpace(incoming.FirstName) ? null : incoming.FirstName.Trim(),
                Email = string.IsNullOrWhiteSpace(incoming.Email) ? null : incoming.Email.Trim(),
                Guests = roomIncoming.Guests,
                RoomId = assignment.Conflict is null ? assignment.RoomId : existing?.RoomId,
                TariffId = assignment.TariffId,
                Confirm = false,
                Note = GuestNote(incoming, assignment.Note),
                Event = incoming.Event,
                GroupCode = groupKey,
                GroupName = groupName,
                RoomIndex = room.Index,
                RoomReference = room.BookingReference,
                ClientId = clientId
            };

            var saved = existing?.BookingId is not null
                ? await _bookings.UpdateAsync(request)
                : await _bookings.AcceptAsync(request);
            clientId ??= saved.ClientId;
            first ??= saved;
            if (saved.Status == ChannelLimits.StatusConflict || string.IsNullOrWhiteSpace(saved.RoomId))
                conflict = true;
        }

        if (modify)
        {
            foreach (var leftover in existingStays.Where(stay => !keptIndexes.Contains(stay.RoomIndex ?? 1)))
            {
                if (!string.IsNullOrWhiteSpace(leftover.BookingId))
                    await _bookings.CancelStayAsync(leftover.BookingId, GuestNote(incoming, "modified"));
            }
        }

        var confirm = ChannelReservationRules.InstantConfirm(kind, channel.NeedsApproval) && !conflict;
        if (confirm)
        {
            var grouped = await _bookings.ConfirmGroupAsync(groupKey);
            if (grouped.Status != ChannelLimits.StatusConfirmed)
                conflict = true;
        }

        first ??= new ChannelBookingAcceptResult { Status = ChannelLimits.StatusConflict, GroupCode = groupKey };
        var arrivalText = rooms[0].Arrival;
        var departureText = rooms[0].Departure;
        ChannelReservationRules.TryStay(arrivalText, departureText, out var groupArrival, out var groupDeparture, out _);
        var delivery = DeliveryFrom(id, channel.Id, groupKey, incoming, groupArrival, groupDeparture, kind, rooms.Sum(room => room.Guests < 1 ? 1 : room.Guests), first);
        delivery.Event = modify ? ChannelLimits.EventModified : ChannelLimits.EventNew;
        delivery.Status = conflict
            ? ChannelLimits.StatusConflict
            : confirm ? ChannelLimits.StatusConfirmed : ChannelLimits.StatusWaiting;
        delivery.Note = conflict ? "One or more rooms in the group could not be assigned." : first.Note;
        await _store.SaveAsync(ChannelLimits.DeliveriesCollection, delivery.Id, delivery);
        await WriteAvailabilitySnapshotsAsync();
        return (delivery, null);
    }

    private static List<ChannelIncomingRoomStay> RoomsOf(ChannelIncomingReservation incoming)
    {
        if (incoming.Rooms is { Count: > 0 })
            return incoming.Rooms.OrderBy(room => room.Index).ToList();
        return
        [
            new ChannelIncomingRoomStay
            {
                Index = 1,
                BookingReference = incoming.BookingReference,
                Arrival = incoming.Arrival,
                Departure = incoming.Departure,
                Guests = incoming.Guests,
                OfferId = incoming.OfferId,
                RoomTypeId = incoming.RoomTypeId,
                RoomId = incoming.RoomId
            }
        ];
    }

    public async Task<ChannelPublicKey?> PublicKeyAsync()
    {
        if (!await _feature.AllowedAsync())
            return null;
        await EnsureReadyAsync();
        var key = await _store.GetAsync<ChannelHotelKey>(ChannelLimits.KeysCollection, ChannelLimits.HotelKeyId);
        return key is null ? null : ChannelKeys.ToPublic(key);
    }

    public async Task<IReadOnlyList<ChannelRoomType>> ListRoomTypesAsync()
    {
        if (!await _feature.AllowedAsync())
            return [];
        var rows = await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection);
        return rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<ChannelOffer>> ListOffersAsync()
    {
        if (!await _feature.AllowedAsync())
            return [];
        var rows = await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection);
        return rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<ChannelRoomRatePlans>> ListRatePlansPerRoomAsync()
    {
        if (!await _feature.AllowedAsync())
            return [];

        var rooms = await _catalog.ListRoomsAsync();
        var tariffs = await _catalog.ListTariffsAsync();
        var rows = new List<ChannelRoomRatePlans>();
        foreach (var room in rooms)
        {
            var assigned = new List<ChannelTariffInfo>();
            foreach (var tariff in tariffs)
            {
                if (await _catalog.TariffAssignedToRoomAsync(tariff.Id, room.Id))
                    assigned.Add(tariff);
            }

            rows.Add(new ChannelRoomRatePlans
            {
                RoomId = room.Id,
                RoomName = room.Name,
                Tariffs = assigned
            });
        }

        return rows;
    }

    public async Task<(ChannelRoomType? RoomType, string? Error)> SaveRoomTypeAsync(ChannelRoomType incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var name = (incoming.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            return (null, "name-required");

        var id = string.IsNullOrWhiteSpace(incoming.Id) ? Guid.NewGuid().ToString("N") : incoming.Id.Trim();
        var existing = await _store.GetAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection, id);
        var roomIds = DistinctIds(incoming.RoomIds);
        foreach (var roomId in roomIds)
        {
            if (await _catalog.GetRoomAsync(roomId) is null)
                return (null, "room-missing");
        }

        var others = await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection);
        foreach (var other in others)
        {
            if (string.Equals(other.Id, id, StringComparison.OrdinalIgnoreCase))
                continue;
            if (other.RoomIds.Any(roomId => roomIds.Contains(roomId, StringComparer.OrdinalIgnoreCase)))
                return (null, "room-in-other-type");
        }

        var offers = (await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection))
            .Where(offer => string.Equals(offer.RoomTypeId, id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (offers.Count > 0 && roomIds.Count == 0)
            return (null, "rooms-required");
        foreach (var offer in offers)
        {
            var assigned = await TariffAssignedToAllRoomsAsync(offer.TariffId, roomIds);
            if (!assigned)
                return (null, "tariff-not-on-rooms");
        }

        int? maxGuests = incoming.MaxGuests;
        if (maxGuests is <= 0)
            maxGuests = null;

        var record = existing ?? new ChannelRoomType { Id = id, CreatedAt = DateTimeOffset.UtcNow };
        record.Name = name;
        record.Description = string.IsNullOrWhiteSpace(incoming.Description) ? null : incoming.Description.Trim();
        record.MaxGuests = maxGuests;
        record.RoomIds = roomIds;
        record.Enabled = incoming.Enabled;
        await _store.SaveAsync(ChannelLimits.RoomTypesCollection, record.Id, record);
        return (record, null);
    }

    public async Task<(bool Ok, string? Error)> DeleteRoomTypeAsync(string id)
    {
        if (!await _feature.AllowedAsync())
            return (false, "feature-off");
        if (string.IsNullOrWhiteSpace(id))
            return (false, "room-type-missing");

        var existing = await _store.GetAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection, id.Trim());
        if (existing is null)
            return (false, "room-type-missing");

        var offers = await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection);
        if (offers.Any(offer => string.Equals(offer.RoomTypeId, existing.Id, StringComparison.OrdinalIgnoreCase)))
            return (false, "room-type-in-use");

        await _store.DeleteAsync(ChannelLimits.RoomTypesCollection, existing.Id);
        return (true, null);
    }

    public async Task<(ChannelOffer? Offer, string? Error)> SaveOfferAsync(ChannelOffer incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var name = (incoming.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            return (null, "name-required");

        var roomTypeId = (incoming.RoomTypeId ?? "").Trim();
        var roomType = string.IsNullOrWhiteSpace(roomTypeId)
            ? null
            : await _store.GetAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection, roomTypeId);
        if (roomType is null)
            return (null, "room-type-missing");
        if (!roomType.Enabled)
            return (null, "room-type-disabled");
        if (roomType.RoomIds.Count == 0)
            return (null, "rooms-required");

        var tariffId = (incoming.TariffId ?? "").Trim();
        var tariff = string.IsNullOrWhiteSpace(tariffId) ? null : await _catalog.GetTariffAsync(tariffId);
        if (tariff is null)
            return (null, "tariff-missing");
        if (!tariff.IsActive)
            return (null, "tariff-inactive");
        if (!ChannelOfferRules.IsDaily(tariff.RateUnit))
            return (null, "tariff-daily-only");
        if (!await TariffAssignedToAllRoomsAsync(tariff.Id, roomType.RoomIds))
            return (null, "tariff-not-on-rooms");

        var id = string.IsNullOrWhiteSpace(incoming.Id) ? Guid.NewGuid().ToString("N") : incoming.Id.Trim();
        var existing = await _store.GetAsync<ChannelOffer>(ChannelLimits.OffersCollection, id);
        var record = existing ?? new ChannelOffer { Id = id, CreatedAt = DateTimeOffset.UtcNow };
        record.Name = name;
        record.RoomTypeId = roomType.Id;
        record.TariffId = tariff.Id;
        record.Enabled = incoming.Enabled;
        await _store.SaveAsync(ChannelLimits.OffersCollection, record.Id, record);
        return (record, null);
    }

    public async Task<(bool Ok, string? Error)> DeleteOfferAsync(string id)
    {
        if (!await _feature.AllowedAsync())
            return (false, "feature-off");
        if (string.IsNullOrWhiteSpace(id))
            return (false, "offer-missing");
        var existing = await _store.GetAsync<ChannelOffer>(ChannelLimits.OffersCollection, id.Trim());
        if (existing is null)
            return (false, "offer-missing");
        var sets = await _store.ListAsync<ChannelSet>(ChannelLimits.SetsCollection);
        if (sets.Any(set => set.OfferIds.Contains(existing.Id, StringComparer.OrdinalIgnoreCase)))
            return (false, "offer-in-use");
        await _store.DeleteAsync(ChannelLimits.OffersCollection, existing.Id);
        return (true, null);
    }

    public async Task<IReadOnlyList<ChannelSet>> ListSetsAsync()
    {
        if (!await _feature.AllowedAsync())
            return [];
        var rows = await _store.ListAsync<ChannelSet>(ChannelLimits.SetsCollection);
        return rows.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<(ChannelSet? Set, string? Error)> SaveSetAsync(ChannelSet incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();

        var name = (incoming.Name ?? "").Trim();
        if (string.IsNullOrWhiteSpace(name))
            return (null, "name-required");

        var channelId = (incoming.ChannelId ?? "").Trim();
        var channel = string.IsNullOrWhiteSpace(channelId)
            ? null
            : await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, channelId);
        if (channel is null)
            return (null, "channel-missing");

        var offerIds = DistinctIds(incoming.OfferIds);
        if (offerIds.Count == 0)
            return (null, "offers-required");
        foreach (var offerId in offerIds)
        {
            var offer = await _store.GetAsync<ChannelOffer>(ChannelLimits.OffersCollection, offerId);
            if (offer is null)
                return (null, "offer-missing");
            var tariff = await _catalog.GetTariffAsync(offer.TariffId);
            if (tariff is null)
                return (null, "tariff-missing");
            if (!ChannelOfferRules.IsDaily(tariff.RateUnit))
                return (null, "tariff-daily-only");
        }

        int? allotment = incoming.Allotment;
        if (allotment is <= 0)
            return (null, "allotment-invalid");

        var id = string.IsNullOrWhiteSpace(incoming.Id) ? Guid.NewGuid().ToString("N") : incoming.Id.Trim();
        var existing = await _store.GetAsync<ChannelSet>(ChannelLimits.SetsCollection, id);
        var record = existing ?? new ChannelSet { Id = id, CreatedAt = DateTimeOffset.UtcNow };
        record.Name = name;
        record.ChannelId = channel.Id;
        record.OfferIds = offerIds;
        record.Enabled = incoming.Enabled;
        record.Closed = incoming.Closed;
        record.Allotment = allotment;
        await _store.SaveAsync(ChannelLimits.SetsCollection, record.Id, record);
        return (record, null);
    }

    public async Task<(bool Ok, string? Error)> DeleteSetAsync(string id)
    {
        if (!await _feature.AllowedAsync())
            return (false, "feature-off");
        if (string.IsNullOrWhiteSpace(id))
            return (false, "set-missing");
        var existing = await _store.GetAsync<ChannelSet>(ChannelLimits.SetsCollection, id.Trim());
        if (existing is null)
            return (false, "set-missing");
        await _store.DeleteAsync(ChannelLimits.SetsCollection, existing.Id);
        return (true, null);
    }

    public async Task<(ChannelAvailabilityResult? Result, string? Error)> AvailabilityAsync(
        string? channelId,
        string? from,
        string? to)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();
        if (!ChannelAvailability.TryRange(from, to, out var start, out var end, out var error))
            return (null, error);

        string? filter = string.IsNullOrWhiteSpace(channelId) ? null : channelId.Trim();
        if (filter is not null)
        {
            var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, filter);
            if (channel is null)
                return (null, "channel-missing");
        }

        return (await ComputeAvailabilityAsync(filter, start, end), null);
    }

    public async Task<IReadOnlyList<ChannelAvailabilitySnapshot>> ListAvailabilitySnapshotsAsync()
    {
        if (!await _feature.AllowedAsync())
            return [];
        var rows = await _store.ListAsync<ChannelAvailabilitySnapshot>(ChannelLimits.AvailabilityCollection);
        return rows.OrderBy(row => row.ChannelId, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<IReadOnlyList<ChannelOfferRateSnapshot>> ListOfferRateSnapshotsAsync()
    {
        if (!await _feature.AllowedAsync())
            return [];

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var settings = await ReadSettingsAsync();
        var currency = await _catalog.CurrencyAsync();
        var seasons = await _catalog.ListTariffSeasonsAsync();
        var types = (await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection))
            .Where(row => row.Enabled)
            .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var offers = (await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection))
            .Where(row => row.Enabled)
            .ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var sets = await _store.ListAsync<ChannelSet>(ChannelLimits.SetsCollection);
        var channels = (await _store.ListAsync<ChannelRecord>(ChannelLimits.ChannelsCollection))
            .Where(row => row.Enabled)
            .ToList();

        var rows = new List<ChannelOfferRateSnapshot>();
        foreach (var channel in channels)
        {
            var until = today.AddDays(ChannelHorizonStandards.ForChannel(channel, settings.AvailabilityHorizonDays));
            var snapshot = new ChannelOfferRateSnapshot
            {
                ChannelId = channel.Id,
                Currency = string.IsNullOrWhiteSpace(currency) ? "EUR" : currency.Trim(),
                NeedsApproval = channel.NeedsApproval,
                From = ChannelDay(today),
                To = ChannelDay(until),
                RoomTypes = types
            };

            var sold = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var set in sets.Where(row => row.Enabled && string.Equals(row.ChannelId, channel.Id, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var offerId in set.OfferIds)
                    sold.Add(offerId);
            }

            foreach (var offerId in sold.OrderBy(id => id, StringComparer.OrdinalIgnoreCase))
            {
                if (!offers.TryGetValue(offerId, out var offer))
                    continue;
                var tariff = await _catalog.GetTariffAsync(offer.TariffId);
                if (tariff is null || !tariff.IsActive || !ChannelOfferRules.IsDaily(tariff.RateUnit))
                    continue;

                var rate = new ChannelOfferRate
                {
                    OfferId = offer.Id,
                    OfferName = offer.Name,
                    RoomTypeId = offer.RoomTypeId,
                    TariffId = tariff.Id,
                    PricePerNight = tariff.PricePerNight,
                    PricePerPerson = tariff.PricePerPerson
                };
                foreach (var night in ChannelAvailability.Nights(today, until))
                {
                    rate.Nights.Add(new ChannelNightRate
                    {
                        Date = ChannelDay(night),
                        Price = ChannelDailyRates.NightPrice(tariff, seasons, night)
                    });
                }

                snapshot.Offers.Add(rate);
            }

            rows.Add(snapshot);
        }

        return rows;
    }

    public async Task<ChannelAgentSettings> ReadSettingsAsync()
    {
        var stored = await _store.GetAsync<ChannelAgentSettings>(ChannelLimits.AgentCollection, ChannelLimits.AgentSettingsKey);
        if (stored is null)
        {
            return new ChannelAgentSettings
            {
                AuthMode = ChannelLimits.AuthServiceAccount,
                HotelUrl = ChannelLimits.DefaultHotelUrl,
                AvailabilityHorizonDays = ChannelLimits.AvailabilityHorizonDays
            };
        }

        if (string.IsNullOrWhiteSpace(stored.AuthMode))
            stored.AuthMode = ChannelLimits.AuthServiceAccount;
        if (string.IsNullOrWhiteSpace(stored.HotelUrl))
            stored.HotelUrl = ChannelLimits.DefaultHotelUrl;
        stored.AvailabilityHorizonDays = ChannelSnapshotHash.ClampHorizon(stored.AvailabilityHorizonDays);
        return stored;
    }

    private async Task<ChannelAgentState> WriteStateAsync(string authMode, string result, int deliveries, string? error)
    {
        var state = new ChannelAgentState
        {
            LastTickAt = DateTimeOffset.UtcNow,
            LastAuthMode = authMode,
            LastResult = result,
            LastDeliveryCount = deliveries,
            LastError = error
        };
        await _store.SaveAsync(ChannelLimits.AgentCollection, ChannelLimits.AgentStateKey, state);
        return state;
    }

    private async Task<bool> TariffAssignedToAllRoomsAsync(string tariffId, IReadOnlyList<string> roomIds)
    {
        if (roomIds.Count == 0)
            return false;
        foreach (var roomId in roomIds)
        {
            if (!await _catalog.TariffAssignedToRoomAsync(tariffId, roomId))
                return false;
        }
        return true;
    }

    private async Task WriteAvailabilitySnapshotsAsync()
    {
        foreach (var snapshot in await LiveAvailabilityAsync())
        {
            var stored = await _store.GetAsync<ChannelAvailabilitySnapshot>(ChannelLimits.AvailabilityCollection, snapshot.ChannelId);
            if (stored is not null
                && string.Equals(stored.Hash, snapshot.Hash, StringComparison.OrdinalIgnoreCase)
                && stored.Version == snapshot.Version)
                continue;
            await _store.SaveAsync(ChannelLimits.AvailabilityCollection, snapshot.ChannelId, snapshot);
        }
    }

    private async Task<IReadOnlyList<ChannelAvailabilitySnapshot>> LiveAvailabilityAsync()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var settings = await ReadSettingsAsync();
        var channels = await _store.ListAsync<ChannelRecord>(ChannelLimits.ChannelsCollection);
        var computedAt = DateTimeOffset.UtcNow;
        var rows = new List<ChannelAvailabilitySnapshot>();
        foreach (var channel in channels)
        {
            var until = today.AddDays(ChannelHorizonStandards.ForChannel(channel, settings.AvailabilityHorizonDays));
            var result = await ComputeAvailabilityAsync(channel.Id, today, until);
            var snapshot = new ChannelAvailabilitySnapshot
            {
                ChannelId = channel.Id,
                From = ChannelDay(today),
                To = ChannelDay(until),
                ComputedAt = computedAt,
                Sets = result.Sets
            };
            snapshot.Hash = ChannelSnapshotHash.Availability(snapshot);
            var stored = await _store.GetAsync<ChannelAvailabilitySnapshot>(ChannelLimits.AvailabilityCollection, snapshot.ChannelId);
            snapshot.Version = stored is null
                ? 1
                : (string.Equals(stored.Hash, snapshot.Hash, StringComparison.OrdinalIgnoreCase)
                    ? Math.Max(stored.Version, 1)
                    : Math.Max(stored.Version, 1) + 1);
            rows.Add(snapshot);
        }

        return rows;
    }

    private async Task<ChannelAvailabilityResult> ComputeAvailabilityAsync(string? channelId, DateOnly from, DateOnly to)
    {
        var rooms = (await _catalog.ListRoomsAsync())
            .ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var stays = await _catalog.ListOccupyingStaysAsync();
        var types = (await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection))
            .ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var offers = (await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection))
            .ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var channels = (await _store.ListAsync<ChannelRecord>(ChannelLimits.ChannelsCollection))
            .ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var sets = await _store.ListAsync<ChannelSet>(ChannelLimits.SetsCollection);

        var result = new ChannelAvailabilityResult
        {
            From = ChannelDay(from),
            To = ChannelDay(to),
            ChannelId = channelId
        };

        foreach (var set in sets.OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (!set.Enabled)
                continue;
            if (channelId is not null && !string.Equals(set.ChannelId, channelId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!channels.TryGetValue(set.ChannelId, out var channel) || !channel.Enabled)
                continue;

            var setRow = new ChannelSetAvailability
            {
                SetId = set.Id,
                SetName = set.Name,
                ChannelId = set.ChannelId,
                Closed = set.Closed,
                Allotment = set.Allotment
            };

            foreach (var offerId in set.OfferIds)
            {
                if (!offers.TryGetValue(offerId, out var offer) || !offer.Enabled)
                    continue;
                if (!types.TryGetValue(offer.RoomTypeId, out var roomType) || !roomType.Enabled)
                    continue;
                var tariff = await _catalog.GetTariffAsync(offer.TariffId);
                if (tariff is null || !tariff.IsActive || !ChannelOfferRules.IsDaily(tariff.RateUnit))
                    continue;

                var offerRow = new ChannelOfferAvailability
                {
                    OfferId = offer.Id,
                    OfferName = offer.Name,
                    RoomTypeId = roomType.Id,
                    TariffId = tariff.Id,
                    RateUnit = ChannelOfferRules.Daily
                };
                foreach (var night in ChannelAvailability.Nights(from, to))
                {
                    var free = ChannelAvailability.FreeRooms(roomType.RoomIds, rooms, stays, night);
                    offerRow.Nights.Add(new ChannelNightAvailability
                    {
                        Date = ChannelDay(night),
                        FreeRooms = free,
                        Published = ChannelAvailability.Published(free, set.Closed, set.Allotment)
                    });
                }

                setRow.Offers.Add(offerRow);
            }

            result.Sets.Add(setRow);
        }

        return result;
    }

    private async Task<StandInRequest?> FindStandInByReferenceAsync(string channelId, string reference)
    {
        var rows = await _store.ListAsync<StandInRequest>(ChannelLimits.StandInCollection);
        return rows.FirstOrDefault(row =>
            string.Equals(row.ChannelId, channelId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(row.BookingReference, reference, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<ChannelDelivery?> FindDeliveryByReferenceAsync(string channelId, string reference)
    {
        var rows = await _store.ListAsync<ChannelDelivery>(ChannelLimits.DeliveriesCollection);
        return rows.FirstOrDefault(row =>
            string.Equals(row.ChannelId, channelId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(row.BookingReference, reference, StringComparison.OrdinalIgnoreCase));
    }

    private static ChannelIncomingReservation FromStandIn(StandInRequest request) => new()
    {
        Id = request.Id,
        ChannelId = request.ChannelId,
        BookingReference = request.BookingReference,
        Arrival = request.Arrival,
        Departure = request.Departure,
        LastName = request.LastName,
        FirstName = request.FirstName,
        Email = request.Email,
        Guests = request.Guests,
        OfferId = request.OfferId,
        RoomTypeId = request.RoomTypeId,
        RoomId = request.RoomId,
        Kind = request.Kind
    };

    private static ChannelDelivery DeliveryFrom(
        string id,
        string channelId,
        string reference,
        ChannelIncomingReservation incoming,
        DateOnly arrival,
        DateOnly departure,
        string kind,
        int guests,
        ChannelBookingAcceptResult accepted)
        => new()
        {
            Id = id,
            ChannelId = channelId,
            BookingReference = reference,
            Arrival = ChannelDay(arrival),
            Departure = ChannelDay(departure),
            Kind = kind,
            Event = ChannelReservationRules.NormalizeEvent(incoming.Event),
            Status = string.IsNullOrWhiteSpace(accepted.Status) ? ChannelLimits.StatusWaiting : accepted.Status,
            LastName = incoming.LastName,
            FirstName = incoming.FirstName,
            Email = incoming.Email,
            Guests = guests,
            OfferId = incoming.OfferId,
            RoomTypeId = incoming.RoomTypeId,
            RoomId = accepted.RoomId,
            BookingId = accepted.BookingId,
            ConfirmationCode = accepted.ConfirmationCode,
            Duplicate = accepted.Duplicate,
            Note = accepted.Note,
            ReceivedAt = DateTimeOffset.UtcNow
        };

    private async Task<RoomAssignment> AssignRoomAsync(
        ChannelRecord channel,
        ChannelIncomingReservation incoming,
        DateOnly arrival,
        DateOnly departure,
        int guests,
        string? exceptBookingId = null)
    {
        var assignment = new RoomAssignment();
        var sets = (await _store.ListAsync<ChannelSet>(ChannelLimits.SetsCollection))
            .Where(set => set.Enabled && string.Equals(set.ChannelId, channel.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var offers = (await _store.ListAsync<ChannelOffer>(ChannelLimits.OffersCollection))
            .ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var types = (await _store.ListAsync<ChannelRoomType>(ChannelLimits.RoomTypesCollection))
            .ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);

        ChannelOffer? offer = null;
        ChannelSet? set = null;
        if (!string.IsNullOrWhiteSpace(incoming.OfferId) && offers.TryGetValue(incoming.OfferId.Trim(), out var named))
        {
            offer = named;
            set = sets.FirstOrDefault(row => row.OfferIds.Contains(named.Id, StringComparer.OrdinalIgnoreCase));
        }
        else if (!string.IsNullOrWhiteSpace(incoming.RoomTypeId))
        {
            foreach (var candidateSet in sets)
            {
                foreach (var offerId in candidateSet.OfferIds)
                {
                    if (!offers.TryGetValue(offerId, out var candidate) || !candidate.Enabled)
                        continue;
                    if (!string.Equals(candidate.RoomTypeId, incoming.RoomTypeId.Trim(), StringComparison.OrdinalIgnoreCase))
                        continue;
                    offer = candidate;
                    set = candidateSet;
                    break;
                }

                if (offer is not null)
                    break;
            }
        }
        else
        {
            foreach (var candidateSet in sets)
            {
                foreach (var offerId in candidateSet.OfferIds)
                {
                    if (!offers.TryGetValue(offerId, out var candidate) || !candidate.Enabled)
                        continue;
                    offer = candidate;
                    set = candidateSet;
                    break;
                }

                if (offer is not null)
                    break;
            }
        }

        if (offer is null || !offer.Enabled)
        {
            assignment.Conflict = "offer-missing";
            assignment.Note = "No Daily offer on this channel matches the reservation.";
            return assignment;
        }

        assignment.OfferId = offer.Id;
        assignment.TariffId = offer.TariffId;
        assignment.RoomTypeId = offer.RoomTypeId;

        if (set is null)
        {
            assignment.Conflict = "offer-not-sold";
            assignment.Note = "The offer is not in an open set for this channel.";
            return assignment;
        }

        if (set.Closed)
        {
            assignment.Conflict = "set-closed";
            assignment.Note = "The channel set is closed. The reservation waits on Received.";
            return assignment;
        }

        if (!types.TryGetValue(offer.RoomTypeId, out var roomType) || !roomType.Enabled || roomType.RoomIds.Count == 0)
        {
            assignment.Conflict = "room-type-missing";
            assignment.Note = "The room type for this offer is missing. The reservation waits on Received.";
            return assignment;
        }

        if (roomType.MaxGuests is > 0 && guests > roomType.MaxGuests)
        {
            assignment.Conflict = "guests-over-max";
            assignment.Note = "The guest count is above the room type. The reservation waits on Received.";
            return assignment;
        }

        var rooms = (await _catalog.ListRoomsAsync()).ToDictionary(row => row.Id, StringComparer.OrdinalIgnoreCase);
        var stays = await _catalog.ListOccupyingStaysAsync();
        if (!string.IsNullOrWhiteSpace(exceptBookingId))
        {
            stays = stays
                .Where(stay => !string.Equals(stay.BookingId, exceptBookingId, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        if (set.Allotment is > 0
            && ChannelReservationRules.OccupiedOnBusiestNight(roomType.RoomIds, stays, arrival, departure) >= set.Allotment)
        {
            assignment.Conflict = "allotment";
            assignment.Note = "The channel allotment is already used. The reservation waits on Received.";
            return assignment;
        }

        var roomId = ChannelReservationRules.PickRoom(
            roomType.RoomIds,
            rooms,
            stays,
            arrival,
            departure,
            incoming.RoomId);
        if (roomId is null)
        {
            assignment.Conflict = "no-room";
            assignment.Note = "No free room of this type is left. The reservation waits on Received.";
            return assignment;
        }

        assignment.RoomId = roomId;
        return assignment;
    }

    private sealed class RoomAssignment
    {
        public string? OfferId { get; set; }
        public string? RoomTypeId { get; set; }
        public string? TariffId { get; set; }
        public string? RoomId { get; set; }
        public string? Conflict { get; set; }
        public string? Note { get; set; }
    }

    private static string ChannelDay(DateOnly day) => day.ToString("yyyy-MM-dd");

    private static string? GuestNote(ChannelIncomingReservation incoming, string? assignmentNote)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(incoming.Note))
            parts.Add(incoming.Note.Trim());
        if (!string.IsNullOrWhiteSpace(incoming.Phone))
            parts.Add("Phone: " + incoming.Phone.Trim());
        if (!string.IsNullOrWhiteSpace(assignmentNote))
            parts.Add(assignmentNote.Trim());
        return parts.Count == 0 ? assignmentNote : string.Join(" ", parts);
    }

    private static Dictionary<string, string> CleanMap(Dictionary<string, string>? incoming)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (incoming is null)
            return map;
        foreach (var pair in incoming)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || string.IsNullOrWhiteSpace(pair.Value))
                continue;
            map[pair.Key.Trim()] = pair.Value.Trim();
        }
        return map;
    }

    private static List<string> DistinctIds(IEnumerable<string>? ids)
    {
        var next = new List<string>();
        if (ids is null)
            return next;
        foreach (var id in ids)
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var value = id.Trim();
            if (!next.Contains(value, StringComparer.OrdinalIgnoreCase))
                next.Add(value);
        }
        return next;
    }
}
