namespace HotelDruid.Channels;

public sealed class ChannelService
{
    private readonly ChannelFileStore _store;
    private readonly IChannelFeatureSwitch _feature;
    private readonly IChannelPatSwitch _pats;
    private readonly StandInConnector _standIn;
    private readonly IChannelHotelCatalog _catalog;

    public ChannelService(
        ChannelFileStore store,
        IChannelFeatureSwitch feature,
        IChannelPatSwitch pats,
        StandInConnector standIn,
        IChannelHotelCatalog catalog)
    {
        _store = store;
        _feature = feature;
        _pats = pats;
        _standIn = standIn;
        _catalog = catalog;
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

        var settings = new ChannelAgentSettings
        {
            AuthMode = mode,
            HotelUrl = string.IsNullOrWhiteSpace(incoming.HotelUrl)
                ? ChannelLimits.DefaultHotelUrl
                : incoming.HotelUrl.Trim().TrimEnd('/'),
            PatPath = string.IsNullOrWhiteSpace(incoming.PatPath) ? null : incoming.PatPath.Trim()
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
        record.Connector = string.IsNullOrWhiteSpace(incoming.Connector)
            ? ChannelLimits.StandInConnector
            : incoming.Connector.Trim();
        if (!string.Equals(record.Connector, ChannelLimits.StandInConnector, StringComparison.OrdinalIgnoreCase))
            return (null, "connector-stand-in-only");
        record.Enabled = incoming.Enabled;
        record.NeedsApproval = incoming.NeedsApproval;
        await _store.SaveAsync(ChannelLimits.ChannelsCollection, record.Id, record);
        return (record, null);
    }

    public async Task<(StandInRequest? Request, string? Error)> QueueStandInAsync(StandInRequest incoming)
    {
        if (!await _feature.AllowedAsync())
            return (null, "feature-off");
        await EnsureReadyAsync();
        if (string.IsNullOrWhiteSpace(incoming.Arrival) || string.IsNullOrWhiteSpace(incoming.Departure))
            return (null, "dates-required");
        incoming.ChannelId = string.IsNullOrWhiteSpace(incoming.ChannelId)
            ? ChannelLimits.StandInChannelId
            : incoming.ChannelId.Trim();
        var channel = await _store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, incoming.ChannelId);
        if (channel is null || !channel.Enabled)
            return (null, "channel-missing");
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
            var delivery = new ChannelDelivery
            {
                Id = request.Id,
                ChannelId = request.ChannelId,
                BookingReference = request.BookingReference,
                Arrival = request.Arrival,
                Departure = request.Departure,
                Kind = request.Kind,
                Status = "received",
                LastName = request.LastName,
                FirstName = request.FirstName,
                Email = request.Email,
                ReceivedAt = DateTimeOffset.UtcNow
            };
            await _store.SaveAsync(ChannelLimits.DeliveriesCollection, delivery.Id, delivery);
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

    public async Task<ChannelAgentSettings> ReadSettingsAsync()
    {
        var stored = await _store.GetAsync<ChannelAgentSettings>(ChannelLimits.AgentCollection, ChannelLimits.AgentSettingsKey);
        if (stored is null)
        {
            return new ChannelAgentSettings
            {
                AuthMode = ChannelLimits.AuthServiceAccount,
                HotelUrl = ChannelLimits.DefaultHotelUrl
            };
        }

        if (string.IsNullOrWhiteSpace(stored.AuthMode))
            stored.AuthMode = ChannelLimits.AuthServiceAccount;
        if (string.IsNullOrWhiteSpace(stored.HotelUrl))
            stored.HotelUrl = ChannelLimits.DefaultHotelUrl;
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
            await _store.SaveAsync(ChannelLimits.AvailabilityCollection, snapshot.ChannelId, snapshot);
    }

    private async Task<IReadOnlyList<ChannelAvailabilitySnapshot>> LiveAvailabilityAsync()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var until = today.AddDays(ChannelLimits.AvailabilityHorizonDays);
        var channels = await _store.ListAsync<ChannelRecord>(ChannelLimits.ChannelsCollection);
        var computedAt = DateTimeOffset.UtcNow;
        var rows = new List<ChannelAvailabilitySnapshot>();
        foreach (var channel in channels)
        {
            var result = await ComputeAvailabilityAsync(channel.Id, today, until);
            rows.Add(new ChannelAvailabilitySnapshot
            {
                ChannelId = channel.Id,
                From = ChannelDay(today),
                To = ChannelDay(until),
                ComputedAt = computedAt,
                Sets = result.Sets
            });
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

    private static string ChannelDay(DateOnly day) => day.ToString("yyyy-MM-dd");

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
