using System.Collections.Concurrent;
using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>
/// Keeps the large desk collections in memory after the first read.
/// Individual JSON files stay the source of truth: writes persist first, then
/// the matching index is updated in place. Other collections pass through unchanged.
/// </summary>
public sealed class ClientIndexKeyValueStoreDecorator : IKeyValueStore, IIndexedReadStore, ICacheReload, IDisposable
{
    public const string ClientsCollection = "clients";
    public const string BookingCostsCollection = "booking_costs";
    public const string BookingGuestsCollection = "booking_guests";
    public const string BookingsCollection = "bookings";
    public const string StayGroupsCollection = "stay_groups";
    public const string CancelledBookingsCollection = "cancelled_bookings";
    public const string ExpensesCollection = "expenses";

    private readonly IKeyValueStore _inner;
    private readonly string _dataRoot;
    private readonly ILogger<ClientIndexKeyValueStoreDecorator>? _logger;
    private readonly IListPayloadCache? _payloads;
    private readonly CollectionReadCache _readCache;
    private readonly IndexedCollection<ClientStorageModel> _clients;
    private readonly IndexedCollection<BookingCostStorageModel> _bookingCosts;
    private readonly IndexedCollection<BookingGuestStorageModel> _bookingGuests;
    private readonly IndexedCollection<BookingStorageModel> _bookings;
    private readonly IndexedCollection<StayGroupStorageModel> _stayGroups;
    private readonly IndexedCollection<CancelledBookingStorageModel> _cancelledBookings;
    private readonly IndexedCollection<ExpenseStorageModel> _expenses;
    private readonly Dictionary<string, IIndexedCollection> _indexes;

    public ClientIndexKeyValueStoreDecorator(
        IKeyValueStore inner,
        string dataRoot,
        ILogger<ClientIndexKeyValueStoreDecorator>? logger = null,
        IListPayloadCache? payloads = null,
        SecurePath.SecurePathService? secure = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _dataRoot = dataRoot ?? throw new ArgumentNullException(nameof(dataRoot));
        _logger = logger;
        _payloads = payloads;
        _readCache = new CollectionReadCache(dataRoot, secure);
        _clients = new IndexedCollection<ClientStorageModel>(ClientsCollection, inner, dataRoot, logger, Clone, _readCache);
        _bookingCosts = new IndexedCollection<BookingCostStorageModel>(BookingCostsCollection, inner, dataRoot, logger, Clone, _readCache);
        _bookingGuests = new IndexedCollection<BookingGuestStorageModel>(BookingGuestsCollection, inner, dataRoot, logger, Clone, _readCache);
        _bookings = new IndexedCollection<BookingStorageModel>(BookingsCollection, inner, dataRoot, logger, Clone, _readCache);
        _stayGroups = new IndexedCollection<StayGroupStorageModel>(StayGroupsCollection, inner, dataRoot, logger, Clone, _readCache);
        _cancelledBookings = new IndexedCollection<CancelledBookingStorageModel>(CancelledBookingsCollection, inner, dataRoot, logger, Clone, _readCache);
        _expenses = new IndexedCollection<ExpenseStorageModel>(ExpensesCollection, inner, dataRoot, logger, Clone, _readCache);
        _indexes = new Dictionary<string, IIndexedCollection>(StringComparer.Ordinal)
        {
            [ClientsCollection] = _clients,
            [BookingCostsCollection] = _bookingCosts,
            [BookingGuestsCollection] = _bookingGuests,
            [BookingsCollection] = _bookings,
            [StayGroupsCollection] = _stayGroups,
            [CancelledBookingsCollection] = _cancelledBookings,
            [ExpensesCollection] = _expenses
        };
    }

    public static int LoadParallelism => Math.Clamp(Environment.ProcessorCount * 2, 4, 16);

    public bool IsWarm => _clients.IsWarm;

