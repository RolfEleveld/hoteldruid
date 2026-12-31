using System.Collections.Concurrent;
using System.Text.Json;

namespace HotelDruid.Api.Services;

/// <summary>
/// Per-property write-ahead intent. A billing mutation stages every document and ledger write,
/// writes a durable manifest with a temp file and atomic rename, then applies through the store
/// and ledger. Startup replays any durable manifest idempotently and discards incomplete ones.
/// </summary>
public sealed class BillingWriteAhead
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };
    private readonly string _directory;
    private readonly ConcurrentDictionary<string, byte> _active = new(StringComparer.OrdinalIgnoreCase);

    public BillingWriteAhead(HotelDataRoot root)
    {
        _directory = Path.Combine(root.Path, "billing-wal");
    }

    public async Task<BillingIntent> BeginAsync(string propertyId, string operation, IReadOnlyList<BillingIntentImage> before)
    {
        Directory.CreateDirectory(_directory);
        var intent = new BillingIntent
        {
            Id = Guid.NewGuid().ToString("N"),
            PropertyId = Sanitize(propertyId),
            Operation = operation,
            Before = before.ToList()
        };
        await WriteAsync(intent);
        return intent;
    }

    public Task CommitAsync(BillingIntent intent)
    {
        var path = PathFor(intent.PropertyId);
        if (File.Exists(path))
            File.Delete(path);
        return Task.CompletedTask;
    }

    public BillingUnit BeginUnit(string propertyId)
    {
        var directory = Path.Combine(_directory, Sanitize(propertyId) + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        _active[directory] = 0;
        var unit = new BillingUnit(directory);
        BillingUnit.Current = unit;
        return unit;
    }

    public void DetachUnit(BillingUnit unit)
    {
        BillingUnit.Current = null;
        _active.TryRemove(unit.Directory, out _);
    }

    public async Task CommitUnitAsync(BillingUnit unit, BillingStagingStore store, BillingStagingLedger ledger)
    {
        unit.Ready = true;
        var manifest = new BillingUnitManifest
        {
            Id = unit.Id,
            Ready = true,
            Documents = unit.Documents.ToList(),
            Ledger = unit.Ledger.ToList()
        };
        var manifestPath = Path.Combine(unit.Directory, "intent.json");
        var temp = manifestPath + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(manifest, Json));
        File.Move(temp, manifestPath, overwrite: true);

        await store.CommitAsync(unit, manifest);
        await ledger.CommitAsync(unit, manifest);
        BillingUnit.Current = null;
        _active.TryRemove(unit.Directory, out _);
        if (Directory.Exists(unit.Directory))
            Directory.Delete(unit.Directory, recursive: true);
    }

    public Task RollbackUnitAsync(BillingUnit unit)
    {
        BillingUnit.Current = null;
        _active.TryRemove(unit.Directory, out _);
        if (Directory.Exists(unit.Directory))
            Directory.Delete(unit.Directory, recursive: true);
        return Task.CompletedTask;
    }

    public async Task RecoverUnitsAsync(BillingStagingStore store, BillingStagingLedger ledger)
    {
        if (!Directory.Exists(_directory))
            return;

        var rolledForward = false;
        foreach (var directory in Directory.GetDirectories(_directory).OrderBy(path => path, StringComparer.Ordinal))
        {
            if (_active.ContainsKey(directory))
                continue;
            BillingUnitManifest? manifest = null;
            var manifestPath = Path.Combine(directory, "intent.json");
            if (File.Exists(manifestPath))
            {
                try
                {
                    manifest = JsonSerializer.Deserialize<BillingUnitManifest>(await File.ReadAllTextAsync(manifestPath), Json);
                }
                catch (JsonException)
                {
                    manifest = null;
                }
            }

            if (manifest is { Ready: true })
            {
                var unit = new BillingUnit(directory) { Ready = true };
                await store.CommitAsync(unit, manifest);
                await ledger.CommitAsync(unit, manifest);
                rolledForward = true;
            }

            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }

        if (rolledForward)
        {
            await store.ReloadAsync();
            await ledger.ReloadAsync();
        }
    }

    public async Task RecoverAsync(IKeyValueStore store)
    {
        if (!Directory.Exists(_directory))
            return;

        foreach (var path in Directory.GetFiles(_directory, "*.json"))
        {
            var intent = JsonSerializer.Deserialize<BillingIntent>(await File.ReadAllTextAsync(path), Json);
            if (intent is null)
            {
                File.Delete(path);
                continue;
            }

            foreach (var image in intent.Before)
            {
                if (string.IsNullOrWhiteSpace(image.Collection) || string.IsNullOrWhiteSpace(image.Id))
                    continue;
                if (image.Json is null)
                {
                    if (await store.ExistsAsync(image.Collection, image.Id))
                        await store.DeleteAsync(image.Collection, image.Id);
                    continue;
                }

                await RestoreAsync(store, image);
            }

            File.Delete(path);
        }
    }

    public async Task<BillingIntentImage> CaptureAsync<T>(IKeyValueStore store, string collection, string id) where T : class
    {
        var stored = await store.GetAsync<T>(collection, id);
        return new BillingIntentImage
        {
            Collection = collection,
            Id = id,
            Json = stored is null ? null : JsonSerializer.Serialize(stored, Json)
        };
    }

    private static async Task RestoreAsync(IKeyValueStore store, BillingIntentImage image)
    {
        switch (image.Collection)
        {
            case BillingService.PayerCollection:
                await PutAsync<Models.BillingPayerStorage>(store, image);
                break;
            case BillingService.ChargeCollection:
                await PutAsync<Models.BillingChargeStorage>(store, image);
                break;
            case BillingService.DocumentCollection:
                await PutAsync<Models.BillingDocumentStorage>(store, image);
                break;
            case BillingService.IssuedCollection:
                await PutAsync<Models.BillingIssuedSnapshotStorage>(store, image);
                break;
            case BillingService.OpenItemCollection:
                await PutAsync<Models.BillingOpenItemStorage>(store, image);
                break;
            case BillingService.FolioCollection:
                await PutAsync<Models.BillingFolioStorage>(store, image);
                break;
        }
    }

    private static async Task PutAsync<T>(IKeyValueStore store, BillingIntentImage image) where T : class
    {
        var document = JsonSerializer.Deserialize<T>(image.Json!, Json);
        if (document is not null)
            await store.PutAsync(image.Collection!, image.Id!, document, indexKey: image.Id);
    }

    private async Task WriteAsync(BillingIntent intent)
    {
        var path = PathFor(intent.PropertyId);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(intent, Json));
        File.Move(temp, path, overwrite: true);
    }

    private string PathFor(string propertyId) => Path.Combine(_directory, Sanitize(propertyId) + ".json");

    private static string Sanitize(string propertyId)
    {
        var text = string.IsNullOrWhiteSpace(propertyId) ? "hotel" : propertyId.Trim();
        foreach (var bad in Path.GetInvalidFileNameChars())
            text = text.Replace(bad, '_');
        return text;
    }
}

public sealed class BillingIntent
{
    public string Id { get; set; } = "";
    public string PropertyId { get; set; } = "hotel";
    public string Operation { get; set; } = "";
    public List<BillingIntentImage> Before { get; set; } = [];
}

public sealed class BillingIntentImage
{
    public string? Collection { get; set; }
    public string? Id { get; set; }
    public string? Json { get; set; }
}
