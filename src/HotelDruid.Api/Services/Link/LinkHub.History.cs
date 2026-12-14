using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services.Link;

public sealed class LinkHistoryState
{
    public bool Completed { get; set; }
    public string Phase { get; set; } = "rooms";
    public string After { get; set; } = "";
    public int Offered { get; set; }
}

public sealed partial class LinkHub
{
    private const int HistoryBatch = 500;
    private static readonly string[] HistoryPhases = ["rooms", "clients", "bookings", "money_history", "ledger"];

    private readonly SemaphoreSlim _historyGate = new(1, 1);
    private readonly Dictionary<string, string[]> _historyFiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, string>> _historyIndex = new(StringComparer.Ordinal);
    private volatile bool _historyBusy;

    public bool HistoryBusy => _historyBusy;

    public async Task ResetHistoryAsync()
    {
        await _historyGate.WaitAsync();
        try
        {
            _historyFiles.Clear();
            _historyIndex.Clear();
            _historyBusy = false;
            await _journal.ResetHistoryAsync();
        }
        finally
        {
            _historyGate.Release();
        }
    }

    private async Task OfferHistoryAsync(LinkSettings settings, CancellationToken cancellationToken)
    {
        if (!settings.SendHistory || settings.Role != "subscriber")
        {
            _historyBusy = false;
            return;
        }

        await _historyGate.WaitAsync(cancellationToken);
        try
        {
            var state = await _journal.ReadHistoryAsync();
            if (state.Completed)
            {
                _historyBusy = false;
                return;
            }

            _historyBusy = true;
            var batch = await CollectHistoryAsync(settings, state, HistoryBatch, cancellationToken);
            if (batch.Items.Count == 0)
            {
                state.Completed = true;
                state.Phase = "done";
                state.After = "";
                await _journal.WriteHistoryAsync(state);
                _historyBusy = false;
                return;
            }

            var echoed = await PostAsync<List<LinkEnvelope>>(settings, "/api/link/push", batch.Items, cancellationToken)
                ?? new List<LinkEnvelope>();
            if (echoed.Count != batch.Items.Count)
                throw new InvalidOperationException("The publisher did not acknowledge every existing record.");

            Note(_sent, batch.Items.Count);
            Note(_received, echoed.Count);
            foreach (var entry in echoed)
                await ProcessAsync(entry, settings);

            state.Phase = batch.Phase;
            state.After = batch.After;
            state.Offered += batch.Items.Count;
            state.Completed = batch.Finished;
            await _journal.WriteHistoryAsync(state);
            _historyBusy = !state.Completed;
        }
        finally
        {
            _historyGate.Release();
        }
    }

    private static string HistoryTone(LinkSettings settings, LinkHistoryState history)
    {
        if (!settings.SendHistory || settings.Role != "subscriber")
            return "off";
        return history.Completed ? "sent" : "sending";
    }

    private async Task<HistoryTake> CollectHistoryAsync(LinkSettings settings, LinkHistoryState state, int limit, CancellationToken cancellationToken)
    {
        var phase = string.IsNullOrWhiteSpace(state.Phase) ? HistoryPhases[0] : state.Phase;
        var after = state.After ?? "";
        var index = Array.IndexOf(HistoryPhases, phase);
        if (index < 0)
            index = 0;

        var items = new List<LinkEnvelope>();
        while (items.Count < limit && index < HistoryPhases.Length)
        {
            phase = HistoryPhases[index];
            var room = limit - items.Count;
            var step = phase == "ledger"
                ? await CollectLedgerAsync(settings, after, room, items, cancellationToken)
                : await CollectCollectionAsync(settings, phase, after, room, items, cancellationToken);
            after = step.After;
            if (step.More)
                break;
            index++;
            after = "";
        }

        var finished = index >= HistoryPhases.Length;
        return new HistoryTake(items, finished ? "done" : HistoryPhases[index], after, finished);
    }

    private async Task<HistoryStep> CollectCollectionAsync(
        LinkSettings settings, string collection, string after, int room, List<LinkEnvelope> items, CancellationToken cancellationToken)
    {
        var names = CollectionFiles(collection);
        var start = 0;
        if (!string.IsNullOrEmpty(after))
        {
            start = Array.BinarySearch(names, after, StringComparer.Ordinal);
            start = start >= 0 ? start + 1 : ~start;
        }

        var taken = 0;
        var last = after;
        for (var i = start; i < names.Length && taken < room; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = Path.GetFileNameWithoutExtension(names[i]);
            var envelope = await DocumentEnvelopeAsync(settings, collection, id);
            if (envelope is not null)
                items.Add(envelope);
            last = names[i];
            taken++;
        }

        return new HistoryStep(last, start + taken < names.Length);
    }

