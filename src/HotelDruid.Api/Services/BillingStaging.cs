using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>Test hook. A positive value throws after that many staged or commit billing writes.</summary>
public sealed class BillingFault
{
    public int? FailAfterWrites { get; set; }
    public int Writes { get; set; }
    public int? FailAfterCommitWrites { get; set; }
    public int CommitWrites { get; set; }

    public void NoteStagedWrite()
    {
        Writes++;
        if (FailAfterWrites is int limit && Writes >= limit)
            throw new InvalidOperationException("Billing write interrupted.");
    }

    public void NoteCommitWrite()
    {
        CommitWrites++;
        if (FailAfterCommitWrites is int limit && CommitWrites >= limit)
            throw new InvalidOperationException("Billing write interrupted.");
    }
}

public sealed class BillingStagedDocumentEntry
{
    public string Collection { get; set; } = "";
    public string Id { get; set; } = "";
    public string? IndexKey { get; set; }
    public bool Deleted { get; set; }
    public string File { get; set; } = "";
}

public sealed class BillingStagedLedgerEntry
{
    public string File { get; set; } = "";
    public string? IdempotencyKey { get; set; }
}

public sealed class BillingUnitManifest
{
    public string Id { get; set; } = "";
    public bool Ready { get; set; }
    public List<BillingStagedDocumentEntry> Documents { get; set; } = [];
    public List<BillingStagedLedgerEntry> Ledger { get; set; } = [];
}

/// <summary>One billing operation. Staged files become live only when the unit commits.</summary>
public sealed class BillingUnit
{
    private static readonly AsyncLocal<BillingUnit?> CurrentSlot = new();

    public static BillingUnit? Current
    {
        get => CurrentSlot.Value;
        set => CurrentSlot.Value = value;
    }

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string Directory { get; }
    public List<BillingStagedDocumentEntry> Documents { get; } = [];
    public List<BillingStagedLedgerEntry> Ledger { get; } = [];
    public bool Ready { get; set; }

    public BillingUnit(string directory) => Directory = directory;

    public bool HasStagedCollection(string collectionName)
        => Documents.Any(doc => string.Equals(doc.Collection, collectionName, StringComparison.Ordinal));

    public void RecordDocument(string collection, string id, string? indexKey, bool deleted, string relativeFile)
    {
        var existing = Documents.FindIndex(doc =>
            string.Equals(doc.Collection, collection, StringComparison.Ordinal)
            && string.Equals(doc.Id, id, StringComparison.Ordinal));
        var effectiveKey = indexKey;
        if (existing >= 0)
        {
            if (string.IsNullOrWhiteSpace(effectiveKey) && !deleted)
                effectiveKey = Documents[existing].IndexKey;
            Documents.RemoveAt(existing);
        }

        Documents.Add(new BillingStagedDocumentEntry
        {
            Collection = collection,
            Id = id,
            IndexKey = deleted ? null : effectiveKey,
            Deleted = deleted,
            File = relativeFile
        });
    }
}

