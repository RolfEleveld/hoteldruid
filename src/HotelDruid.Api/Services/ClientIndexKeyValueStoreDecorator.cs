using System.Collections.Concurrent;
using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>
/// Keeps the <c>clients</c> collection in memory after the first read.
/// Individual JSON files stay the source of truth: writes persist first, then
/// the index is updated in place. Other collections pass through unchanged.
/// </summary>
public sealed class ClientIndexKeyValueStoreDecorator : IKeyValueStore, IDisposable
{
    public const string ClientsCollection = "clients";

    private readonly IKeyValueStore _inner;
    private readonly string _dataRoot;
    private readonly ILogger<ClientIndexKeyValueStoreDecorator>? _logger;
    private readonly ConcurrentDictionary<string, ClientStorageModel> _guests = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _warmLock = new(1, 1);
    private volatile bool _warmed;

    public ClientIndexKeyValueStoreDecorator(
        IKeyValueStore inner,
        string dataRoot,
        ILogger<ClientIndexKeyValueStoreDecorator>? logger = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _dataRoot = dataRoot ?? throw new ArgumentNullException(nameof(dataRoot));
        _logger = logger;
    }

    public static int LoadParallelism => Math.Clamp(Environment.ProcessorCount * 2, 4, 16);

    public bool IsWarm => _warmed;

    public int CachedGuestCount => _guests.Count;

    public async Task<T?> GetAsync<T>(string collectionName, string id) where T : class
    {
        if (!IsClients(collectionName) || typeof(T) != typeof(ClientStorageModel))
            return await _inner.GetAsync<T>(collectionName, id);

        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("ID cannot be empty", nameof(id));

        await EnsureWarmAsync();
        return _guests.TryGetValue(id, out var guest) ? (T)(object)Clone(guest) : null;
    }

    public async Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class
    {
        if (!IsClients(collectionName))
            return await _inner.GetByNameAsync<T>(collectionName, name);

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Name cannot be empty", nameof(name));

        var index = await GetIndexAsync(collectionName);
        if (!index.TryGetValue(name, out var id))
            return null;

        return await GetAsync<T>(collectionName, id);
    }