    private string[] CollectionFiles(string collection)
    {
        if (_historyFiles.TryGetValue(collection, out var cached))
            return cached;
        var dir = Path.Combine(_journal.DataRoot, "collections", collection);
        if (!Directory.Exists(dir))
        {
            _historyFiles[collection] = [];
            return _historyFiles[collection];
        }

        var names = Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories)
            .Select(Path.GetFileName)
            .Where(name => name is not null && !name.StartsWith('_'))
            .Cast<string>()
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();
        _historyFiles[collection] = names;
        return names;
    }

    private async Task<LinkEnvelope?> DocumentEnvelopeAsync(LinkSettings settings, string collection, string id)
    {
        var store = _services.GetRequiredService<IKeyValueStore>();
        object? document = collection switch
        {
            "rooms" => await store.GetAsync<RoomStorageModel>(collection, id),
            "bookings" => await store.GetAsync<BookingStorageModel>(collection, id),
            "clients" => await store.GetAsync<ClientStorageModel>(collection, id),
            "money_history" => await store.GetAsync<MoneyHistoryStorageModel>(collection, id),
            _ => null
        };
        if (document is null)
            return null;

        var (scope, house) = await ScopeForAsync(collection, document);
        var envelope = NewEnvelope(settings, "upsert", scope, house);
        envelope.Collection = collection;
        envelope.DocumentId = id;
        envelope.IndexKey = await IndexKeyAsync(collection, id);
        envelope.Body = JsonSerializer.Serialize(document, BodyJson);
        return envelope;
    }

    private async Task<string?> IndexKeyAsync(string collection, string id)
    {
        if (!_historyIndex.TryGetValue(collection, out var byId))
        {
            var store = _services.GetRequiredService<IKeyValueStore>();
            var index = await store.GetIndexAsync(collection);
            byId = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in index)
            {
                if (pair.Key == "_metadata")
                    continue;
                if (!byId.TryGetValue(pair.Value, out var current) || PreferIndex(pair.Key, current))
                    byId[pair.Value] = pair.Key;
            }

            _historyIndex[collection] = byId;
        }

        return byId.TryGetValue(id, out var key) ? key : id;
    }

    private static bool PreferIndex(string candidate, string current)
    {
        var candidateYear = LooksLikeYearKey(candidate);
        var currentYear = LooksLikeYearKey(current);
        if (candidateYear != currentYear)
            return candidateYear;
        return candidate != current && current.Length == 26;
    }

    private static bool LooksLikeYearKey(string key)
        => key.Length > 5 && char.IsDigit(key[0]) && key.Contains('_');

    private async Task<HistoryStep> CollectLedgerAsync(
        LinkSettings settings, string after, int room, List<LinkEnvelope> items, CancellationToken cancellationToken)
    {
        var taken = 0;
        var last = after;
        var more = false;
        using var files = EnumerateLedger(after).GetEnumerator();
        while (taken < room && files.MoveNext())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (token, path) = files.Current;
            var envelope = await LedgerEnvelopeAsync(settings, token, path);
            if (envelope is not null)
                items.Add(envelope);
            last = token;
            taken++;
        }

        if (files.MoveNext())
            more = true;
        return new HistoryStep(last, more);
    }

    private async Task<LinkEnvelope?> LedgerEnvelopeAsync(LinkSettings settings, string token, string path)
    {
        await using var stream = File.OpenRead(path);
        var entry = await JsonSerializer.DeserializeAsync<LedgerEntry>(stream, BodyJson);
        if (entry is null || string.IsNullOrWhiteSpace(entry.Id))
            return null;

        var (scope, house) = await ScopeForBookingAsync(entry.BookingId);
        var envelope = NewEnvelope(settings, "ledger", scope, house);
        envelope.DocumentId = entry.Id;
        envelope.Body = JsonSerializer.Serialize(entry, BodyJson);
        envelope.LedgerDate = token.Length >= 8
            ? $"{token[..4]}-{token[4..6]}-{token[6..8]}"
            : null;
        return envelope;
    }

    private IEnumerable<(string Token, string Path)> EnumerateLedger(string after)
    {
        var root = Path.Combine(_journal.DataRoot, "ledger");
        if (!Directory.Exists(root))
            yield break;

        var dayFloor = after.Length >= 8 ? after[..8] : "";
        foreach (var year in Directory.EnumerateDirectories(root).OrderBy(path => path, StringComparer.Ordinal))
        {
            foreach (var month in Directory.EnumerateDirectories(year).OrderBy(path => path, StringComparer.Ordinal))
            {
                foreach (var day in Directory.EnumerateDirectories(month).OrderBy(path => path, StringComparer.Ordinal))
                {
                    var dayKey = Path.GetFileName(year) + Path.GetFileName(month) + Path.GetFileName(day);
                    if (dayKey.Length != 8 || string.Compare(dayKey, dayFloor, StringComparison.Ordinal) < 0)
                        continue;
                    foreach (var file in Directory.EnumerateFiles(day, "_seq_*.json").OrderBy(path => path, StringComparer.Ordinal))
                    {
                        var token = dayKey + "/" + Path.GetFileName(file);
                        if (string.Compare(token, after, StringComparison.Ordinal) <= 0)
                            continue;
                        yield return (token, file);
                    }
                }
            }
        }
    }

    private sealed record HistoryTake(List<LinkEnvelope> Items, string Phase, string After, bool Finished);
    private sealed record HistoryStep(string After, bool More);
}