public sealed class BillingStagingStore : IKeyValueStore, IIndexedReadStore, ICacheReload
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
    private readonly IKeyValueStore _inner;
    private readonly HotelDataRoot _root;
    private readonly BillingFault _fault;

    public BillingStagingStore(IKeyValueStore inner, HotelDataRoot root, BillingFault fault)
    {
        _inner = inner;
        _root = root;
        _fault = fault;
    }

    public bool Indexes(string collectionName)
    {
        var unit = BillingUnit.Current;
        if (unit is not null && unit.HasStagedCollection(collectionName))
            return false;
        return _inner is IIndexedReadStore indexed && indexed.Indexes(collectionName);
    }

    public Task<IReadOnlyList<IndexedDocument<T>>> ListIndexedAsync<T>(string collectionName) where T : class
        => _inner is IIndexedReadStore indexed
            ? indexed.ListIndexedAsync<T>(collectionName)
            : throw new InvalidOperationException($"Collection '{collectionName}' is not indexed in memory.");

    public async Task<T?> PeekAsync<T>(string collectionName, string id) where T : class
    {
        var unit = BillingUnit.Current;
        if (unit is not null && unit.HasStagedCollection(collectionName))
            return await GetAsync<T>(collectionName, id);
        return _inner is IIndexedReadStore indexed
            ? await indexed.PeekAsync<T>(collectionName, id)
            : await _inner.GetAsync<T>(collectionName, id);
    }

    public Task WarmAsync()
        => _inner is ICacheReload reload ? reload.WarmAsync() : Task.CompletedTask;

    public Task ReloadAsync()
        => _inner is ICacheReload reload ? reload.ReloadAsync() : Task.CompletedTask;

    public async Task<T?> GetAsync<T>(string collectionName, string id) where T : class
    {
        if (BillingUnit.Current is not null && Deleted(collectionName, id))
            return null;
        var staged = StagedPath(collectionName, id);
        if (staged is not null && File.Exists(staged))
            return JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(staged), Json);
        return await _inner.GetAsync<T>(collectionName, id);
    }

    public Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class
        => _inner.GetByNameAsync<T>(collectionName, name);

    public async Task<List<T>> ListAsync<T>(string collectionName) where T : class
    {
        var unit = BillingUnit.Current;
        if (unit is null || !unit.HasStagedCollection(collectionName))
            return await _inner.ListAsync<T>(collectionName);

        var index = await GetIndexAsync(collectionName);
        var rows = new List<T>();
        foreach (var id in index.Values.Distinct(StringComparer.Ordinal))
        {
            var doc = await GetAsync<T>(collectionName, id);
            if (doc is not null)
                rows.Add(doc);
        }

        return rows;
    }

    public async Task<string> CreateAsync<T>(string collectionName, string name, T document, bool indexByDocumentId = false) where T : class
    {
        if (BillingUnit.Current is null)
            return await _inner.CreateAsync(collectionName, name, document, indexByDocumentId);
        var id = Guid.NewGuid().ToString("N");
        await StageAsync(collectionName, id, document, indexByDocumentId ? id : name);
        return id;
    }

    public Task UseDocumentIdsAsIndexAsync(string collectionName) => _inner.UseDocumentIdsAsIndexAsync(collectionName);

    public Task UpdateAsync<T>(string collectionName, string id, T document) where T : class
        => BillingUnit.Current is null ? _inner.UpdateAsync(collectionName, id, document) : StageAsync(collectionName, id, document, indexKey: null);

    public Task PutAsync<T>(string collectionName, string id, T document, string? indexKey = null) where T : class
        => BillingUnit.Current is null ? _inner.PutAsync(collectionName, id, document, indexKey) : StageAsync(collectionName, id, document, indexKey);

    public async Task DeleteAsync(string collectionName, string id)
    {
        var unit = BillingUnit.Current;
        if (unit is null)
        {
            await _inner.DeleteAsync(collectionName, id);
            return;
        }

        var staged = StagedPath(collectionName, id);
        if (staged is not null && File.Exists(staged))
            File.Delete(staged);

        var relative = Path.Combine("kv", collectionName, id + ".deleted");
        var marker = Path.Combine(unit.Directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        await File.WriteAllTextAsync(marker, "deleted");
        unit.RecordDocument(collectionName, id, indexKey: null, deleted: true, relative);
        _fault.NoteStagedWrite();
    }

    public async Task<bool> ExistsAsync(string collectionName, string id)
    {
        if (Deleted(collectionName, id))
            return false;
        var staged = StagedPath(collectionName, id);
        if (staged is not null && File.Exists(staged))
            return true;
        return await _inner.ExistsAsync(collectionName, id);
    }

    public Task DeleteCollectionAsync(string collectionName) => _inner.DeleteCollectionAsync(collectionName);
    public Task<int> RebuildIndexAsync(string collectionName) => _inner.RebuildIndexAsync(collectionName);

    public async Task<Dictionary<string, string>> GetIndexAsync(string collectionName)
    {
        var index = new Dictionary<string, string>(await _inner.GetIndexAsync(collectionName), StringComparer.Ordinal);
        var unit = BillingUnit.Current;
        if (unit is null || !unit.HasStagedCollection(collectionName))
            return index;

        foreach (var entry in unit.Documents)
        {
            if (!string.Equals(entry.Collection, collectionName, StringComparison.Ordinal))
                continue;
            if (entry.Deleted)
            {
                var keys = index.Where(pair => string.Equals(pair.Value, entry.Id, StringComparison.Ordinal))
                    .Select(pair => pair.Key)
                    .ToList();
                foreach (var key in keys)
                    index.Remove(key);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(entry.IndexKey))
                index[entry.IndexKey] = entry.Id;
            else if (!index.Values.Contains(entry.Id, StringComparer.Ordinal))
                index[entry.Id] = entry.Id;
        }

        return index;
    }

    public async Task CommitAsync(BillingUnit unit, BillingUnitManifest manifest)
    {
        foreach (var entry in manifest.Documents)
        {
            if (entry.Deleted)
            {
                if (await _inner.ExistsAsync(entry.Collection, entry.Id))
                {
                    await _inner.DeleteAsync(entry.Collection, entry.Id);
                    _fault.NoteCommitWrite();
                }

                continue;
            }

            var path = Path.Combine(unit.Directory, entry.File);
            if (!File.Exists(path))
                continue;
            await CommitDocumentAsync(entry.Collection, entry.Id, entry.IndexKey, await File.ReadAllTextAsync(path));
            _fault.NoteCommitWrite();
        }
    }

    private async Task CommitDocumentAsync(string collection, string id, string? indexKey, string json)
    {
        switch (collection)
        {
            case BillingService.PayerCollection:
                await PutTyped<BillingPayerStorage>(collection, id, indexKey, json);
                break;
            case BillingService.ChargeCollection:
                await PutTyped<BillingChargeStorage>(collection, id, indexKey, json);
                break;
            case BillingService.DocumentCollection:
                await PutTyped<BillingDocumentStorage>(collection, id, indexKey, json);
                break;
            case BillingService.IssuedCollection:
                await PutTyped<BillingIssuedSnapshotStorage>(collection, id, indexKey, json);
                break;
            case BillingService.OpenItemCollection:
                await PutTyped<BillingOpenItemStorage>(collection, id, indexKey, json);
                break;
            case BillingService.FolioCollection:
                await PutTyped<BillingFolioStorage>(collection, id, indexKey, json);
                break;
            case BillingService.DebtorPaymentCollection:
                await PutTyped<BillingDebtorPaymentStorage>(collection, id, indexKey, json);
                break;
            case BillingService.DebtorCollection:
                await PutTyped<BillingDebtorStorage>(collection, id, indexKey, json);
                break;
            case "bookings":
                await PutTyped<BookingStorageModel>(collection, id, indexKey, json);
                break;
            case BillingSequenceStore.Collection:
                await PutTyped<BillingSequenceStorage>(collection, id, indexKey, json);
                break;
            case LedgerPostingKey.Collection:
                await PutTyped<LedgerPostingKeyStorage>(collection, id, indexKey, json);
                break;
            default:
                await PutTyped<System.Text.Json.Nodes.JsonNode>(collection, id, indexKey, json);
                break;
        }
    }

    private async Task PutTyped<T>(string collection, string id, string? indexKey, string json) where T : class
    {
        var document = JsonSerializer.Deserialize<T>(json, Json);
        if (document is null)
            throw new InvalidOperationException("Staged " + collection + "/" + id + " could not be read.");
        await _inner.PutAsync(collection, id, document, indexKey: indexKey);
    }

    private async Task StageAsync<T>(string collection, string id, T document, string? indexKey) where T : class
    {
        var unit = BillingUnit.Current ?? throw new InvalidOperationException("No billing unit is open.");
        var deletedMarker = Path.Combine(unit.Directory, "kv", collection, id + ".deleted");
        if (File.Exists(deletedMarker))
            File.Delete(deletedMarker);
        var relative = Path.Combine("kv", collection, id + ".json");
        var path = Path.Combine(unit.Directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(document, Json));
        File.Move(temp, path, overwrite: true);
        unit.RecordDocument(collection, id, indexKey, deleted: false, relative);
        _fault.NoteStagedWrite();
    }

    private string? StagedPath(string collection, string id)
    {
        var unit = BillingUnit.Current;
        return unit is null ? null : Path.Combine(unit.Directory, "kv", collection, id + ".json");
    }

    private bool Deleted(string collection, string id)
    {
        var unit = BillingUnit.Current;
        return unit is not null && File.Exists(Path.Combine(unit.Directory, "kv", collection, id + ".deleted"));
    }
}