    public async Task ReloadAllAsync()
    {
        foreach (var index in _indexes.Values)
            await index.ForceReloadAsync();
    }

    public async Task WarmAsync()
    {
        foreach (var collection in _indexes.Keys)
            await GetIndexAsync(collection);
        await ListAsync<Models.ClientStorageModel>(ClientsCollection);
        await ListAsync<Models.BookingStorageModel>(BookingsCollection);
        await ListAsync<Models.BookingCostStorageModel>(BookingCostsCollection);
        await ListAsync<Models.BookingGuestStorageModel>(BookingGuestsCollection);
        await ListAsync<Models.StayGroupStorageModel>(StayGroupsCollection);
        await ListAsync<Models.CancelledBookingStorageModel>(CancelledBookingsCollection);
        await ListAsync<Models.ExpenseStorageModel>(ExpensesCollection);
    }

    public Task ReloadAsync() => ReloadAllAsync();

    public int CachedGuestCount => _clients.Count;

    public bool IsWarmFor(string collectionName)
        => TryGetIndex(collectionName, out var index) && index.IsWarm;

    public int CachedCount(string collectionName)
        => TryGetIndex(collectionName, out var index) ? index.Count : 0;

    public async Task<T?> GetAsync<T>(string collectionName, string id) where T : class
    {
        if (!TryGetTypedIndex<T>(collectionName, out var index))
            return await _inner.GetAsync<T>(collectionName, id);

        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("ID cannot be empty", nameof(id));

        await index.EnsureWarmAsync();
        return index.GetClone(id);
    }

    public async Task<T?> GetByNameAsync<T>(string collectionName, string name) where T : class
    {
        if (!TryGetIndex(collectionName, out _))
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
        if (!TryGetTypedIndex<T>(collectionName, out var index))
            return await _inner.ListAsync<T>(collectionName);

        await index.EnsureWarmAsync();
        return index.ListClones();
    }

    public async Task<string> CreateAsync<T>(string collectionName, string name, T document, bool indexByDocumentId = false) where T : class
    {
        var id = await _inner.CreateAsync(collectionName, name, document, indexByDocumentId);
        if (TryGetIndex(collectionName, out var index))
        {
            await index.RememberAsync(id, document, indexByDocumentId ? id : name);
            InvalidatePayloads(collectionName);
        }
        return id;
    }

    public async Task UseDocumentIdsAsIndexAsync(string collectionName)
    {
        await _inner.UseDocumentIdsAsIndexAsync(collectionName);
        if (TryGetIndex(collectionName, out var index))
        {
            await index.ReloadIndexAsync();
            InvalidatePayloads(collectionName);
        }
    }

    public async Task UpdateAsync<T>(string collectionName, string id, T document) where T : class
    {
        await _inner.UpdateAsync(collectionName, id, document);
        if (TryGetIndex(collectionName, out var index))
        {
            await index.RememberAsync(id, document, indexKey: null);
            InvalidatePayloads(collectionName);
        }
    }

    public async Task PutAsync<T>(string collectionName, string id, T document, string? indexKey = null) where T : class
    {
        await _inner.PutAsync(collectionName, id, document, indexKey);
        if (TryGetIndex(collectionName, out var index))
        {
            await index.RememberAsync(id, document, indexKey, assignIdWhenMissing: true);
            InvalidatePayloads(collectionName);
        }
    }

    public async Task DeleteAsync(string collectionName, string id)
    {
        await _inner.DeleteAsync(collectionName, id);
        if (TryGetIndex(collectionName, out var index))
        {
            await index.RemoveAsync(id);
            InvalidatePayloads(collectionName);
        }
    }

    public async Task<bool> ExistsAsync(string collectionName, string id)
    {
        if (!TryGetIndex(collectionName, out var index))
            return await _inner.ExistsAsync(collectionName, id);

        if (string.IsNullOrWhiteSpace(id))
            return false;

        await index.EnsureWarmAsync();
        return index.Contains(id);
    }

