using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using System.Text.Json;

namespace HotelDruid.Api.Services.ExportImport;

/// <summary>
/// Distributes imported data to appropriate API endpoints
/// Currently handles rooms; will be extended for other entities
/// </summary>
public class ApiDistributor : IApiDistributor
{
    private readonly IKeyValueStore _store;
    private readonly ISystemConfigurationStore _systemConfigurationStore;
    private readonly ICanonicalMapper _canonicalMapper;
    private readonly IFinancialPostingService? _ledger;
    private readonly ILedgerRepository? _ledgerRepository;
    private readonly IBookingLedgerIndexRepository? _bookingLedgerIndex;
    private readonly BookingService _bookings;
    private readonly ILogger<ApiDistributor> _logger;
    private readonly Dictionary<string, string> _ids = new(StringComparer.OrdinalIgnoreCase);

    public ApiDistributor(
        IKeyValueStore store,
        ISystemConfigurationStore systemConfigurationStore,
        ICanonicalMapper canonicalMapper,
        ILogger<ApiDistributor> logger,
        IFinancialPostingService? ledger = null,
        ILedgerRepository? ledgerRepository = null,
        IBookingLedgerIndexRepository? bookingLedgerIndex = null,
        BookingService? bookings = null)
    {
        _store = store;
        _systemConfigurationStore = systemConfigurationStore;
        _canonicalMapper = canonicalMapper;
        _ledger = ledger;
        _ledgerRepository = ledgerRepository;
        _bookingLedgerIndex = bookingLedgerIndex;
        _bookings = bookings ?? new BookingService(store);
        _logger = logger;
    }