    public async Task<List<T>> ListAsync<T>(string collectionName) where T : class
    {
        if (!IsClients(collectionName) || typeof(T) != typeof(ClientStorageModel))
            return await _inner.ListAsync<T>(collectionName);

        await EnsureWarmAsync();
        return _guests
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => (T)(object)Clone(pair.Value))
            .ToList();
    }

    public async Task<string> CreateAsync<T>(string collectionName, string name, T document, bool indexByDocumentId = false) where T : class
    {
        var id = await _inner.CreateAsync(collectionName, name, document, indexByDocumentId);
        if (IsClients(collectionName))
            await RememberAsync(id, document);
        return id;
    }

    public Task UseDocumentIdsAsIndexAsync(string collectionName)
        => _inner.UseDocumentIdsAsIndexAsync(collectionName);

    public async Task UpdateAsync<T>(string collectionName, string id, T document) where T : class
    {
        await _inner.UpdateAsync(collectionName, id, document);
        if (IsClients(collectionName))
            await RememberAsync(id, document);
    }

    public async Task PutAsync<T>(string collectionName, string id, T document, string? indexKey = null) where T : class
    {
        await _inner.PutAsync(collectionName, id, document, indexKey);
        if (IsClients(collectionName))
            await RememberAsync(id, document);
    }

    public async Task DeleteAsync(string collectionName, string id)
    {
        await _inner.DeleteAsync(collectionName, id);
        if (!IsClients(collectionName))
            return;

        await _warmLock.WaitAsync();
        try
        {
            if (_warmed)
                _guests.TryRemove(id, out _);
        }
        finally
        {
            _warmLock.Release();
        }
    }

    public async Task<bool> ExistsAsync(string collectionName, string id)
    {
        if (!IsClients(collectionName))
            return await _inner.ExistsAsync(collectionName, id);

        if (string.IsNullOrWhiteSpace(id))
            return false;

        await EnsureWarmAsync();
        return _guests.ContainsKey(id);
    }

    public async Task DeleteCollectionAsync(string collectionName)
    {
        await _inner.DeleteCollectionAsync(collectionName);
        if (!IsClients(collectionName))
            return;

        await _warmLock.WaitAsync();
        try
        {
            _guests.Clear();
            _warmed = true;
        }
        finally
        {
            _warmLock.Release();
        }
    }

    public Task<int> RebuildIndexAsync(string collectionName)
        => _inner.RebuildIndexAsync(collectionName);

    public Task<Dictionary<string, string>> GetIndexAsync(string collectionName)
        => _inner.GetIndexAsync(collectionName);

    public void Dispose()
    {
        _warmLock.Dispose();
    }

    private async Task EnsureWarmAsync()
    {
        if (_warmed)
            return;

        await _warmLock.WaitAsync();
        try
        {
            if (_warmed)
                return;

            await LoadGuestsAsync();
            _warmed = true;
        }
        finally
        {
            _warmLock.Release();
        }
    }

    private async Task LoadGuestsAsync()
    {
        _guests.Clear();
        var ids = EnumerateClientIds();
        if (ids.Count == 0)
            return;

        var options = new ParallelOptions { MaxDegreeOfParallelism = LoadParallelism };
        await Parallel.ForEachAsync(ids, options, async (id, _) =>
        {
            try
            {
                var guest = await _inner.GetAsync<ClientStorageModel>(ClientsCollection, id);
                if (guest != null)
                    _guests[id] = Clone(guest);
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Could not warm guest {Id} into the clients index", id);
            }
        });

        _logger?.LogInformation("Warmed clients index with {Count} guests", _guests.Count);
    }

    private List<string> EnumerateClientIds()
    {
        var collectionPath = Path.Combine(_dataRoot, "collections", ClientsCollection);
        if (!Directory.Exists(collectionPath))
            return new List<string>();

        return Directory.GetFiles(collectionPath, "*.json", SearchOption.AllDirectories)
            .Where(path => !string.Equals(Path.GetFileName(path), "_index.json", StringComparison.OrdinalIgnoreCase))
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList()!;
    }

    private async Task RememberAsync<T>(string id, T document) where T : class
    {
        await _warmLock.WaitAsync();
        try
        {
            if (!_warmed)
                return;

            var guest = document as ClientStorageModel
                ?? await _inner.GetAsync<ClientStorageModel>(ClientsCollection, id);
            if (guest != null)
                _guests[id] = Clone(guest);
        }
        finally
        {
            _warmLock.Release();
        }
    }

    private static bool IsClients(string collectionName)
        => string.Equals(collectionName, ClientsCollection, StringComparison.Ordinal);

    internal static ClientStorageModel Clone(ClientStorageModel source)
    {
        return new ClientStorageModel
        {
            LastName = source.LastName,
            FirstName = source.FirstName,
            Nickname = source.Nickname,
            Gender = source.Gender,
            Title = source.Title,
            Language = source.Language,
            DateOfBirth = source.DateOfBirth,
            BirthCity = source.BirthCity,
            BirthRegion = source.BirthRegion,
            BirthNation = source.BirthNation,
            DocumentNumber = source.DocumentNumber,
            DocumentExpiry = source.DocumentExpiry,
            DocumentType = source.DocumentType,
            DocumentCity = source.DocumentCity,
            DocumentRegion = source.DocumentRegion,
            DocumentNation = source.DocumentNation,
            Nationality = source.Nationality,
            Nation = source.Nation,
            Region = source.Region,
            City = source.City,
            Street = source.Street,
            StreetNumber = source.StreetNumber,
            PostalCode = source.PostalCode,
            Phones = source.Phones is null ? null : new List<string>(source.Phones),
            Emails = source.Emails is null ? null : new List<string>(source.Emails),
            Phone = source.Phone,
            Phone2 = source.Phone2,
            Phone3 = source.Phone3,
            Email = source.Email,
            Email2 = source.Email2,
            Email3 = source.Email3,
            TaxCode = source.TaxCode,
            VatNumber = source.VatNumber,
            CommissionPercent = source.CommissionPercent,
            DiscountPercent = source.DiscountPercent,
            Notes = source.Notes,
            MaxOrderNumber = source.MaxOrderNumber,
            CompanionIds = source.CompanionIds,
            DocumentsSent = source.DocumentsSent,
            SecondNationality = source.SecondNationality,
            CreatedAt = source.CreatedAt,
            HostCreated = source.HostCreated,
            CreatedBy = source.CreatedBy
        };
    }
}