    public async Task DeleteCollectionAsync(string collectionName)
    {
        await _inner.DeleteCollectionAsync(collectionName);
        if (TryGetIndex(collectionName, out var index))
        {
            await index.ClearAndMarkWarmAsync();
            InvalidatePayloads(collectionName);
        }
    }

    public async Task<int> RebuildIndexAsync(string collectionName)
    {
        var count = await _inner.RebuildIndexAsync(collectionName);
        if (TryGetIndex(collectionName, out var index))
        {
            await index.ReloadIndexAsync();
            InvalidatePayloads(collectionName);
        }
        return count;
    }

    public async Task<Dictionary<string, string>> GetIndexAsync(string collectionName)
    {
        if (!TryGetIndex(collectionName, out var index))
            return await _inner.GetIndexAsync(collectionName);

        await index.EnsureWarmAsync();
        return index.CopyIndex();
    }

    public bool Indexes(string collectionName) => TryGetIndex(collectionName, out _);

    public async Task<IReadOnlyList<IndexedDocument<T>>> ListIndexedAsync<T>(string collectionName) where T : class
    {
        if (!TryGetTypedIndex<T>(collectionName, out var index))
            throw new InvalidOperationException($"Collection '{collectionName}' is not indexed in memory.");

        await index.EnsureWarmAsync();
        return index.ListIndexed();
    }

    public async Task<T?> PeekAsync<T>(string collectionName, string id) where T : class
    {
        if (!TryGetTypedIndex<T>(collectionName, out var index))
            return await _inner.GetAsync<T>(collectionName, id);

        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("ID cannot be empty", nameof(id));

        await index.EnsureWarmAsync();
        return index.Peek(id);
    }

    private void InvalidatePayloads(string collectionName)
        => _payloads?.InvalidateTag(collectionName);

    public void Dispose()
    {
        _clients.Dispose();
        _bookingCosts.Dispose();
        _bookingGuests.Dispose();
        _bookings.Dispose();
        _stayGroups.Dispose();
        _cancelledBookings.Dispose();
        _expenses.Dispose();
    }

    private bool TryGetIndex(string collectionName, out IIndexedCollection index)
        => _indexes.TryGetValue(collectionName, out index!);

