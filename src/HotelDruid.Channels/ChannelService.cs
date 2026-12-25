namespace HotelDruid.Channels;

public sealed class ChannelService
{
    private readonly ChannelFileStore _store;
    private readonly IChannelFeatureSwitch _feature;
    private readonly IChannelPatSwitch _pats;
    private readonly StandInConnector _standIn;

    public ChannelService(
        ChannelFileStore store,
        IChannelFeatureSwitch feature,
        IChannelPatSwitch pats,
        StandInConnector standIn)
    {
        _store = store;
        _feature = feature;
        _pats = pats;
        _standIn = standIn;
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
            Queued = queued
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
}
