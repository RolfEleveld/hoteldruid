using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>Test hook. A positive value throws after that many staged billing writes.</summary>
public sealed class BillingFault
{
    public int? FailAfterWrites { get; set; }
    public int Writes { get; set; }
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
    public List<string> Staged { get; } = [];
    public bool Ready { get; set; }

    public BillingUnit(string directory) => Directory = directory;
}

public sealed class BillingStagingStore : IKeyValueStore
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

    public async Task<T?> GetAsync<T>(string collectionName, string id) where T : class
    {
        var staged = StagedPath(collectionName, id);
        if (staged is not null && File.Exists(staged))
            return JsonSerializer.Deserialize<T>(await File.ReadAllTextAsync(staged), Json);
        if (BillingUnit.Current is not null && Deleted(collectionName, id))
            return null;
        return await _inner.GetAsync<T>(collectionName, id);
    }

    public Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class
        => _inner.GetByNameAsync<T>(collectionName, name);

    public async Task<List<T>> ListAsync<T>(string collectionName) where T : class
    {
        var rows = await _inner.ListAsync<T>(collectionName);
        if (BillingUnit.Current is null)
            return rows;
        return rows;
    }

    public async Task<string> CreateAsync<T>(string collectionName, string name, T document, bool indexByDocumentId = false) where T : class
    {
        if (BillingUnit.Current is null)
            return await _inner.CreateAsync(collectionName, name, document, indexByDocumentId);
        var id = Guid.NewGuid().ToString("N");
        await StageAsync(collectionName, id, document);
        return id;
    }

    public Task UseDocumentIdsAsIndexAsync(string collectionName) => _inner.UseDocumentIdsAsIndexAsync(collectionName);

    public Task UpdateAsync<T>(string collectionName, string id, T document) where T : class
        => BillingUnit.Current is null ? _inner.UpdateAsync(collectionName, id, document) : StageAsync(collectionName, id, document);

    public Task PutAsync<T>(string collectionName, string id, T document, string? indexKey = null) where T : class
        => BillingUnit.Current is null ? _inner.PutAsync(collectionName, id, document, indexKey) : StageAsync(collectionName, id, document);

    public async Task DeleteAsync(string collectionName, string id)
    {
        if (BillingUnit.Current is null)
        {
            await _inner.DeleteAsync(collectionName, id);
            return;
        }

        var marker = StagedPath(collectionName, id) + ".deleted";
        Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
        await File.WriteAllTextAsync(marker, "deleted");
        Note(marker);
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
        var index = await _inner.GetIndexAsync(collectionName);
        var unit = BillingUnit.Current;
        if (unit is null)
            return index;
        var folder = Path.Combine(unit.Directory, "kv", collectionName);
        if (!Directory.Exists(folder))
            return index;
        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            index[id] = id;
        }

        return index;
    }

    public async Task CommitAsync(BillingUnit unit)
    {
        var kv = Path.Combine(unit.Directory, "kv");
        if (!Directory.Exists(kv))
            return;
        foreach (var collectionDir in Directory.GetDirectories(kv))
        {
            var collection = Path.GetFileName(collectionDir);
            foreach (var file in Directory.GetFiles(collectionDir))
            {
                var name = Path.GetFileName(file);
                if (name.EndsWith(".deleted", StringComparison.Ordinal))
                {
                    var id = name[..^".deleted".Length];
                    if (await _inner.ExistsAsync(collection, id))
                        await _inner.DeleteAsync(collection, id);
                    continue;
                }

                if (!name.EndsWith(".json", StringComparison.Ordinal))
                    continue;
                var idLive = Path.GetFileNameWithoutExtension(file);
                await CommitDocumentAsync(collection, idLive, await File.ReadAllTextAsync(file));
            }

            await _inner.RebuildIndexAsync(collection);
        }
    }

    private async Task CommitDocumentAsync(string collection, string id, string json)
    {
        switch (collection)
        {
            case BillingService.ChargeCollection:
                await PutTyped<BillingChargeStorage>(collection, id, json);
                break;
            case BillingService.DocumentCollection:
                await PutTyped<BillingDocumentStorage>(collection, id, json);
                break;
            case BillingService.IssuedCollection:
                await PutTyped<BillingIssuedSnapshotStorage>(collection, id, json);
                break;
            case BillingService.OpenItemCollection:
                await PutTyped<BillingOpenItemStorage>(collection, id, json);
                break;
            case BillingService.FolioCollection:
                await PutTyped<BillingFolioStorage>(collection, id, json);
                break;
            case BillingService.DebtorPaymentCollection:
                await PutTyped<BillingDebtorPaymentStorage>(collection, id, json);
                break;
            case BillingService.DebtorCollection:
                await PutTyped<BillingDebtorStorage>(collection, id, json);
                break;
            case "bookings":
                await PutTyped<BookingStorageModel>(collection, id, json);
                break;
            case BillingSequenceStore.Collection:
                await PutTyped<BillingSequenceStorage>(collection, id, json);
                break;
            case LedgerPostingKey.Collection:
                await PutTyped<LedgerPostingKeyStorage>(collection, id, json);
                break;
            default:
                await PutTyped<System.Text.Json.Nodes.JsonNode>(collection, id, json);
                break;
        }
    }

    private async Task PutTyped<T>(string collection, string id, string json) where T : class
    {
        var document = JsonSerializer.Deserialize<T>(json, Json);
        if (document is null)
            throw new InvalidOperationException("Staged " + collection + "/" + id + " could not be read.");
        await _inner.PutAsync(collection, id, document, indexKey: id);
    }

    private async Task StageAsync<T>(string collection, string id, T document) where T : class
    {
        var unit = BillingUnit.Current ?? throw new InvalidOperationException("No billing unit is open.");
        var path = Path.Combine(unit.Directory, "kv", collection, id + ".json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(document, Json));
        File.Move(temp, path, overwrite: true);
        Note(path);
    }

    private void Note(string path)
    {
        BillingUnit.Current?.Staged.Add(path);
        _fault.Writes++;
        if (_fault.FailAfterWrites is int limit && _fault.Writes >= limit)
            throw new InvalidOperationException("Billing write interrupted.");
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

public sealed class BillingStagingLedger : ILedgerRepository
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly ILedgerRepository _inner;
    private readonly BillingFault _fault;

    public BillingStagingLedger(ILedgerRepository inner, BillingFault fault)
    {
        _inner = inner;
        _fault = fault;
    }

    public Task<LedgerSnapshot?> GetSnapshotAsync(DateTime date) => _inner.GetSnapshotAsync(date);
    public Task SaveSnapshotAsync(DateTime date, LedgerSnapshot snapshot) => _inner.SaveSnapshotAsync(date, snapshot);

    public async Task<LedgerEntry> AppendEntryAsync(DateTime date, LedgerEntry entry)
    {
        var unit = BillingUnit.Current;
        if (unit is null)
            return await _inner.AppendEntryAsync(date, entry);

        var folder = Path.Combine(unit.Directory, "ledger");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Guid.NewGuid().ToString("N") + ".json");
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(new StagedLedger(date, entry), Json));
        File.Move(temp, path, overwrite: true);
        unit.Staged.Add(path);
        _fault.Writes++;
        if (_fault.FailAfterWrites is int limit && _fault.Writes >= limit)
            throw new InvalidOperationException("Billing write interrupted.");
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

    public async Task CommitAsync(BillingUnit unit)
    {
        var folder = Path.Combine(unit.Directory, "ledger");
        if (!Directory.Exists(folder))
            return;
        var live = await _inner.ReadAllAsync();
        foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            var staged = JsonSerializer.Deserialize<StagedLedger>(await File.ReadAllTextAsync(file), Json);
            if (staged?.Entry is null)
                continue;
            if (!string.IsNullOrWhiteSpace(staged.Entry.IdempotencyKey)
                && live.Any(row => string.Equals(row.IdempotencyKey, staged.Entry.IdempotencyKey, StringComparison.Ordinal)
                    && string.Equals(row.AccountCode, staged.Entry.AccountCode, StringComparison.OrdinalIgnoreCase)
                    && row.Debit == staged.Entry.Debit
                    && row.Credit == staged.Entry.Credit))
                continue;
            await _inner.AppendEntryAsync(staged.Date, staged.Entry);
        }
    }

    private List<LedgerEntry> Staged()
    {
        var unit = BillingUnit.Current;
        if (unit is null)
            return [];
        var folder = Path.Combine(unit.Directory, "ledger");
        if (!Directory.Exists(folder))
            return [];
        var rows = new List<LedgerEntry>();
        foreach (var file in Directory.GetFiles(folder, "*.json"))
        {
            var staged = JsonSerializer.Deserialize<StagedLedger>(File.ReadAllText(file), Json);
            if (staged?.Entry is not null)
                rows.Add(staged.Entry);
        }

        return rows;
    }

    private sealed record StagedLedger(DateTime Date, LedgerEntry Entry);
}