    private bool TryGetTypedIndex<T>(string collectionName, out IndexedCollection<T> index) where T : class
    {
        if (TryGetIndex(collectionName, out var found) && found is IndexedCollection<T> typed)
        {
            index = typed;
            return true;
        }

        index = null!;
        return false;
    }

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
            CreatedBy = source.CreatedBy,
        PrivacyErased = source.PrivacyErased,
        PrivacyErasedUtc = source.PrivacyErasedUtc,
        AnonymousReference = source.AnonymousReference,
        ComplianceFields = source.ComplianceFields is { Count: > 0 } ? new Dictionary<string, string>(source.ComplianceFields, StringComparer.OrdinalIgnoreCase) : null
        };
    }

    internal static BookingCostStorageModel Clone(BookingCostStorageModel source)
    {
        return new BookingCostStorageModel
        {
            Year = source.Year,
            BookingId = source.BookingId,
            TariffId = source.TariffId,
            Amount = source.Amount,
            Description = source.Description,
            DeletedAt = source.DeletedAt
        };
    }

    internal static BookingGuestStorageModel Clone(BookingGuestStorageModel source)
    {
        return new BookingGuestStorageModel
        {
            Year = source.Year,
            BookingId = source.BookingId,
            ClientId = source.ClientId,
            GuestNumber = source.GuestNumber,
            CoveredByLead = source.CoveredByLead,
            CardState = source.CardState
        };
    }

    internal static BookingStorageModel Clone(BookingStorageModel source)
    {
        return new BookingStorageModel
        {
            Year = source.Year,
            ClientId = source.ClientId,
            BookerId = source.BookerId,
            RoomId = source.RoomId,
            ArrivalDate = source.ArrivalDate,
            DepartureDate = source.DepartureDate,
            Status = source.Status,
            Notes = source.Notes,
            ActualArrivalDate = source.ActualArrivalDate,
            ActualDepartureDate = source.ActualDepartureDate,
            ActualGuestCount = source.ActualGuestCount,
            PrepaidAmount = source.PrepaidAmount,
            PrepaidMethod = source.PrepaidMethod,
            PrepaidReference = source.PrepaidReference,
            ExpectedGuestCount = source.ExpectedGuestCount,
            TariffId = source.TariffId,
            TariffTotalPrice = source.TariffTotalPrice,
            Source = source.Source,
            ExternalReference = source.ExternalReference,
            ChannelRoomIndex = source.ChannelRoomIndex,
            ChannelRoomReference = source.ChannelRoomReference,
            GroupCode = source.GroupCode,
            GroupName = source.GroupName,
            RoomFixed = source.RoomFixed,
            ContinuedFromId = source.ContinuedFromId,
            ContinuedToId = source.ContinuedToId,
            PreAuthReference = source.PreAuthReference,
            PreAuthMethod = source.PreAuthMethod,
            SettlementDate = source.SettlementDate,
            DeletedAt = source.DeletedAt,
            EntryTime = source.EntryTime,
            PrintedInvoiceNumber = source.PrintedInvoiceNumber,
            IssuedInvoiceNumber = source.IssuedInvoiceNumber,
            IssuedReceiptNumber = source.IssuedReceiptNumber,
            GuestFileStatus = source.GuestFileStatus,
            GuestFileReceipt = source.GuestFileReceipt,
            ConfirmationNumber = source.ConfirmationNumber,
            ClosureCategory = source.ClosureCategory,
            BillingPayerIds = source.BillingPayerIds is null ? null : [.. source.BillingPayerIds],
            DefaultBillingPayerId = source.DefaultBillingPayerId,
            BillingParties = source.BillingParties is null ? null : source.BillingParties.Select(party => new BookingPartyStorage
            {
                Role = party.Role,
                ClientId = party.ClientId,
                PayerId = party.PayerId
            }).ToList(),
            CancellationPolicy = source.CancellationPolicy,
            CancellationPolicySource = source.CancellationPolicySource,
            PolicyPenaltyAmount = source.PolicyPenaltyAmount,
            PolicyOutcome = source.PolicyOutcome,
            PolicyOverrideAmount = source.PolicyOverrideAmount,
            PolicyOverrideReason = source.PolicyOverrideReason,
            PolicyOverrideBy = source.PolicyOverrideBy,
            OriginalStayAmount = source.OriginalStayAmount
        };
    }

    internal static StayGroupStorageModel Clone(StayGroupStorageModel source)
        => new() { Name = source.Name };

    internal static CancelledBookingStorageModel Clone(CancelledBookingStorageModel source)
    {
        return new CancelledBookingStorageModel
        {
            Year = source.Year,
            ClientId = source.ClientId,
            RoomId = source.RoomId,
            ArrivalDate = source.ArrivalDate,
            DepartureDate = source.DepartureDate,
            Status = source.Status,
            CancelledAt = source.CancelledAt,
            Notes = source.Notes,
            BookingId = source.BookingId
        };
    }

    internal static ExpenseStorageModel Clone(ExpenseStorageModel source)
    {
        return new ExpenseStorageModel
        {
            Year = source.Year,
            CashRegisterId = source.CashRegisterId,
            Amount = source.Amount,
            Description = source.Description,
            Date = source.Date,
            DeletedAt = source.DeletedAt
        };
    }

    private interface IIndexedCollection : IDisposable
    {
        bool IsWarm { get; }
        int Count { get; }
        Task EnsureWarmAsync();
        Task ForceReloadAsync();
        Task RememberAsync(string id, object document, string? indexKey, bool assignIdWhenMissing = false);
        Task RemoveAsync(string id);
        Task ClearAndMarkWarmAsync();
        Task ReloadIndexAsync();
        bool Contains(string id);
        Dictionary<string, string> CopyIndex();
    }

    private sealed class IndexedCollection<T> : IIndexedCollection where T : class
    {
        private readonly string _collectionName;
        private readonly IKeyValueStore _inner;
        private readonly string _dataRoot;
        private readonly ILogger? _logger;
        private readonly Func<T, T> _clone;
        private readonly CollectionReadCache _readCache;
        private readonly ConcurrentDictionary<string, T> _documents = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _index = new(StringComparer.Ordinal);
        private readonly object _indexLock = new();
        private readonly SemaphoreSlim _warmLock = new(1, 1);
        private volatile bool _warmed;

        public IndexedCollection(
            string collectionName,
            IKeyValueStore inner,
            string dataRoot,
            ILogger? logger,
            Func<T, T> clone,
            CollectionReadCache readCache)
        {
            _collectionName = collectionName;
            _inner = inner;
            _dataRoot = dataRoot;
            _logger = logger;
            _clone = clone;
            _readCache = readCache;
        }

        public bool IsWarm => _warmed;

        public int Count
        {
            get
            {
                lock (_indexLock)
                    return _documents.Count;
            }
        }

        public async Task EnsureWarmAsync()
        {
            if (_warmed)
                return;

            await _warmLock.WaitAsync();
            try
            {
                if (_warmed)
                    return;

                await LoadAsync();
                _warmed = true;
            }
            finally
            {
                _warmLock.Release();
            }
        }

        public T? GetClone(string id)
        {
            lock (_indexLock)
                return _documents.TryGetValue(id, out var document) ? _clone(document) : null;
        }

        public T? Peek(string id)
        {
            lock (_indexLock)
                return _documents.TryGetValue(id, out var document) ? document : null;
        }

        public List<T> ListClones()
        {
            List<KeyValuePair<string, T>> snapshot;
            lock (_indexLock)
                snapshot = _documents.ToList();

            return snapshot
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => _clone(pair.Value))
                .ToList();
        }

        public IReadOnlyList<IndexedDocument<T>> ListIndexed()
        {
            lock (_indexLock)
            {
                var result = new List<IndexedDocument<T>>(_index.Count);
                foreach (var pair in _index)
                {
                    if (_documents.TryGetValue(pair.Value, out var document))
                        result.Add(new IndexedDocument<T>(pair.Key, pair.Value, document));
                }

                return result;
            }
        }

        public Dictionary<string, string> CopyIndex()
        {
            lock (_indexLock)
                return new Dictionary<string, string>(_index, StringComparer.Ordinal);
        }

        public async Task RememberAsync(string id, object document, string? indexKey, bool assignIdWhenMissing = false)
        {
            await _warmLock.WaitAsync();
            try
            {
                if (!_warmed)
                    return;

                var stored = document as T ?? await _inner.GetAsync<T>(_collectionName, id);
                lock (_indexLock)
                {
                    if (stored != null)
                        _documents[id] = _clone(stored);

                    if (!string.IsNullOrWhiteSpace(indexKey))
                        _index[indexKey] = id;
                    else if (assignIdWhenMissing && !_index.Values.Contains(id, StringComparer.Ordinal))
                        _index[id] = id;
                }
            }
            finally
            {
                _warmLock.Release();
            }
        }

        public async Task RemoveAsync(string id)
        {
            await _warmLock.WaitAsync();
            try
            {
                if (!_warmed)
                    return;

                lock (_indexLock)
                {
                    _documents.TryRemove(id, out _);
                    var keys = _index.Where(pair => string.Equals(pair.Value, id, StringComparison.Ordinal))
                        .Select(pair => pair.Key)
                        .ToList();
                    foreach (var key in keys)
                        _index.Remove(key);
                }
            }
            finally
            {
                _warmLock.Release();
            }
        }

        public async Task ClearAndMarkWarmAsync()
        {
            await _warmLock.WaitAsync();
            try
            {
                lock (_indexLock)
                {
                    _documents.Clear();
                    _index.Clear();
                }
                _warmed = true;
                PersistReadCache();
            }
            finally
            {
                _warmLock.Release();
            }
        }

        public async Task ReloadIndexAsync()
        {
            await _warmLock.WaitAsync();
            try
            {
                if (!_warmed)
                    return;

                await LoadIndexAsync();
            }
            finally
            {
                _warmLock.Release();
            }
        }

        public async Task ForceReloadAsync()
        {
            await _warmLock.WaitAsync();
            try
            {
                lock (_indexLock)
                    _documents.Clear();
                _warmed = false;
                _readCache.Invalidate(_collectionName);
                await LoadAsync();
                _warmed = true;
            }
            finally
            {
                _warmLock.Release();
            }
        }

        public bool Contains(string id)
        {
            lock (_indexLock)
                return _documents.ContainsKey(id);
        }

        public void Dispose() => _warmLock.Dispose();

        private async Task LoadAsync()
        {
            var loaded = new ConcurrentDictionary<string, T>(StringComparer.Ordinal);
            if (_readCache.TryLoad<T>(_collectionName, out var cached))
            {
                foreach (var pair in cached)
                    loaded[pair.Key] = _clone(pair.Value);
                _logger?.LogInformation("Warmed {Collection} from the read cache with {Count} documents", _collectionName, loaded.Count);
            }
            else
            {
                var ids = EnumerateIds();
                if (ids.Count > 0)
                {
                    var options = new ParallelOptions { MaxDegreeOfParallelism = LoadParallelism };
                    await Parallel.ForEachAsync(ids, options, async (id, _) =>
                    {
                        try
                        {
                            var document = await _inner.GetAsync<T>(_collectionName, id);
                            if (document != null)
                                loaded[id] = _clone(document);
                        }
                        catch (Exception ex)
                        {
                            _logger?.LogError(ex, "Could not warm {Collection} {Id} into the in-memory index", _collectionName, id);
                        }
                    });
                }

                PersistReadCache(loaded);
            }

            lock (_indexLock)
            {
                _documents.Clear();
                foreach (var pair in loaded)
                    _documents[pair.Key] = pair.Value;
            }

            await LoadIndexAsync();
            _logger?.LogInformation("Warmed {Collection} index with {Count} documents", _collectionName, loaded.Count);
        }

        private void PersistReadCache(ConcurrentDictionary<string, T>? source = null)
        {
            try
            {
                Dictionary<string, T> snapshot;
                if (source is not null)
                {
                    snapshot = source.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                }
                else
                {
                    lock (_indexLock)
                        snapshot = _documents.ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
                }

                _readCache.Save(_collectionName, snapshot);
            }
            catch (Exception ex)
            {
                _readCache.Invalidate(_collectionName);
                _logger?.LogWarning(ex, "Could not write the {Collection} read cache", _collectionName);
            }
        }

        private async Task LoadIndexAsync()
        {
            var loaded = await _inner.GetIndexAsync(_collectionName);
            lock (_indexLock)
            {
                _index.Clear();
                foreach (var pair in loaded)
                    _index[pair.Key] = pair.Value;
            }
        }

        private List<string> EnumerateIds()
        {
            var collectionPath = Path.Combine(_dataRoot, "collections", _collectionName);
            if (!Directory.Exists(collectionPath))
                return new List<string>();

            return Directory.GetFiles(collectionPath, "*.json", SearchOption.AllDirectories)
                .Where(path => !HotelDruid.Shared.StoreLayout.IsCollectionMetaFile(Path.GetFileName(path)))
                .Select(path => Path.GetFileNameWithoutExtension(path))
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.Ordinal)
                .ToList()!;
        }
    }
}