    public async Task<DistributionResult> DistributeAsync(
        Dictionary<string, CanonicalData> data)
    {
        var results = new Dictionary<string, TableImportResult>();
        var errors = new List<ImportError>();
        var totalImported = 0;
        var phpTables = new List<PhpTable>();
        List<RoleConfirmation>? roles = null;
        _ids.Clear();

        foreach (var (sourceTableName, tableData) in data.OrderBy(pair => ImportRank(_canonicalMapper.NormalizeTableName(string.IsNullOrWhiteSpace(pair.Value.TableName) ? pair.Key : pair.Value.TableName))))
        {
            try
            {
                var sourceName = string.IsNullOrWhiteSpace(tableData.TableName) ? sourceTableName : tableData.TableName;
                var normalizedTable = _canonicalMapper.NormalizeTableName(sourceName);
                var year = _canonicalMapper.GetTableYear(sourceName);
                if (normalizedTable == "expenses" && year != null)
                    normalizedTable = "cash_journal";
                if (PhpHotelImporter.Handles(normalizedTable, year, tableData))
                {
                    phpTables.Add(new PhpTable(sourceName, normalizedTable, year, tableData));
                    continue;
                }

                switch (normalizedTable)
                {
                    case "rooms":
                        var roomResult = await ImportRoomsAsync(tableData);
                        results[normalizedTable] = roomResult;
                        if (roomResult.Success)
                            totalImported += roomResult.ImportedCount;
                        else if (roomResult.ErrorMessage != null)
                            errors.Add(new ImportError(normalizedTable, roomResult.ErrorMessage));
                        break;
                    case "assets":
                        var assetsResult = await ImportAssetsAsync(tableData);
                        results[normalizedTable] = assetsResult;
                        if (assetsResult.Success) totalImported += assetsResult.ImportedCount;
                        else if (assetsResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, assetsResult.ErrorMessage));
                        break;
                    case "warehouses":
                        var whResult = await ImportWarehousesAsync(tableData);
                        results[normalizedTable] = whResult;
                        if (whResult.Success) totalImported += whResult.ImportedCount;
                        else if (whResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, whResult.ErrorMessage));
                        break;
                    case "inventory":
                        var invResult = await ImportInventoryAsync(tableData);
                        results[normalizedTable] = invResult;
                        if (invResult.Success) totalImported += invResult.ImportedCount;
                        else if (invResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, invResult.ErrorMessage));
                        break;
                    case "clients":
                        var clientResult = await ImportStoredAsync<ClientStorageModel>("clients", tableData, rememberId: true);
                        results[normalizedTable] = clientResult;
                        if (clientResult.Success) totalImported += clientResult.ImportedCount;
                        else if (clientResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, clientResult.ErrorMessage));
                        break;
                    case "cash_registers":
                        var registerResult = await ImportStoredAsync<CashRegisterStorageModel>("cash_registers", tableData, rememberId: true);
                        results[normalizedTable] = registerResult;
                        if (registerResult.Success) totalImported += registerResult.ImportedCount;
                        else if (registerResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, registerResult.ErrorMessage));
                        break;
                    case "tariffs":
                        var tariffResult = await ImportStoredAsync<TariffStorageModel>("tariffs", tableData, rememberId: true);
                        results[normalizedTable] = tariffResult;
                        if (tariffResult.Success) totalImported += tariffResult.ImportedCount;
                        else if (tariffResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, tariffResult.ErrorMessage));
                        break;
                    case "tariff_cost_profiles":
                        var costProfileResult = await ImportStoredAsync<TariffCostProfileStorageModel>("tariff_cost_profiles", tableData, rememberId: true);
                        results[normalizedTable] = costProfileResult;
                        if (costProfileResult.Success) totalImported += costProfileResult.ImportedCount;
                        else if (costProfileResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, costProfileResult.ErrorMessage));
                        break;
                    case "tariff_cost_overrides":
                        var costOverrideResult = await ImportStoredAsync<TariffCostOverrideStorageModel>("tariff_cost_overrides", tableData, rememberId: true);
                        results[normalizedTable] = costOverrideResult;
                        if (costOverrideResult.Success) totalImported += costOverrideResult.ImportedCount;
                        else if (costOverrideResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, costOverrideResult.ErrorMessage));
                        break;
                    case "tariff_channel_commissions":
                        var commissionResult = await ImportStoredAsync<TariffChannelCommissionStorageModel>("tariff_channel_commissions", tableData, rememberId: true);
                        results[normalizedTable] = commissionResult;
                        if (commissionResult.Success) totalImported += commissionResult.ImportedCount;
                        else if (commissionResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, commissionResult.ErrorMessage));
                        break;
                    case "years":
                        results[sourceTableName] = new TableImportResult(sourceTableName, 0, true);
                        break;
                    case "booking_costs":
                        var costResult = await ImportStoredAsync<BookingCostStorageModel>("booking_costs", tableData, rememberId: true);
                        results[normalizedTable] = costResult;
                        if (costResult.Success) totalImported += costResult.ImportedCount;
                        else if (costResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, costResult.ErrorMessage));
                        break;
                    case "booking_guests":
                        var guestResult = await ImportStoredAsync<BookingGuestStorageModel>("booking_guests", tableData, rememberId: true);
                        results[normalizedTable] = guestResult;
                        if (guestResult.Success) totalImported += guestResult.ImportedCount;
                        else if (guestResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, guestResult.ErrorMessage));
                        break;
                    case "expenses":
                        var expenseResult = await ImportStoredAsync<ExpenseStorageModel>("expenses", tableData, rememberId: true);
                        results[normalizedTable] = expenseResult;
                        if (expenseResult.Success) totalImported += expenseResult.ImportedCount;
                        else if (expenseResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, expenseResult.ErrorMessage));
                        break;
                    case "cancelled_bookings":
                        var cancelledResult = await ImportStoredAsync<CancelledBookingStorageModel>("cancelled_bookings", tableData, rememberId: true);
                        results[normalizedTable] = cancelledResult;
                        if (cancelledResult.Success) totalImported += cancelledResult.ImportedCount;
                        else if (cancelledResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, cancelledResult.ErrorMessage));
                        break;
                    case "ledger_entries":
                        var ledgerResult = await ImportLedgerAsync(tableData);
                        results[normalizedTable] = ledgerResult;
                        if (ledgerResult.Success) totalImported += ledgerResult.ImportedCount;
                        else if (ledgerResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, ledgerResult.ErrorMessage));
                        break;
                    case "bookings":
                        var bookingResult = await ImportBookingsAsync(tableData);
                        results[normalizedTable] = bookingResult;
                        if (bookingResult.Success) totalImported += bookingResult.ImportedCount;
                        else if (bookingResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, bookingResult.ErrorMessage));
                        break;
                    case "system_configuration":
                        var configResult = await ImportSystemConfigurationAsync(tableData);
                        results[normalizedTable] = configResult;
                        if (configResult.Success) totalImported += configResult.ImportedCount;
                        else if (configResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, configResult.ErrorMessage));
                        break;
                    case "billing_payers":
                        var payerResult = await ImportStoredAsync<BillingPayerStorage>("billing_payers", tableData, rememberId: true);
                        results[normalizedTable] = payerResult;
                        if (payerResult.Success) totalImported += payerResult.ImportedCount;
                        else if (payerResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, payerResult.ErrorMessage));
                        break;
                    case "billing_documents":
                        var billingDocResult = await ImportBillingKeepIdAsync<BillingDocumentStorage>("billing_documents", tableData);
                        results[normalizedTable] = billingDocResult;
                        if (billingDocResult.Success) totalImported += billingDocResult.ImportedCount;
                        else if (billingDocResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, billingDocResult.ErrorMessage));
                        break;
                    case "billing_issued":
                        var issuedResult = await ImportBillingKeepIdAsync<BillingIssuedSnapshotStorage>("billing_issued", tableData);
                        results[normalizedTable] = issuedResult;
                        if (issuedResult.Success) totalImported += issuedResult.ImportedCount;
                        else if (issuedResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, issuedResult.ErrorMessage));
                        break;
                    case "billing_sequences":
                        var sequenceResult = await ImportStoredAsync<BillingSequenceStorage>("billing_sequences", tableData, rememberId: true);
                        results[normalizedTable] = sequenceResult;
                        if (sequenceResult.Success) totalImported += sequenceResult.ImportedCount;
                        else if (sequenceResult.ErrorMessage != null) errors.Add(new ImportError(normalizedTable, sequenceResult.ErrorMessage));
                        break;

                    default:
                        _logger.LogInformation("Skipping table {TableName}; it is not one of the Blazor books.", sourceTableName);
                        results[sourceTableName] = new TableImportResult(sourceTableName, 0, true);
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error distributing table {TableName}", sourceTableName);
                errors.Add(new ImportError(sourceTableName, ex.Message));
            }
        }

        if (phpTables.Count > 0)
        {
            var chartConfig = await _systemConfigurationStore.GetAsync();
            var chart = AccountChart.ResolveOrUsali(chartConfig?.AccountingStandard, chartConfig?.AccountCodes);
            var phpResult = await new PhpHotelImporter(_store, _ledger, _logger, chart, _bookings).ImportAsync(phpTables);
            totalImported += phpResult.TotalImported;
            foreach (var (name, result) in phpResult.ByTable)
                results[name] = result;
            errors.AddRange(phpResult.Errors);
            roles = phpResult.Roles;
        }

        return new DistributionResult(
            TotalImported: totalImported,
            ByTable: results,
            Errors: errors,
            Roles: roles
        );
    }

    private async Task<TableImportResult> ImportRoomsAsync(CanonicalData tableData)
    {
        try
        {
            _logger.LogInformation("Importing {Count} rooms", tableData.RowCount);

            // Convert canonical data to RoomDto objects
            var rooms = _canonicalMapper.FromCanonical(tableData);
            var nameCounts = rooms
                .Where(room => !string.IsNullOrWhiteSpace(room.Name))
                .GroupBy(room => room.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

            var importedCount = 0;
            var storedRooms = new List<(string Id, RoomDto Room)>();
            
            foreach (var room in rooms)
            {
                try
                {
                    if (string.IsNullOrEmpty(room.Name))
                    {
                        _logger.LogWarning("Skipping room without name");
                        continue;
                    }

                    var storedRoom = room with { Id = null, NeighboringRooms = null };
                    var existingId = await FindRoomByPlaceAsync(room.Name, room.HouseNumber);
                    var newId = existingId ?? await _store.CreateAsync<RoomDto>("rooms", room.Name, storedRoom, indexByDocumentId: true);
                    if (existingId is not null)
                        await _store.UpdateAsync<RoomDto>("rooms", existingId, storedRoom);
                    Remember(room.Id, newId);
                    if (!string.IsNullOrWhiteSpace(room.HouseNumber))
                        Remember($"{room.HouseNumber.Trim()}/{room.Name.Trim()}", newId);
                    if (nameCounts.GetValueOrDefault(room.Name.Trim()) == 1)
                        Remember(room.Name, newId);
                    storedRooms.Add((newId, room));

                    importedCount++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error storing room {RoomName}", room.Name);
                    throw;
                }
            }

            foreach (var (id, room) in storedRooms)
            {
                var neighbors = RemapList(room.NeighboringRooms);
                if (string.IsNullOrWhiteSpace(neighbors))
                    continue;
                await _store.UpdateAsync<RoomDto>("rooms", id, room with { Id = null, NeighboringRooms = neighbors });
            }

            _logger.LogInformation("Successfully imported {Count} rooms", importedCount);

            return new TableImportResult(
                TableName: "rooms",
                ImportedCount: importedCount,
                Success: true
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing rooms table");
            return new TableImportResult(
                TableName: "rooms",
                ImportedCount: 0,
                Success: false,
                ErrorMessage: ex.Message
            );
        }
    }

    private async Task<TableImportResult> ImportAssetsAsync(CanonicalData tableData)
    {
        try
        {
            _logger.LogInformation("Importing {Count} assets", tableData.RowCount);
            var assets = _canonicalMapper.FromCanonicalAssets(tableData);
            var imported = 0;
            foreach (var asset in assets)
            {
                if (string.IsNullOrEmpty(asset.Name)) { _logger.LogWarning("Skipping asset without name"); continue; }
                try
                {
                    var newId = await _store.CreateAsync<AssetDto>("assets", asset.Name, asset with { Id = null });
                    Remember(asset.Id, newId);
                    Remember(asset.Name, newId);
                    imported++;
                }
                catch (InvalidOperationException)
                {
                    var existing = await _store.GetByNameAsync<AssetDto>("assets", asset.Name);
                    if (existing?.Id != null) { await _store.UpdateAsync<AssetDto>("assets", existing.Id, asset with { Id = null }); Remember(asset.Id, existing.Id); Remember(asset.Name, existing.Id); imported++; }
                }
            }

            return new TableImportResult(TableName: "assets", ImportedCount: imported, Success: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing assets");
            return new TableImportResult(TableName: "assets", ImportedCount: 0, Success: false, ErrorMessage: ex.Message);
        }
    }

    private async Task<TableImportResult> ImportWarehousesAsync(CanonicalData tableData)
    {
        try
        {
            _logger.LogInformation("Importing {Count} warehouses", tableData.RowCount);
            var items = _canonicalMapper.FromCanonicalWarehouses(tableData);
            var imported = 0;
            foreach (var w in items)
            {
                if (string.IsNullOrEmpty(w.Name)) { _logger.LogWarning("Skipping warehouse without name"); continue; }
                try
                {
                    var newId = await _store.CreateAsync<WarehouseDto>("warehouses", w.Name, w with { Id = null });
                    Remember(w.Id, newId);
                    Remember(w.Name, newId);
                    imported++;
                }
                catch (InvalidOperationException)
                {
                    var existing = await _store.GetByNameAsync<WarehouseDto>("warehouses", w.Name);
                    if (existing?.Id != null) { await _store.UpdateAsync<WarehouseDto>("warehouses", existing.Id, w with { Id = null }); Remember(w.Id, existing.Id); Remember(w.Name, existing.Id); imported++; }
                }
            }

            return new TableImportResult(TableName: "warehouses", ImportedCount: imported, Success: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing warehouses");
            return new TableImportResult(TableName: "warehouses", ImportedCount: 0, Success: false, ErrorMessage: ex.Message);
        }
    }

    private async Task<TableImportResult> ImportInventoryAsync(CanonicalData tableData)
    {
        try
        {
            _logger.LogInformation("Importing {Count} inventory rows", tableData.RowCount);
            var items = _canonicalMapper.FromCanonicalInventory(tableData);
            var imported = 0;
            foreach (var inv in items)
            {
                if (string.IsNullOrEmpty(inv.AssetId)) { _logger.LogWarning("Skipping inventory without asset reference"); continue; }
                var stored = inv with
                {
                    AssetId = Remap(inv.AssetId),
                    RoomId = Remap(inv.RoomId),
                    WarehouseId = Remap(inv.WarehouseId)
                };
                var canonicalKey = $"inv-{stored.AssetId}-{stored.RoomId}-{stored.WarehouseId}";
                var key = CanonicalReferences.IsStoreId(inv.Id) || string.IsNullOrWhiteSpace(inv.Id)
                    ? canonicalKey
                    : inv.Id!;
                try
                {
                    await _store.CreateAsync<InventoryDto>("inventory", key, stored with { Id = null });
                    imported++;
                }
                catch (InvalidOperationException)
                {
                    var existing = await _store.GetByNameAsync<InventoryDto>("inventory", key);
                    if (existing?.Id != null) { await _store.UpdateAsync<InventoryDto>("inventory", existing.Id, stored with { Id = null }); imported++; }
                }
            }

            return new TableImportResult(TableName: "inventory", ImportedCount: imported, Success: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing inventory");
            return new TableImportResult(TableName: "inventory", ImportedCount: 0, Success: false, ErrorMessage: ex.Message);
        }
    }

    private async Task<TableImportResult> ImportBookingsAsync(CanonicalData tableData)
    {
        try
        {
            _logger.LogInformation("Importing {Count} bookings", tableData.RowCount);
            var bookings = _canonicalMapper.FromCanonicalBookings(tableData);
            var imported = 0;

            foreach (var booking in bookings)
            {
                if (booking.Year <= 0 || string.IsNullOrWhiteSpace(booking.ClientId) || !booking.ArrivalDate.HasValue || !booking.DepartureDate.HasValue)
                {
                    _logger.LogWarning("Skipping invalid booking row. Year={Year}, ClientId={ClientId}", booking.Year, booking.ClientId);
                    continue;
                }

                var fileKey = booking.Id;
                var logicalKey = !string.IsNullOrWhiteSpace(fileKey) && !CanonicalReferences.IsStoreId(fileKey)
                    ? $"{booking.Year}_{fileKey}"
                    : null;

                var storage = new BookingStorageModel
                {
                    Year = booking.Year,
                    ClientId = Remap(booking.ClientId),
                    RoomId = Remap(booking.RoomId),
                    ArrivalDate = booking.ArrivalDate,
                    DepartureDate = booking.DepartureDate,
                    Status = booking.Status,
                    Notes = booking.Notes,
                    ActualArrivalDate = booking.ActualArrivalDate,
                    ActualDepartureDate = booking.ActualDepartureDate,
                    ActualGuestCount = booking.ActualGuestCount,
                    PrepaidAmount = booking.PrepaidAmount,
                    PrepaidMethod = booking.PrepaidMethod,
                    ExpectedGuestCount = booking.ExpectedGuestCount,
                    TariffId = Remap(booking.TariffId),
                    TariffTotalPrice = booking.TariffTotalPrice,
                    ConfirmationNumber = booking.ConfirmationNumber,
                    EntryTime = booking.EntryTime,
                    ClosureCategory = booking.ClosureCategory,
                    BillingPayerIds = booking.BillingPayerIds,
                    DefaultBillingPayerId = booking.DefaultBillingPayerId,
                    BillingParties = booking.BillingParties?.Select(party => new BookingPartyStorage
                    {
                        Role = party.Role,
                        ClientId = party.ClientId,
                        PayerId = party.PayerId
                    }).ToList()
                };

                var newId = await ImportBookingRowAsync(logicalKey, storage);
                Remember(fileKey, newId);
                imported++;
            }

            await _bookings.AssignMissingNumbersAsync();
            var overlaps = await _bookings.FindOverlapsAsync();
            if (overlaps.Count > 0)
                _logger.LogWarning("Imported bookings include {Count} overlapping stay pair(s). History was kept.", overlaps.Count);

            return new TableImportResult(TableName: "bookings", ImportedCount: imported, Success: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing bookings");
            return new TableImportResult(TableName: "bookings", ImportedCount: 0, Success: false, ErrorMessage: ex.Message);
        }
    }

    private async Task<TableImportResult> ImportSystemConfigurationAsync(CanonicalData tableData)
    {
        try
        {
            if (tableData.RowCount <= 0 || tableData.Rows.Count == 0)
            {
                return new TableImportResult(TableName: "system_configuration", ImportedCount: 0, Success: true);
            }

            var firstRow = tableData.Rows[0];
            var json = JsonSerializer.Serialize(firstRow);
            var imported = JsonSerializer.Deserialize<SystemConfiguration>(json, new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            });

            if (imported is null)
            {
                return new TableImportResult(
                    TableName: "system_configuration",
                    ImportedCount: 0,
                    Success: false,
                    ErrorMessage: "Failed to deserialize system configuration row.");
            }

            await _systemConfigurationStore.SaveAsync(imported);

            return new TableImportResult(TableName: "system_configuration", ImportedCount: 1, Success: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error importing system configuration");
            return new TableImportResult(
                TableName: "system_configuration",
                ImportedCount: 0,
                Success: false,
                ErrorMessage: ex.Message);
        }
    }

    private static int ImportRank(string table) => table switch
    {
        "system_configuration" => 0,
        "cash_registers" or "clients" or "rooms" or "assets" or "warehouses" or "tariffs"
            or "tariff_cost_profiles" or "tariff_cost_overrides" or "tariff_channel_commissions" => 1,
        "inventory" => 2,
        "bookings" or "cancelled_bookings" => 3,
        "booking_costs" or "booking_guests" or "expenses" => 4,
        "ledger_entries" => 5,
        "billing_payers" or "billing_sequences" => 6,
        "billing_documents" or "billing_issued" => 7,
        _ => 8
    };

    private async Task<TableImportResult> ImportBillingKeepIdAsync<T>(string collection, CanonicalData data) where T : class
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var imported = 0;
        foreach (var row in data.Rows)
        {
            var id = Text(row, "blazorId") ?? Text(row, "id") ?? Text(row, "documentId");
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var model = JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(row), options);
            if (model is null)
                continue;
            var indexKey = Text(row, "indexName") ?? id;
            await _store.PutAsync(collection, id, model, indexKey);
            imported++;
        }

        return new TableImportResult(collection, imported, true);
    }

    private async Task<TableImportResult> ImportStoredAsync<T>(
        string collection,
        CanonicalData data,
        bool rememberId) where T : class
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var imported = 0;
        var saved = new List<(string Id, T Model)>();
        foreach (var row in data.Rows)
        {
            var fileId = Text(row, "id");
            var legacyId = Text(row, "blazorId");
            var indexName = Text(row, "indexName");
            var indexKey = new[] { indexName, fileId }.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value) && !CanonicalReferences.IsStoreId(value));
            var model = JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(row), options);
            if (model is null)
                continue;
            RemapReferences(model);

            if (collection == "clients" && model is ClientStorageModel client)
            {
                var existingClientId = await FindClientByCanonicalLabelAsync(indexKey ?? fileId, client);
                if (existingClientId is not null)
                {
                    await _store.UpdateAsync(collection, existingClientId, model);
                    if (rememberId)
                    {
                        Remember(fileId, existingClientId);
                        Remember(legacyId, existingClientId);
                        Remember(indexName, existingClientId);
                    }
                    saved.Add((existingClientId, model));
                    imported++;
                    continue;
                }
            }

            try
            {
                var newId = indexKey is null
                    ? await _store.CreateAsync(collection, Guid.NewGuid().ToString("N"), model, indexByDocumentId: true)
                    : await _store.CreateAsync(collection, indexKey, model);
                if (rememberId)
                {
                    Remember(fileId, newId);
                    Remember(legacyId, newId);
                    Remember(indexName, newId);
                }
                saved.Add((newId, model));
                imported++;
            }
            catch (InvalidOperationException) when (indexKey is not null)
            {
                var index = await _store.GetIndexAsync(collection);
                if (index.TryGetValue(indexKey, out var existingId))
                {
                    await _store.UpdateAsync(collection, existingId, model);
                    if (rememberId)
                    {
                        Remember(fileId, existingId);
                        Remember(legacyId, existingId);
                        Remember(indexName, existingId);
                    }
                    saved.Add((existingId, model));
                    imported++;
                }
            }
        }

        if (typeof(T).GetProperty("CompanionIds") is not null)
        {
            foreach (var (id, model) in saved)
            {
                var current = ReadString(model, "CompanionIds");
                var mapped = RemapList(current);
                if (string.Equals(mapped, current, StringComparison.Ordinal))
                    continue;
                SetString(model, "CompanionIds", mapped);
                await _store.UpdateAsync(collection, id, model);
            }
        }

        return new TableImportResult(collection, imported, true);
    }

    private async Task<TableImportResult> ImportLedgerAsync(CanonicalData data)
    {
        if (_ledgerRepository is null)
            return new TableImportResult("ledger_entries", 0, false, "Ledger repository is not available.");

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        var journals = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var byDate = new Dictionary<DateOnly, List<LedgerEntry>>();
        foreach (var row in data.Rows)
        {
            var entry = JsonSerializer.Deserialize<LedgerEntry>(JsonSerializer.Serialize(row), options);
            if (entry is null || entry.Timestamp == default)
                continue;
            entry.BookingId = string.IsNullOrWhiteSpace(entry.BookingId) ? null : Remap(entry.BookingId);
            entry.CashRegisterId = string.IsNullOrWhiteSpace(entry.CashRegisterId) ? null : Remap(entry.CashRegisterId);
            entry.SourceId = string.IsNullOrWhiteSpace(entry.SourceId) ? null : Remap(entry.SourceId);
            entry.JournalId = NewJournalId(entry.JournalId, journals);
            var day = DateOnly.FromDateTime(entry.Timestamp);
            if (!byDate.TryGetValue(day, out var list))
                byDate[day] = list = [];
            list.Add(entry);
        }

        var indexes = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        foreach (var (day, list) in byDate)
        {
            var ordered = list.OrderBy(entry => entry.Sequence).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                ordered[i].Sequence = i + 1;
                ordered[i].Id = $"ledger_{day:yyyyMMdd}_{i + 1:D6}";
                if (!string.IsNullOrWhiteSpace(ordered[i].BookingId))
                {
                    if (!indexes.TryGetValue(ordered[i].BookingId!, out var ids))
                        indexes[ordered[i].BookingId!] = ids = [];
                    ids.Add(ordered[i].Id!);
                }

                count++;
            }

            await _ledgerRepository.SaveSnapshotAsync(day.ToDateTime(TimeOnly.MinValue), new LedgerSnapshot
            {
                Date = day.ToDateTime(TimeOnly.MinValue),
                Timestamp = DateTime.UtcNow,
                Entries = ordered,
                SequenceAt = ordered.Count
            });
        }

        if (_bookingLedgerIndex is not null)
        {
            foreach (var (bookingId, ids) in indexes)
                await _bookingLedgerIndex.ReplaceAsync(bookingId, ids);
        }

        return new TableImportResult("ledger_entries", count, true);
    }

    /// <summary>
    /// A booking already on this hotel is the same stay when the client, room, and dates match.
    /// The desk stores that stay under its own key, so a restore updates that stay.
    /// </summary>
    private async Task<string> ImportBookingRowAsync(string? logicalKey, BookingStorageModel storage)
    {
        var index = await _store.GetIndexAsync("bookings");
        if (logicalKey is not null && index.ContainsKey(logicalKey))
        {
            var (updatedId, _) = await _bookings.ImportAsync(logicalKey, storage);
            return updatedId;
        }

        var stayId = await FindBookingByStayAsync(storage);
        if (stayId is not null)
        {
            var stayKey = index.FirstOrDefault(pair => string.Equals(pair.Value, stayId, StringComparison.OrdinalIgnoreCase)).Key;
            if (!string.IsNullOrWhiteSpace(stayKey))
            {
                var (updatedId, _) = await _bookings.ImportAsync(stayKey, storage);
                return updatedId;
            }
        }

        var (newId, _) = await _bookings.ImportAsync(logicalKey, storage, indexByDocumentId: logicalKey is null);
        return newId;
    }

    private async Task<string?> FindBookingByStayAsync(BookingStorageModel incoming)
    {
        string? found = null;
        foreach (var id in (await _store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var booking = await _store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null || booking.DeletedAt.HasValue)
                continue;
            if (!string.Equals(booking.ClientId, incoming.ClientId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(booking.RoomId, incoming.RoomId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (booking.ArrivalDate != incoming.ArrivalDate || booking.DepartureDate != incoming.DepartureDate)
                continue;
            if (found is not null)
                return null;
            found = id;
        }

        return found;
    }

    private async Task<string?> FindClientByCanonicalLabelAsync(string? label, ClientStorageModel incoming)
    {
        var index = await _store.GetIndexAsync("clients");
        if (!string.IsNullOrWhiteSpace(label) && index.TryGetValue(label, out var indexed))
            return indexed;

        string? found = null;
        foreach (var id in index.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var client = await _store.GetAsync<ClientStorageModel>("clients", id);
            if (client is null || !ClientMatchesLabel(client, label, incoming))
                continue;
            if (found is not null)
                return null;
            found = id;
        }

        return found;
    }

    private static bool ClientMatchesLabel(ClientStorageModel stored, string? label, ClientStorageModel incoming)
    {
        var storedLabel = ClientLabel(stored);
        if (storedLabel.Length == 0)
            return false;
        if (!string.IsNullOrWhiteSpace(label))
        {
            return string.Equals(storedLabel, label, StringComparison.OrdinalIgnoreCase)
                || string.Equals($"{storedLabel} <{stored.Email}>", label, StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(storedLabel, ClientLabel(incoming), StringComparison.OrdinalIgnoreCase);
    }

    private static string ClientLabel(ClientStorageModel client)
    {
        var last = client.LastName?.Trim() ?? "";
        var first = client.FirstName?.Trim() ?? "";
        if (last.Length > 0 && first.Length > 0)
            return $"{last}, {first}";
        if (last.Length > 0)
            return last;
        return client.Email?.Trim() ?? "";
    }

    private async Task<string?> FindRoomByPlaceAsync(string name, string? house)
    {
        await _store.UseDocumentIdsAsIndexAsync("rooms");
        var index = await _store.GetIndexAsync("rooms");
        foreach (var id in index.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var stored = await _store.GetAsync<RoomStorageModel>("rooms", id);
            if (stored is null)
                continue;
            var sameName = string.Equals((stored.Name ?? "").Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase);
            var sameHouse = string.Equals((stored.HouseNumber ?? "").Trim(), (house ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
            if (sameName && sameHouse)
                return id;
        }

        return null;
    }

    private void Remember(string? oldId, string newId)
    {
        if (!string.IsNullOrWhiteSpace(oldId))
            _ids[oldId] = newId;
    }

    private string? Remap(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return id;
        return _ids.TryGetValue(id, out var mapped) ? mapped : id;
    }

    private static string NewJournalId(string? current, Dictionary<string, string> journals)
    {
        var key = string.IsNullOrWhiteSpace(current) ? Guid.NewGuid().ToString("N") : current.Trim();
        if (!journals.TryGetValue(key, out var created))
        {
            created = Guid.NewGuid().ToString("N");
            journals[key] = created;
        }

        return created;
    }

    private void RemapReferences(object model)
    {
        foreach (var name in new[] { "BookingId", "ClientId", "RoomId", "TariffId", "CashRegisterId", "AssetId", "WarehouseId", "TargetId", "SourceId" })
        {
            var property = model.GetType().GetProperty(name);
            if (property is null || property.PropertyType != typeof(string))
                continue;
            property.SetValue(model, Remap(property.GetValue(model) as string));
        }
    }

    private string? RemapList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return raw;
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Remap)
            .Where(part => !string.IsNullOrWhiteSpace(part));
        var joined = string.Join(",", parts);
        return string.IsNullOrWhiteSpace(joined) ? null : joined;
    }

    private static string? Text(Dictionary<string, object?> row, string key)
    {
        if (!row.TryGetValue(key, out var value) || value is null)
            return null;
        if (value is JsonElement element)
            return element.ValueKind == JsonValueKind.String ? element.GetString() : element.ToString();
        return value.ToString();
    }

    private static string? ReadString(object model, string propertyName)
    {
        var property = model.GetType().GetProperty(propertyName);
        return property?.GetValue(model) as string;
    }

    private static void SetString(object model, string propertyName, string? value)
    {
        model.GetType().GetProperty(propertyName)?.SetValue(model, value);
    }
}

