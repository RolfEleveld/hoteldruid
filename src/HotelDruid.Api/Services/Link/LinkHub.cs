using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services.Link;

/// <summary>
/// Moves hotel records between a publisher and the desks that call it.
/// The publisher orders the feed. A subscriber treats its own transaction coming back as the acknowledgement.
/// </summary>
public sealed partial class LinkHub
{
    private static readonly HashSet<string> Replicated = new(StringComparer.Ordinal)
    {
        "rooms", "bookings", "clients", "money_history"
    };

    private static readonly JsonSerializerOptions BodyJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly LinkSettingsStore _settings;
    private readonly LinkJournal _journal;
    private readonly IServiceProvider _services;
    private readonly ILogger<LinkHub> _logger;
    private readonly HttpClient _http;
    private readonly object _countGate = new();
    private readonly SemaphoreSlim _subscriberGate = new(1, 1);
    private readonly Queue<DateTimeOffset> _sent = new();
    private readonly Queue<DateTimeOffset> _received = new();
    private TaskCompletionSource<long> _pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private DateTimeOffset? _lastContact;
    private DateTimeOffset? _lastCycleFinished;
    private string? _lastError;

    public LinkHub(LinkSettingsStore settings, LinkJournal journal, IServiceProvider services, ILogger<LinkHub> logger)
    {
        _settings = settings;
        _journal = journal;
        _services = services;
        _logger = logger;
        _http = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.GZip })
        {
            Timeout = TimeSpan.FromSeconds(40)
        };
    }

    public async Task NoteDocumentAsync(string collection, string id, string kind, object? document, string? indexKey = null)
    {
        if (LinkApply.Active || !Replicated.Contains(collection))
            return;
        try
        {
            var settings = await _settings.ReadAsync();
            if (!settings.Enabled || settings.Role is not ("publisher" or "subscriber"))
                return;

            var (scope, house) = await ScopeForAsync(collection, document);
            var envelope = NewEnvelope(settings, kind, scope, house);
            envelope.Collection = collection;
            envelope.DocumentId = id;
            envelope.IndexKey = indexKey;
            if (document is not null && kind != "delete")
                envelope.Body = JsonSerializer.Serialize(document, BodyJson);
            await PublishOrQueueAsync(settings, envelope);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _logger.LogWarning(ex, "Link did not queue {Collection}/{Id}", collection, id);
        }
    }

    public async Task NoteLedgerAsync(DateTime date, LedgerEntry entry)
    {
        if (LinkApply.Active || entry.Id is null)
            return;
        try
        {
            var settings = await _settings.ReadAsync();
            if (!settings.Enabled || settings.Role is not ("publisher" or "subscriber"))
                return;

            var (scope, house) = await ScopeForBookingAsync(entry.BookingId);
            var envelope = NewEnvelope(settings, "ledger", scope, house);
            envelope.DocumentId = entry.Id;
            envelope.LedgerDate = date.ToString("yyyy-MM-dd");
            envelope.Body = JsonSerializer.Serialize(entry, BodyJson);
            await PublishOrQueueAsync(settings, envelope);
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _logger.LogWarning(ex, "Link did not queue ledger {Id}", entry.Id);
        }
    }

    public async Task NoteLogAsync(string? source, string? text)
    {
        var settings = await _settings.ReadAsync();
        if (!settings.Enabled || settings.Role is not ("publisher" or "subscriber"))
            throw new InvalidOperationException("The link is off.");
        var envelope = NewEnvelope(settings, "log", "shared", null);
        envelope.Body = JsonSerializer.Serialize(new LinkLogLine { Source = source, Text = text }, BodyJson);
        await PublishOrQueueAsync(settings, envelope);
        if (settings.Role == "publisher")
            await _journal.FileSiemAsync(envelope);
    }

    public async Task<IReadOnlyList<LinkEnvelope>> AcceptPushAsync(IReadOnlyList<LinkEnvelope> batch)
    {
        var accepted = new List<LinkEnvelope>(batch.Count);
        foreach (var incoming in batch)
        {
            if (string.IsNullOrWhiteSpace(incoming.TxId) || string.IsNullOrWhiteSpace(incoming.Origin))
                continue;
            var existing = await _journal.FindCommitAsync(incoming.Origin, incoming.TxId);
            if (existing is not null)
            {
                accepted.Add(existing);
                continue;
            }

            var refusal = await RefuseAsync(incoming);
            if (refusal is not null)
            {
                var resolution = new LinkEnvelope
                {
                    TxId = incoming.TxId,
                    Origin = incoming.Origin,
                    Kind = "resolution",
                    Scope = incoming.Scope,
                    House = incoming.House,
                    Collection = incoming.Collection,
                    DocumentId = incoming.DocumentId,
                    RefOrigin = incoming.Origin,
                    RefTx = incoming.TxId,
                    Accepted = false,
                    Reason = refusal.Value.Reason,
                    WinnerId = refusal.Value.WinnerId,
                    At = DateTimeOffset.UtcNow
                };
                var stored = await _journal.AppendAsync(resolution);
                await _journal.AddConflictAsync(ToConflict(stored));
                Pulse(stored.Seq);
                accepted.Add(stored);
                _logger.LogInformation("Link refused {Origin}/{Tx}: {Reason}", incoming.Origin, incoming.TxId, refusal.Value.Reason);
                continue;
            }

            if (incoming.Kind == "log")
            {
                var logged = await _journal.AppendAsync(incoming);
                await _journal.FileSiemAsync(logged);
                Pulse(logged.Seq);
                accepted.Add(logged);
                continue;
            }

            await ApplyAsync(incoming);
            var committed = await _journal.AppendAsync(incoming);
            Pulse(committed.Seq);
            accepted.Add(committed);
        }

        return accepted;
    }

    public async Task RewindStandbyAsync()
    {
        await _subscriberGate.WaitAsync();
        try
        {
            await _journal.WriteCursorAsync(0);
        }
        finally
        {
            _subscriberGate.Release();
        }
    }

    public async Task PromoteAsync()
    {
        var settings = await _settings.ReadAsync();
        if (!settings.Enabled || settings.Role != "subscriber" || !settings.Standby)
            throw new InvalidOperationException("Only a hot standby can take over.");
        var head = await _journal.HeadAsync();
        var cursor = await _journal.ReadCursorAsync();
        var upstream = await _journal.ReadUpstreamAsync();
        if (cursor != head || upstream > head)
            throw new InvalidOperationException("This standby is still copying the feed.");
        settings.Role = "publisher";
        settings.Standby = false;
        await _feedApplyGate.WaitAsync();
        try
        {
            await _settings.WriteAsync(settings);
            InvalidateFeedRequests();
        }
        finally
        {
            _feedApplyGate.Release();
        }
    }

    public async Task TouchAsync(string? nodeId, long? sequence = null)
    {
        if (!string.IsNullOrWhiteSpace(nodeId))
            await _journal.TouchPeerAsync(nodeId, sequence);
    }

    public async Task<LinkFeedPage> ReadFeedAsync(long after, IReadOnlyCollection<string> houses, string? node, string? view = null, int limit = 200)
    {
        var head = await _journal.HeadAsync();
        var raw = await _journal.ReadAfterAsync(after, 500);
        var phone = string.Equals(view, "phone", StringComparison.OrdinalIgnoreCase);
        var kept = phone ? await PhoneKeepAsync(houses) : default;
        var today = phone ? await HotelTodayAsync() : default;
        var visible = new List<LinkEnvelope>();
        foreach (var entry in raw)
        {
            if (visible.Count >= limit)
                break;
            if (PhoneVisible(entry, houses, node, phone, kept.Bookings, today))
                visible.Add(entry);
        }
        long covered;
        if (visible.Count == limit && visible.Count > 0)
            covered = visible[^1].Seq;
        else if (raw.Count >= 500 && raw.Count > 0)
            covered = raw[^1].Seq;
        else
            covered = head;
        return new LinkFeedPage { Head = head, Covered = covered, Entries = visible };
    }

    public async Task WaitForFeedAsync(long after, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (await _journal.HeadAsync() > after || wait <= TimeSpan.Zero)
            return;
        var pulse = _pulse;
        await Task.WhenAny(pulse.Task, Task.Delay(wait, cancellationToken));
    }

    public async Task SyncAsync(CancellationToken cancellationToken)
    {
        var settings = await _settings.ReadAsync();
        if (!settings.Enabled || settings.Role != "subscriber")
            return;
        await _subscriberGate.WaitAsync(cancellationToken);
        try
        {
            // A queued cycle must use the connection that is configured now.
            settings = await _settings.ReadAsync();
            if (!settings.Enabled || settings.Role != "subscriber")
                return;
            await HeartbeatAsync(settings, cancellationToken);
            await PushDueAsync(settings, cancellationToken);
            await OfferHistoryAsync(settings, cancellationToken);
            settings = await _settings.ReadAsync();
            if (!settings.Enabled || settings.Role != "subscriber")
                return;
            await PreparePhoneAsync(settings, cancellationToken);
            await PullAsync(settings, waitSeconds: 0, cancellationToken);
            settings = await _settings.ReadAsync();
            await TrimPhoneAsync(settings, cancellationToken);
            _lastContact = DateTimeOffset.UtcNow;
            _lastError = null;
        }
        catch (Exception ex)
        {
            _lastContact = null;
            _lastError = ex.Message;
            _logger.LogWarning(ex, "Link sync failed for {Node}", settings.NodeId);
            throw;
        }
        finally
        {
            _subscriberGate.Release();
        }
    }

    public async Task RunSubscriberOnceAsync(CancellationToken cancellationToken)
    {
        var settings = await _settings.ReadAsync();
        if (!settings.Enabled || settings.Role != "subscriber")
            return;
        await _subscriberGate.WaitAsync(cancellationToken);
        try
        {
            // A queued cycle must use the connection that is configured now.
            settings = await _settings.ReadAsync();
            if (!settings.Enabled || settings.Role != "subscriber")
                return;
            await HeartbeatAsync(settings, cancellationToken);
            await PushDueAsync(settings, cancellationToken);
            await OfferHistoryAsync(settings, cancellationToken);
            settings = await _settings.ReadAsync();
            if (!settings.Enabled || settings.Role != "subscriber")
                return;
            await PreparePhoneAsync(settings, cancellationToken);
            var wait = HistoryBusy ? 0 : Math.Min(20, Math.Max(1, settings.PollSeconds));
            await PullAsync(settings, wait, cancellationToken);
            settings = await _settings.ReadAsync();
            await TrimPhoneAsync(settings, cancellationToken);
            _lastContact = DateTimeOffset.UtcNow;
            _lastError = null;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            _logger.LogWarning(ex, "Link subscriber {Node} could not reach the publisher", settings.NodeId);
        }
        finally
        {
            _lastCycleFinished = DateTimeOffset.UtcNow;
            _subscriberGate.Release();
        }
    }

    public async Task<LinkStatus> StatusAsync()
    {
        var settings = await _settings.ReadAsync();
        var now = DateTimeOffset.UtcNow;
        var window = TimeSpan.FromSeconds(Math.Max(5, settings.AliveWindowSeconds));
        var peers = await _journal.ReadPeersAsync();
        var subscribers = peers
            .Select(pair => new LinkPeer
            {
                NodeId = pair.Key,
                LastSeen = pair.Value.LastSeen,
                Sequence = pair.Value.Sequence,
                Alive = now - pair.Value.LastSeen <= window
            })
            .OrderBy(peer => peer.NodeId, StringComparer.Ordinal)
            .ToList();
        var sent = Count(_sent, now);
        var received = Count(_received, now);
        var reachable = settings.Role == "publisher" || (_lastContact is not null && now - _lastContact.Value <= window);
        var tone = Tone(settings, subscribers, reachable, sent + received);
        var history = await _journal.ReadHistoryAsync();
        return new LinkStatus
        {
            Enabled = settings.Enabled,
            Role = settings.Role,
            NodeId = settings.NodeId,
            Tone = tone,
            PublisherReachable = reachable,
            Subscribers = subscribers,
            SentLastMinute = sent,
            ReceivedLastMinute = received,
            Pending = (await _journal.ListOutboxAsync()).Count,
            Standby = settings.Standby,
            UpstreamHead = await _journal.ReadUpstreamAsync(),
            Head = await _journal.HeadAsync(),
            Cursor = await _journal.ReadCursorAsync(),
            LastDataAt = await _journal.ReadLastDataAsync(),
            SubscriberBusy = _subscriberGate.CurrentCount == 0,
            LastCycleFinishedAt = _lastCycleFinished,
            LastError = _lastError,
            Conflicts = await _journal.ReadConflictsAsync(),
            History = HistoryTone(settings, history),
            HistoryOffered = history.Offered
        };
    }

    public static bool TokenMatches(string expected, string? presented)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(presented))
            return false;
        var left = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        var right = SHA256.HashData(Encoding.UTF8.GetBytes(presented));
        return CryptographicOperations.FixedTimeEquals(left, right);
    }

    private async Task PublishOrQueueAsync(LinkSettings settings, LinkEnvelope envelope)
    {
        if (settings.Role == "publisher")
        {
            var stored = await _journal.AppendAsync(envelope);
            Pulse(stored.Seq);
            Note(_sent, 1);
            return;
        }

        await _journal.SaveOutboxAsync(new LinkOutboxItem { Envelope = envelope });
    }

    private async Task PushDueAsync(LinkSettings settings, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromSeconds(settings.AckTimeoutSeconds);
        var due = (await _journal.ListOutboxAsync())
            .Where(item => item.LastAttemptAt is null || now - item.LastAttemptAt.Value >= timeout)
            .Take(100)
            .ToList();
        if (due.Count == 0)
            return;

        List<LinkEnvelope> echoed;
        try
        {
            echoed = await PostAsync<List<LinkEnvelope>>(settings, "/api/link/push", due.Select(item => item.Envelope).ToList(), cancellationToken)
                ?? new List<LinkEnvelope>();
        }
        catch
        {
            throw;
        }

        Note(_sent, due.Count);
        Note(_received, echoed.Count);
        foreach (var entry in echoed)
            await ProcessAsync(entry, settings);

        var echoedIds = echoed.Select(entry => entry.TxId).ToHashSet(StringComparer.Ordinal);
        foreach (var item in due)
        {
            if (echoedIds.Contains(item.Envelope.TxId))
                continue;
            item.LastAttemptAt = now;
            await _journal.SaveOutboxAsync(item);
        }
    }

    // Serialize feed application with settings changes, without holding the gate
    // during network requests. A saved settings change is therefore a barrier:
    // once it returns, no response from the previous connection can change data.
    private readonly SemaphoreSlim _feedApplyGate = new(1, 1);
    private readonly object _feedCancellationLock = new();
    private readonly HashSet<CancellationTokenSource> _feedRequests = new();
    private long _feedVersion;

    public async Task<(LinkSettings Previous, LinkSettings Saved)> SaveSettingsAsync(LinkSettings request)
    {
        await _feedApplyGate.WaitAsync();
        try
        {
            var previous = await _settings.ReadAsync();
            var saved = await _settings.WriteAsync(request);
            if (!SameFeedConnection(previous, saved))
                InvalidateFeedRequests();
            await NoteViewChangeAsync(previous, saved);
            return (previous, saved);
        }
        finally
        {
            _feedApplyGate.Release();
        }
    }

    private void InvalidateFeedRequests()
    {
        _feedVersion++;
        lock (_feedCancellationLock)
        {
            foreach (var request in _feedRequests)
                request.Cancel();
        }
    }

    private static bool SameFeedConnection(LinkSettings a, LinkSettings b)
        => a.Enabled == b.Enabled
           && string.Equals(a.Role, b.Role, StringComparison.OrdinalIgnoreCase)
           && string.Equals(a.NodeId, b.NodeId, StringComparison.Ordinal)
           && string.Equals(a.PublisherUrl, b.PublisherUrl, StringComparison.Ordinal)
           && string.Equals(a.Token, b.Token, StringComparison.Ordinal)
           && a.Standby == b.Standby
           && string.Equals(a.View, b.View, StringComparison.OrdinalIgnoreCase)
           && a.Houses.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(b.Houses);

    private async Task<LinkFeedPage?> FetchFeedAsync(LinkSettings settings, string path, long version, CancellationToken cancellationToken)
    {
        using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await _feedApplyGate.WaitAsync(cancellationToken);
        try
        {
            if (version != _feedVersion)
                return null;
            lock (_feedCancellationLock)
                _feedRequests.Add(request);
        }
        finally
        {
            _feedApplyGate.Release();
        }

        try
        {
            return await GetAsync<LinkFeedPage>(settings, path, request.Token) ?? new LinkFeedPage();
        }
        catch (Exception) when (request.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (_feedCancellationLock)
                _feedRequests.Remove(request);
        }
    }

    private async Task PullAsync(LinkSettings settings, int waitSeconds, CancellationToken cancellationToken)
    {
        long version;
        await _feedApplyGate.WaitAsync(cancellationToken);
        try
        {
            settings = await _settings.ReadAsync();
            version = _feedVersion;
        }
        finally
        {
            _feedApplyGate.Release();
        }

        if (!settings.Enabled || settings.Role != "subscriber")
            return;

        var cursor = await _journal.ReadCursorAsync();
        var houses = string.Join(',', settings.Houses);
        var path = $"/api/link/feed?after={cursor}&houses={Uri.EscapeDataString(houses)}&node={Uri.EscapeDataString(settings.NodeId)}&view={Uri.EscapeDataString(settings.View)}&wait={waitSeconds}";
        var page = await FetchFeedAsync(settings, path, version, cancellationToken);
        if (page is null)
            return;

        await _feedApplyGate.WaitAsync();
        try
        {
            var current = await _settings.ReadAsync();
            if (version != _feedVersion || !SameFeedConnection(current, settings))
            {
                // The desk disconnected or changed its connection or view while
                // this poll was open. Leave the cursor unchanged for the next poll.
                return;
            }

            Note(_received, page.Entries.Count);
            await _journal.NoteUpstreamAsync(page.Head);
            foreach (var entry in page.Entries.OrderBy(item => item.Seq))
            {
                if (entry.Seq <= cursor)
                    continue;
                if (settings.Standby)
                    await _journal.MirrorAsync(entry);
                await ProcessAsync(entry, settings);
                cursor = entry.Seq;
                await _journal.WriteCursorAsync(cursor);
            }

            if (!settings.Standby && page.Covered > cursor)
                await _journal.WriteCursorAsync(page.Covered);
        }
        finally
        {
            _feedApplyGate.Release();
        }

        if (settings.Standby && !await CatchUpStandbyAsync(settings, version, cancellationToken))
            return;

        await _feedApplyGate.WaitAsync();
        try
        {
            if (version != _feedVersion)
                return;
            if (page.Entries.Count > 0)
                await _journal.NoteDataAsync();
        }
        finally
        {
            _feedApplyGate.Release();
        }
        await HeartbeatAsync(settings, cancellationToken);
    }

    private async Task<bool> CatchUpStandbyAsync(LinkSettings settings, long version, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 8; attempt++)
        {
            var head = await _journal.HeadAsync();
            var cursor = await _journal.ReadCursorAsync();
            var upstream = await _journal.ReadUpstreamAsync();
            if (cursor >= head && cursor >= upstream)
                return true;

            var houses = string.Join(',', settings.Houses);
            var path = $"/api/link/feed?after={cursor}&houses={Uri.EscapeDataString(houses)}&node={Uri.EscapeDataString(settings.NodeId)}&view={Uri.EscapeDataString(settings.View)}&wait=0";
            var page = await FetchFeedAsync(settings, path, version, cancellationToken);
            if (page is null)
                return false;
            await _feedApplyGate.WaitAsync();
            try
            {
                if (version != _feedVersion)
                    return false;
                await _journal.NoteUpstreamAsync(page.Head);
                var moved = false;
                foreach (var entry in page.Entries.OrderBy(item => item.Seq))
                {
                    if (entry.Seq <= cursor)
                        continue;
                    await _journal.MirrorAsync(entry);
                    await ProcessAsync(entry, settings);
                    cursor = entry.Seq;
                    await _journal.WriteCursorAsync(cursor);
                    moved = true;
                }

                if (!moved)
                    return true;
            }
            finally
            {
                _feedApplyGate.Release();
            }
        }
        return true;
    }

    private async Task HeartbeatAsync(LinkSettings settings, CancellationToken cancellationToken)
    {
        var cursor = await _journal.ReadCursorAsync();
        await PostAsync<LinkPeer>(settings, "/api/link/heartbeat", new LinkPeer { NodeId = settings.NodeId, Sequence = cursor }, cancellationToken);
    }

    private async Task ProcessAsync(LinkEnvelope entry, LinkSettings settings)
    {
        if (entry.Kind == "log")
        {
            await _journal.FileSiemAsync(entry);
            if (entry.Origin == settings.NodeId)
                await _journal.RemoveOutboxAsync(entry.TxId);
            return;
        }

        if (entry.Origin == settings.NodeId)
        {
            if (entry.Kind == "resolution")
                await _journal.AddConflictAsync(ToConflict(entry));
            await _journal.RemoveOutboxAsync(entry.TxId);
            return;
        }

        if (entry.Kind == "resolution")
            return;

        await ApplyAsync(entry);
    }

    private async Task ApplyAsync(LinkEnvelope entry)
    {
        using var _ = LinkApply.Enter();
        var store = _services.GetRequiredService<IKeyValueStore>();
        var cache = _services.GetService<IEndpointQueryCache>();
        switch (entry.Kind)
        {
            case "upsert" when entry.Collection is not null && entry.DocumentId is not null && entry.Body is not null:
                await PutDocumentAsync(store, entry);
                if (entry.Collection == "bookings")
                    _phoneKeepDirty = true;
                cache?.InvalidateTag(entry.Collection);
                break;
            case "delete" when entry.Collection is not null && entry.DocumentId is not null:
                try
                {
                    await store.DeleteAsync(entry.Collection, entry.DocumentId);
                }
                catch (FileNotFoundException)
                {
                }
                cache?.InvalidateTag(entry.Collection);
                break;
            case "ledger" when entry.Body is not null:
                await AppendLedgerAsync(entry);
                cache?.InvalidateTag("ledger");
                break;
        }
    }

    private async Task PutDocumentAsync(IKeyValueStore store, LinkEnvelope entry)
    {
        var collection = entry.Collection!;
        var id = entry.DocumentId!;
        var body = entry.Body!;
        switch (collection)
        {
            case "rooms":
                await store.PutAsync(collection, id, JsonSerializer.Deserialize<RoomStorageModel>(body, BodyJson) ?? new RoomStorageModel(), entry.IndexKey);
                break;
            case "bookings":
                await store.PutAsync(collection, id, JsonSerializer.Deserialize<BookingStorageModel>(body, BodyJson) ?? new BookingStorageModel(), entry.IndexKey);
                var bookings = _services.GetService<BookingService>();
                if (bookings is not null)
                    await bookings.RememberReplicatedAsync(id);
                break;
            case "clients":
                await store.PutAsync(collection, id, JsonSerializer.Deserialize<ClientStorageModel>(body, BodyJson) ?? new ClientStorageModel(), entry.IndexKey);
                break;
            case "money_history":
                await store.PutAsync(collection, id, JsonSerializer.Deserialize<MoneyHistoryStorageModel>(body, BodyJson) ?? new MoneyHistoryStorageModel(), entry.IndexKey);
                break;
        }
    }

    private async Task AppendLedgerAsync(LinkEnvelope entry)
    {
        var ledger = _services.GetRequiredService<ILedgerRepository>();
        var line = JsonSerializer.Deserialize<LedgerEntry>(entry.Body!, BodyJson);
        if (line?.Id is null)
            return;
        var existing = (await ledger.GetEntriesByIdsAsync(new[] { line.Id }))
            .FirstOrDefault(item => string.Equals(item.Id, line.Id, StringComparison.Ordinal));
        if (existing is not null && SameLedgerPosting(existing, line))
            return;
        if (existing is not null)
            await FreeLedgerIdAsync(ledger, existing, line);

        var date = DateTime.TryParse(entry.LedgerDate, out var parsed)
            ? DateTime.SpecifyKind(parsed.Date, DateTimeKind.Utc)
            : DateTime.SpecifyKind(line.Timestamp.Date, DateTimeKind.Utc);
        await ledger.AppendEntryAsync(date, line);
    }

    private async Task FreeLedgerIdAsync(ILedgerRepository ledger, LedgerEntry stored, LedgerEntry incoming)
    {
        var settings = await _settings.ReadAsync();
        var date = stored.Timestamp == default ? DateTime.UtcNow : stored.Timestamp;
        var replacement = LedgerRepository.NewEntryId(date, Math.Max(stored.Sequence, 1));
        if (settings.Role == "publisher")
        {
            incoming.Id = replacement;
            _logger.LogWarning(
                "Link stored ledger {IncomingBooking} under {NewId} because {StoredId} already belongs to another line.",
                incoming.BookingId, replacement, stored.Id);
            return;
        }

        await ledger.RelabelEntryAsync(stored.Id!, replacement);
        await RememberLedgerRelabelAsync(stored.BookingId, stored.Id!, replacement);
        _logger.LogInformation(
            "Link moved local ledger {OldId} to {NewId} so replicated line {IncomingId} can keep the publisher id.",
            stored.Id, replacement, incoming.Id);
    }

    private async Task RememberLedgerRelabelAsync(string? bookingId, string oldId, string newId)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
            return;
        var index = _services.GetService<IBookingLedgerIndexRepository>();
        if (index is null)
            return;
        var ids = await index.ReadIfPresentAsync(bookingId);
        if (ids is null)
            return;
        var changed = false;
        for (var i = 0; i < ids.Count; i++)
        {
            if (!string.Equals(ids[i], oldId, StringComparison.Ordinal))
                continue;
            ids[i] = newId;
            changed = true;
        }

        if (changed)
            await index.ReplaceAsync(bookingId, ids);
    }

    private static bool SameLedgerPosting(LedgerEntry stored, LedgerEntry incoming)
        => string.Equals(stored.BookingId, incoming.BookingId, StringComparison.Ordinal)
            && stored.Debit == incoming.Debit
            && stored.Credit == incoming.Credit
            && string.Equals(stored.AccountCode, incoming.AccountCode, StringComparison.Ordinal);

    private async Task<(string? Reason, string? WinnerId)?> RefuseAsync(LinkEnvelope incoming)
    {
        if (incoming.Kind == "upsert" && incoming.Collection == "rooms" && incoming.Body is not null)
        {
            var room = JsonSerializer.Deserialize<RoomStorageModel>(incoming.Body, BodyJson);
            if (room is null || string.IsNullOrWhiteSpace(room.Name))
                return null;
            foreach (var (id, existing) in await ListAsync<RoomStorageModel>("rooms"))
            {
                if (id == incoming.DocumentId)
                    continue;
                if (Same(existing.Name, room.Name) && Same(existing.HouseNumber, room.HouseNumber))
                    return ("room-place-taken", id);
            }
        }

        if (incoming.Kind == "upsert" && incoming.Collection == "bookings" && incoming.Body is not null)
        {
            var booking = JsonSerializer.Deserialize<BookingStorageModel>(incoming.Body, BodyJson);
            if (booking is null || string.IsNullOrWhiteSpace(booking.RoomId) || Occupies(booking) == false)
                return null;
            foreach (var (id, existing) in await ListAsync<BookingStorageModel>("bookings"))
            {
                if (id == incoming.DocumentId || !Occupies(existing) || !Same(existing.RoomId, booking.RoomId))
                    continue;
                if (Overlaps(booking, existing))
                    return ("booking-overlap", id);
            }
        }

        if (incoming.Kind == "ledger" && incoming.Body is not null)
        {
            var line = JsonSerializer.Deserialize<LedgerEntry>(incoming.Body, BodyJson);
            if (line?.Id is not null)
            {
                var ledger = _services.GetRequiredService<ILedgerRepository>();
                var existing = (await ledger.GetEntriesByIdsAsync(new[] { line.Id }))
                    .FirstOrDefault(item => string.Equals(item.Id, line.Id, StringComparison.Ordinal));
                if (existing is not null && SameLedgerPosting(existing, line))
                    return null;
            }

            if (!string.IsNullOrWhiteSpace(line?.BookingId))
            {
                var store = _services.GetRequiredService<IKeyValueStore>();
                if (!await store.ExistsAsync("bookings", line.BookingId))
                    return ("booking-rejected", line.BookingId);
            }
        }

        return null;
    }

    private async Task<(string Scope, string? House)> ScopeForAsync(string collection, object? document)
    {
        switch (collection)
        {
            case "clients":
            case "money_history":
                return ("shared", null);
            case "rooms" when document is RoomStorageModel room:
                return string.IsNullOrWhiteSpace(room.HouseNumber)
                    ? ("shared", null)
                    : ("house", room.HouseNumber.Trim());
            case "bookings" when document is BookingStorageModel booking:
                return await ScopeForBookingAsync(booking.RoomId is null ? null : await HouseOfRoomAsync(booking.RoomId), booking.RoomId);
            default:
                return ("hotel", null);
        }
    }

    private async Task<(string Scope, string? House)> ScopeForBookingAsync(string? bookingId)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
            return ("hotel", null);
        var store = _services.GetRequiredService<IKeyValueStore>();
        var booking = await store.GetAsync<BookingStorageModel>("bookings", bookingId);
        if (booking?.RoomId is null)
            return ("hotel", null);
        return await ScopeForBookingAsync(await HouseOfRoomAsync(booking.RoomId), booking.RoomId);
    }

    private static Task<(string Scope, string? House)> ScopeForBookingAsync(string? house, string? roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId))
            return Task.FromResult(("hotel", (string?)null));
        if (string.IsNullOrWhiteSpace(house))
            return Task.FromResult(("hotel", (string?)null));
        return Task.FromResult(("house", (string?)house.Trim()));
    }

    private async Task<string?> HouseOfRoomAsync(string roomId)
    {
        var store = _services.GetRequiredService<IKeyValueStore>();
        var room = await store.GetAsync<RoomStorageModel>("rooms", roomId);
        return room?.HouseNumber;
    }

    private async Task<List<(string Id, T Document)>> ListAsync<T>(string collection) where T : class
    {
        var store = _services.GetRequiredService<IKeyValueStore>();
        var index = await store.GetIndexAsync(collection);
        var rows = new List<(string, T)>();
        foreach (var id in index.Values.Distinct(StringComparer.Ordinal))
        {
            var document = await store.GetAsync<T>(collection, id);
            if (document is not null)
                rows.Add((id, document));
        }

        return rows;
    }

    private static bool Occupies(BookingStorageModel booking)
    {
        var status = booking.Status ?? "";
        if (status.Contains("cancel", StringComparison.OrdinalIgnoreCase))
            return false;
        if (status.Equals("no-show", StringComparison.OrdinalIgnoreCase) || status.Equals("noshow", StringComparison.OrdinalIgnoreCase))
            return false;
        return booking.ArrivalDate is not null && booking.DepartureDate is not null;
    }

    private static bool Overlaps(BookingStorageModel left, BookingStorageModel right)
        => left.ArrivalDate < right.DepartureDate && right.ArrivalDate < left.DepartureDate;

    private static bool Same(string? left, string? right)
        => string.Equals((left ?? "").Trim(), (right ?? "").Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool Visible(LinkEnvelope entry, IReadOnlyCollection<string> houses, string? node)
    {
        if (!string.IsNullOrEmpty(node) && (entry.Origin == node || entry.RefOrigin == node))
            return true;
        if (houses.Count == 0)
            return true;
        if (string.Equals(entry.Scope, "shared", StringComparison.OrdinalIgnoreCase))
            return true;
        if (string.Equals(entry.Scope, "house", StringComparison.OrdinalIgnoreCase))
            return houses.Contains(entry.House ?? "", StringComparer.OrdinalIgnoreCase);
        return false;
    }

    private static LinkEnvelope NewEnvelope(LinkSettings settings, string kind, string scope, string? house) => new()
    {
        TxId = Guid.NewGuid().ToString("N"),
        Origin = settings.NodeId,
        Kind = kind,
        Scope = scope,
        House = house,
        At = DateTimeOffset.UtcNow
    };

    private static LinkConflict ToConflict(LinkEnvelope entry) => new()
    {
        TxId = entry.RefTx ?? entry.TxId,
        DocumentId = entry.DocumentId,
        Reason = entry.Reason,
        WinnerId = entry.WinnerId,
        Detail = entry.Reason,
        At = entry.At == default ? DateTimeOffset.UtcNow : entry.At
    };

    private static string Tone(LinkSettings settings, List<LinkPeer> subscribers, bool reachable, int messages)
    {
        if (!settings.Enabled || settings.Role is not ("publisher" or "subscriber"))
            return "down";
        if (settings.Role == "publisher")
        {
            if (subscribers.Count == 0 || subscribers.All(peer => !peer.Alive))
                return "waiting";
            return messages == 0 ? "quiet" : "live";
        }

        if (!reachable)
            return "down";
        return messages == 0 ? "quiet" : "live";
    }

    private void Note(Queue<DateTimeOffset> bucket, int count)
    {
        if (count <= 0)
            return;
        var now = DateTimeOffset.UtcNow;
        lock (_countGate)
        {
            for (var i = 0; i < count; i++)
                bucket.Enqueue(now);
        }
    }

    private int Count(Queue<DateTimeOffset> bucket, DateTimeOffset now)
    {
        var cutoff = now.AddMinutes(-1);
        lock (_countGate)
        {
            while (bucket.Count > 0 && bucket.Peek() < cutoff)
                bucket.Dequeue();
            return bucket.Count;
        }
    }

    private void Pulse(long seq)
    {
        var current = _pulse;
        _pulse = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        current.TrySetResult(seq);
    }

    private async Task<T?> PostAsync<T>(LinkSettings settings, string path, object body, CancellationToken cancellationToken)
    {
        using var request = Build(settings, HttpMethod.Post, path, body);
        return await SendAsync<T>(request, cancellationToken);
    }

    private async Task<T?> GetAsync<T>(LinkSettings settings, string path, CancellationToken cancellationToken)
    {
        using var request = Build(settings, HttpMethod.Get, path, null);
        return await SendAsync<T>(request, cancellationToken);
    }

    private static HttpRequestMessage Build(LinkSettings settings, HttpMethod method, string path, object? body)
    {
        var request = new HttpRequestMessage(method, settings.PublisherUrl + path);
        request.Headers.TryAddWithoutValidation("X-HotelDruid-Link", settings.Token);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
        if (body is null)
            return request;
        var json = JsonSerializer.SerializeToUtf8Bytes(body, LinkSettingsStore.Json);
        using var memory = new MemoryStream();
        using (var gzip = new System.IO.Compression.GZipStream(memory, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(json);
        var content = new ByteArrayContent(memory.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        content.Headers.ContentEncoding.Add("gzip");
        request.Content = content;
        return request;
    }

    private async Task<T?> SendAsync<T>(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var response = await _http.SendAsync(request, cancellationToken);
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var detail = Encoding.UTF8.GetString(bytes);
            throw new InvalidOperationException($"Publisher answered {(int)response.StatusCode}. {detail}".Trim());
        }

        if (bytes.Length == 0 || typeof(T) == typeof(LinkPeer))
            return bytes.Length == 0 ? default : JsonSerializer.Deserialize<T>(bytes, LinkSettingsStore.Json);
        return JsonSerializer.Deserialize<T>(bytes, LinkSettingsStore.Json);
    }
}