public sealed class BillingStagingLedger : ILedgerRepository, ILedgerSnapshotReader, ILedgerMaintenance, ICacheReload
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };
    private readonly ILedgerRepository _inner;
    private readonly BillingFault _fault;

    public BillingStagingLedger(ILedgerRepository inner, BillingFault fault)
    {
        _inner = inner;
        _fault = fault;
    }

    public Task WarmAsync()
        => _inner is ICacheReload reload ? reload.WarmAsync() : Task.CompletedTask;

    public Task ReloadAsync()
        => _inner is ICacheReload reload ? reload.ReloadAsync() : Task.CompletedTask;

    public Task<int> PurgeEntriesAsync(IReadOnlySet<string> entryIds)
        => _inner is ILedgerMaintenance maintenance ? maintenance.PurgeEntriesAsync(entryIds) : Task.FromResult(0);

    public async Task<IReadOnlyList<LedgerEntry>> SnapshotRangeAsync(DateTime from, DateTime to)
    {
        var baseRows = _inner is ILedgerSnapshotReader snapshots
            ? await snapshots.SnapshotRangeAsync(from, to)
            : await _inner.GetEntriesInRangeAsync(from, to);
        if (BillingUnit.Current is null)
            return baseRows;
        var extra = Staged().Where(row => row.Timestamp.Date >= from.Date && row.Timestamp.Date <= to.Date).ToList();
        return extra.Count == 0 ? baseRows : [.. baseRows, .. extra];
    }

    public async Task<IReadOnlyList<LedgerEntry>> SnapshotBookingAsync(string bookingId, DateTime from, DateTime to)
    {
        var baseRows = _inner is ILedgerSnapshotReader snapshots
            ? await snapshots.SnapshotBookingAsync(bookingId, from, to)
            : await _inner.GetEntriesForBookingAsync(bookingId, from, to);
        if (BillingUnit.Current is null)
            return baseRows;
        var extra = Staged().Where(row => string.Equals(row.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)).ToList();
        return extra.Count == 0 ? baseRows : [.. baseRows, .. extra];
    }

    public async Task<IReadOnlyList<LedgerEntry>> SnapshotUnassignedAsync(DateTime from, DateTime to)
    {
        var baseRows = _inner is ILedgerSnapshotReader snapshots
            ? await snapshots.SnapshotUnassignedAsync(from, to)
            : await _inner.GetEntriesWithoutBookingAsync(from, to);
        if (BillingUnit.Current is null)
            return baseRows;
        var extra = Staged().Where(row => string.IsNullOrWhiteSpace(row.BookingId)).ToList();
        return extra.Count == 0 ? baseRows : [.. baseRows, .. extra];
    }

    public Task<LedgerSnapshot?> GetSnapshotAsync(DateTime date) => _inner.GetSnapshotAsync(date);
    public Task SaveSnapshotAsync(DateTime date, LedgerSnapshot snapshot) => _inner.SaveSnapshotAsync(date, snapshot);

    public async Task<LedgerEntry> AppendEntryAsync(DateTime date, LedgerEntry entry)
    {
        var unit = BillingUnit.Current;
        if (unit is null)
            return await _inner.AppendEntryAsync(date, entry);

        if (string.IsNullOrWhiteSpace(entry.Id))
            entry.Id = Guid.NewGuid().ToString("N");

        var sequence = unit.Ledger.Count + 1;
        var relative = Path.Combine("ledger", $"{sequence:D6}-{Guid.NewGuid():N}.json");
        var path = Path.Combine(unit.Directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(new StagedLedger(date, entry), Json));
        File.Move(temp, path, overwrite: true);
        unit.Ledger.Add(new BillingStagedLedgerEntry { File = relative, IdempotencyKey = entry.IdempotencyKey });
        _fault.NoteStagedWrite();
        return entry;
    }

    public async Task<List<LedgerEntry>> GetEntriesForBookingAsync(string bookingId, DateTime from, DateTime to)
    {
        var rows = await _inner.GetEntriesForBookingAsync(bookingId, from, to);
        rows.AddRange(Staged().Where(row => string.Equals(row.BookingId, bookingId, StringComparison.OrdinalIgnoreCase)));
        return rows;
    }

    public async Task<List<LedgerEntry>> ReadAllAsync()
    {
        var rows = await _inner.ReadAllAsync();
        rows.AddRange(Staged());
        return rows;
    }

    public Task<bool> AnyMatchingAsync(Func<LedgerEntry, bool> predicate) => _inner.AnyMatchingAsync(predicate);
    public Task<List<LedgerEntry>> GetEntriesByIdsAsync(IEnumerable<string> entryIds) => _inner.GetEntriesByIdsAsync(entryIds);
    public Task<LedgerEntry?> RelabelEntryAsync(string currentId, string newId) => _inner.RelabelEntryAsync(currentId, newId);
    public Task<List<LedgerEntry>> GetEntriesWithoutBookingAsync(DateTime from, DateTime to) => _inner.GetEntriesWithoutBookingAsync(from, to);
    public Task<List<LedgerEntry>> GetConsolidatedAsync(DateTime date) => _inner.GetConsolidatedAsync(date);
    public Task<List<LedgerEntry>> GetEntriesSinceSequenceAsync(DateTime date, int fromSequence) => _inner.GetEntriesSinceSequenceAsync(date, fromSequence);
    public Task<List<LedgerEntry>> GetEntriesForDateAsync(DateTime date) => _inner.GetEntriesForDateAsync(date);
    public Task<List<LedgerEntry>> GetEntriesInRangeAsync(DateTime from, DateTime to) => _inner.GetEntriesInRangeAsync(from, to);

    public async Task CommitAsync(BillingUnit unit, BillingUnitManifest manifest)
    {
        if (manifest.Ledger.Count == 0)
            return;
        var live = await _inner.ReadAllAsync();
        foreach (var item in manifest.Ledger)
        {
            var file = Path.Combine(unit.Directory, item.File);
            if (!File.Exists(file))
                continue;
            var staged = JsonSerializer.Deserialize<StagedLedger>(await File.ReadAllTextAsync(file), Json);
            if (staged?.Entry is null)
                continue;
            if (AlreadyApplied(live, staged.Entry))
                continue;
            await _inner.AppendEntryAsync(staged.Date, staged.Entry);
            _fault.NoteCommitWrite();
        }
    }

    private static bool AlreadyApplied(List<LedgerEntry> live, LedgerEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Id)
            && live.Any(row => string.Equals(row.Id, entry.Id, StringComparison.Ordinal)))
            return true;
        if (!string.IsNullOrWhiteSpace(entry.IdempotencyKey)
            && live.Any(row => string.Equals(row.IdempotencyKey, entry.IdempotencyKey, StringComparison.Ordinal)
                && string.Equals(row.AccountCode, entry.AccountCode, StringComparison.OrdinalIgnoreCase)
                && row.Debit == entry.Debit
                && row.Credit == entry.Credit))
            return true;
        return false;
    }

    private List<LedgerEntry> Staged()
    {
        var unit = BillingUnit.Current;
        if (unit is null || unit.Ledger.Count == 0)
            return [];
        var rows = new List<LedgerEntry>();
        foreach (var item in unit.Ledger)
        {
            var file = Path.Combine(unit.Directory, item.File);
            if (!File.Exists(file))
                continue;
            var staged = JsonSerializer.Deserialize<StagedLedger>(File.ReadAllText(file), Json);
            if (staged?.Entry is not null)
                rows.Add(staged.Entry);
        }

        return rows;
    }

    private sealed record StagedLedger(DateTime Date, LedgerEntry Entry);
}
