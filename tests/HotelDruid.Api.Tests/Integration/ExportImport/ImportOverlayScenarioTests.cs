using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Api.Services.ExportImport;
using HotelDruid.Api.Services.SecurePath;
using HotelDruid.Api.Tests.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HotelDruid.Api.Tests.Integration.ExportImport;

/// <summary>
/// Restore onto a hotel that already has data.
/// Each test records the hotel before the restore and checks the expected hotel after it.
/// </summary>
[Collection(SecurePathCollection.Name)]
public sealed class ImportOverlayScenarioTests
{
    [Fact]
    public async Task Later_backup_placed_over_an_earlier_restore_updates_the_same_rows()
    {
        using var source = new SecurePathHarness();
        var roomId = await source.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 2, HouseNumber = "A" });
        var clientId = await source.Store.CreateAsync("clients", "Rossi_source", new ClientStorageModel { LastName = "Rossi", FirstName = "Anna" });
        var bookings = new BookingService(source.Store);
        await bookings.CreateAsync("2026_source", Stay(clientId, roomId, new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 22), "first backup"), refuseOverlap: true);
        await source.EnableAsync();
        source.Secure.EnsureExportKey();

        var earlier = await ExportAsync(source);

        var storedRoom = await source.Store.GetAsync<RoomStorageModel>("rooms", roomId);
        storedRoom!.Capacity = 3;
        await source.Store.UpdateAsync("rooms", roomId, storedRoom);
        var later = await ExportAsync(source);

        using var hotel = new SecurePathHarness();
        await hotel.EnableAsync();
        var ledger = Ledger(hotel);
        await RestoreAsync(hotel, ledger, earlier, source);

        var afterEarlier = await CaptureAsync(hotel, ledger);
        Assert.Equal(1, afterEarlier.Rooms.Count);
        Assert.Equal(2, afterEarlier.Rooms["101"].Capacity);
        Assert.Equal(1, afterEarlier.Bookings.Count);
        Assert.Equal("first backup", afterEarlier.Bookings.Single().Notes);
        var roomAfterEarlier = afterEarlier.Rooms["101"].Id;
        var bookingAfterEarlier = afterEarlier.Bookings.Single().Id;

        await RestoreAsync(hotel, ledger, later, source);

        var afterLater = await CaptureAsync(hotel, ledger);
        Assert.Equal(afterEarlier.Rooms.Count, afterLater.Rooms.Count);
        Assert.Equal(afterEarlier.Clients.Count, afterLater.Clients.Count);
        Assert.Equal(afterEarlier.Bookings.Count, afterLater.Bookings.Count);
        Assert.Equal(roomAfterEarlier, afterLater.Rooms["101"].Id);
        Assert.Equal(3, afterLater.Rooms["101"].Capacity);
        Assert.Equal(bookingAfterEarlier, afterLater.Bookings.Single().Id);
        Assert.Equal("first backup", afterLater.Bookings.Single().Notes);
        Assert.Equal(later.Hash, afterLater.RestoreHash);
        Assert.Equal(later.Salt, afterLater.RestoreSalt);
        Assert.Equal(later.Hash, afterLater.ExportHash);
        Assert.Equal(later.Salt, afterLater.ExportSalt);
    }

    [Fact]
    public async Task Room_and_guest_booked_before_the_backup_arrives_stay_and_the_backup_uses_that_room()
    {
        using var source = new SecurePathHarness();
        var sourceRoom = await source.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 2, HouseNumber = "A" });
        var sourceClient = await source.Store.CreateAsync("clients", "Bianchi_source", new ClientStorageModel { LastName = "Bianchi", FirstName = "Luca" });
        await new BookingService(source.Store).CreateAsync(
            "2026_source",
            Stay(sourceClient, sourceRoom, new DateOnly(2026, 12, 20), new DateOnly(2026, 12, 22), "from backup"),
            refuseOverlap: true);
        await source.EnableAsync();
        source.Secure.EnsureExportKey();
        var backup = await ExportAsync(source);

        using var hotel = new SecurePathHarness();
        await hotel.EnableAsync();
        var localRoom = await hotel.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 1, HouseNumber = "A" });
        var localClient = await hotel.Store.CreateAsync("clients", "Verdi_local", new ClientStorageModel { LastName = "Verdi", FirstName = "Mia" });
        var localBookings = new BookingService(hotel.Store);
        var (localBookingId, _) = await localBookings.CreateAsync(
            "2026_local",
            Stay(localClient, localRoom, new DateOnly(2026, 12, 27), new DateOnly(2026, 12, 28), "booked before restore"),
            refuseOverlap: true);
        var ledger = Ledger(hotel);
        await ledger.AppendEntryAsync(new DateTime(2026, 12, 28), new LedgerEntry
        {
            EntryType = "booking_offer",
            BookingId = localBookingId,
            Notes = "booked before restore",
            Timestamp = new DateTime(2026, 12, 28, 8, 0, 0, DateTimeKind.Utc)
        });

        var before = await CaptureAsync(hotel, ledger);
        Assert.Equal(localRoom, before.Rooms["101"].Id);
        Assert.Equal(1, before.Rooms["101"].Capacity);
        Assert.Equal(1, before.Clients.Count);
        Assert.Equal(localBookingId, before.Bookings.Single().Id);
        Assert.Contains(before.LedgerNotes, note => note == "booked before restore");

        await RestoreAsync(hotel, ledger, backup, source);

        var after = await CaptureAsync(hotel, ledger);
        Assert.Equal(1, after.Rooms.Count);
        Assert.Equal(localRoom, after.Rooms["101"].Id);
        Assert.Equal(2, after.Rooms["101"].Capacity);
        Assert.Equal(2, after.Clients.Count);
        Assert.Contains(after.Clients, client => client.Id == localClient && client.Name == "Verdi, Mia");
        Assert.Contains(after.Clients, client => client.Name == "Bianchi, Luca");
        Assert.Equal(2, after.Bookings.Count);
        var kept = Assert.Single(after.Bookings, booking => booking.Id == localBookingId);
        Assert.Equal(localRoom, kept.RoomId);
        Assert.Equal("booked before restore", kept.Notes);
        var restored = Assert.Single(after.Bookings, booking => booking.Notes == "from backup");
        Assert.Equal(localRoom, restored.RoomId);
        Assert.Contains(after.LedgerNotes, note => note == "booked before restore");
        Assert.Empty(await localBookings.FindOverlapsAsync());
        Assert.Equal(backup.Hash, after.RestoreHash);
        Assert.Equal(backup.Salt, after.RestoreSalt);
    }

    [Fact]
    public async Task Same_stay_booked_before_restore_is_updated_once()
    {
        using var source = new SecurePathHarness();
        var sourceRoom = await source.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 2, HouseNumber = "A" });
        var sourceClient = await source.Store.CreateAsync("clients", "Rossi_source", new ClientStorageModel { LastName = "Rossi", FirstName = "Anna" });
        await new BookingService(source.Store).CreateAsync(
            "2026_source",
            Stay(sourceClient, sourceRoom, new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 26), "from backup"),
            refuseOverlap: true);
        await source.EnableAsync();
        source.Secure.EnsureExportKey();
        var backup = await ExportAsync(source);

        using var hotel = new SecurePathHarness();
        await hotel.EnableAsync();
        var localRoom = await hotel.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 1, HouseNumber = "A" });
        var localClient = await hotel.Store.CreateAsync("clients", "Rossi_local", new ClientStorageModel { LastName = "Rossi", FirstName = "Anna" });
        var (localBookingId, _) = await new BookingService(hotel.Store).CreateAsync(
            "2026_local",
            Stay(localClient, localRoom, new DateOnly(2026, 12, 24), new DateOnly(2026, 12, 26), "booked before restore"),
            refuseOverlap: true);
        var ledger = Ledger(hotel);

        var before = await CaptureAsync(hotel, ledger);
        Assert.Equal(1, before.Bookings.Count);
        Assert.Equal(localBookingId, before.Bookings.Single().Id);
        Assert.Equal(localClient, before.Clients.Single().Id);

        await RestoreAsync(hotel, ledger, backup, source);

        var after = await CaptureAsync(hotel, ledger);
        Assert.Equal(1, after.Rooms.Count);
        Assert.Equal(localRoom, after.Rooms["101"].Id);
        Assert.Equal(1, after.Clients.Count);
        Assert.Equal(localClient, after.Clients.Single().Id);
        Assert.Equal(1, after.Bookings.Count);
        Assert.Equal(localBookingId, after.Bookings.Single().Id);
        Assert.Equal(localRoom, after.Bookings.Single().RoomId);
        Assert.Equal(localClient, after.Bookings.Single().ClientId);
        Assert.Equal("from backup", after.Bookings.Single().Notes);
        Assert.Equal(backup.Hash, after.RestoreHash);
    }

    [Fact]
    public async Task Overlapping_guest_booked_before_restore_is_kept_and_the_restore_finishes()
    {
        using var source = new SecurePathHarness();
        var sourceRoom = await source.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 2, HouseNumber = "A" });
        var sourceClient = await source.Store.CreateAsync("clients", "Bianchi_source", new ClientStorageModel { LastName = "Bianchi", FirstName = "Luca" });
        await new BookingService(source.Store).CreateAsync(
            "2026_source",
            Stay(sourceClient, sourceRoom, new DateOnly(2026, 12, 27), new DateOnly(2026, 12, 29), "from backup"),
            refuseOverlap: true);
        await source.EnableAsync();
        source.Secure.EnsureExportKey();
        var backup = await ExportAsync(source);

        using var hotel = new SecurePathHarness();
        await hotel.EnableAsync();
        var localRoom = await hotel.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 1, HouseNumber = "A" });
        var localClient = await hotel.Store.CreateAsync("clients", "Verdi_local", new ClientStorageModel { LastName = "Verdi", FirstName = "Mia" });
        var bookings = new BookingService(hotel.Store);
        var (localBookingId, _) = await bookings.CreateAsync(
            "2026_local",
            Stay(localClient, localRoom, new DateOnly(2026, 12, 27), new DateOnly(2026, 12, 28), "booked before restore"),
            refuseOverlap: true);
        var ledger = Ledger(hotel);

        var before = await CaptureAsync(hotel, ledger);
        Assert.Equal(1, before.Bookings.Count);
        Assert.Empty(await bookings.FindOverlapsAsync());

        await RestoreAsync(hotel, ledger, backup, source);

        var after = await CaptureAsync(hotel, ledger);
        Assert.Equal(2, after.Bookings.Count);
        Assert.Contains(after.Bookings, booking => booking.Id == localBookingId && booking.Notes == "booked before restore");
        Assert.Contains(after.Bookings, booking => booking.Notes == "from backup" && booking.RoomId == localRoom);
        Assert.NotEmpty(await bookings.FindOverlapsAsync());
        Assert.Equal(backup.Hash, after.RestoreHash);
    }

    private static BookingStorageModel Stay(string clientId, string roomId, DateOnly arrival, DateOnly departure, string notes)
        => new()
        {
            Year = arrival.Year,
            ClientId = clientId,
            RoomId = roomId,
            ArrivalDate = arrival,
            DepartureDate = departure,
            Status = "Confirmed",
            Notes = notes
        };

    private static LedgerRepository Ledger(SecurePathHarness hotel)
        => new(hotel.DataRoot, NullLogger<LedgerRepository>.Instance, hotel.Secure);

    private static async Task<BackupPackage> ExportAsync(SecurePathHarness hotel)
    {
        var ledger = Ledger(hotel);
        var exportDir = Path.Combine(hotel.DataRoot, "exports", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(exportDir);
        var export = CreateExport(hotel, exportDir, ledger);
        var exportId = await export.CreateExportPackageAsync();
        Assert.Equal("completed", (await export.GetExportStatusAsync(exportId)).Status);
        var packed = await File.ReadAllBytesAsync(Directory.GetFiles(exportDir, "*.hdenc").Single());
        return new BackupPackage(
            packed,
            ExportPackageCipher.Hash(packed),
            ExportPackageCipher.SaltText(ExportPackageCipher.ReadSalt(packed)));
    }

    private static async Task RestoreAsync(SecurePathHarness hotel, ILedgerRepository ledger, BackupPackage backup, SecurePathHarness source)
    {
        var import = CreateImport(hotel, ledger);
        var validation = await import.ValidatePackageAsync(new FormFileWrapper(new MemoryStream(backup.Bytes), "backup.zip.hdenc"));
        if (validation.NeedsKey)
        {
            var key = Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "export.key")));
            validation = await import.ApplyImportKeyAsync(validation.PackageId, key);
        }

        Assert.True(validation.Valid, string.Join(", ", validation.Errors));
        var executed = await import.ExecuteImportAsync(validation.PackageId, new ImportExecuteRequest(validation.PackageId));
        var status = await import.GetImportStatusAsync(executed.ImportId);
        Assert.Equal("completed", status.Status);
        Assert.Empty(status.Errors);
    }

    private static async Task<HotelSnapshot> CaptureAsync(SecurePathHarness hotel, ILedgerRepository ledger)
    {
        var rooms = new Dictionary<string, RoomSnap>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in (await hotel.Store.GetIndexAsync("rooms")).Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var room = await hotel.Store.GetAsync<RoomStorageModel>("rooms", id);
            if (room?.Name is null)
                continue;
            rooms[room.Name] = new RoomSnap(id, room.Capacity);
        }

        var clients = new List<ClientSnap>();
        foreach (var id in (await hotel.Store.GetIndexAsync("clients")).Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var client = await hotel.Store.GetAsync<ClientStorageModel>("clients", id);
            if (client is null)
                continue;
            var name = string.IsNullOrWhiteSpace(client.FirstName) ? client.LastName ?? "" : $"{client.LastName}, {client.FirstName}";
            clients.Add(new ClientSnap(id, name));
        }

        var stays = new List<BookingSnap>();
        foreach (var id in (await hotel.Store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var booking = await hotel.Store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null)
                continue;
            stays.Add(new BookingSnap(id, booking.ClientId, booking.RoomId, booking.Notes));
        }

        var lines = await ledger.ReadAllAsync();
        var restore = lines.LastOrDefault(line => line.EntryType == "restore_snapshot");
        var export = lines.LastOrDefault(line => line.EntryType == "export_snapshot");
        return new HotelSnapshot(
            rooms,
            clients,
            stays,
            lines.Select(line => line.Notes ?? "").ToList(),
            export?.Reference,
            export?.Notes,
            restore?.Reference,
            restore?.Notes);
    }

    private static ExportService CreateExport(SecurePathHarness hotel, string exportDir, ILedgerRepository ledger)
    {
        var config = Config(exportDir, Path.Combine(hotel.DataRoot, "imports"));
        var mapper = new CanonicalMapper(NullLogger<CanonicalMapper>.Instance);
        return new ExportService(
            mapper,
            new PackageBuilder(mapper, NullLogger<PackageBuilder>.Instance),
            new ZipBuilder(NullLogger<ZipBuilder>.Instance, config),
            hotel.Store,
            NullLogger<ExportService>.Instance,
            ledger,
            hotel.Secure);
    }

    private static ImportService CreateImport(SecurePathHarness hotel, ILedgerRepository ledger)
    {
        var importDir = Path.Combine(hotel.DataRoot, "imports");
        Directory.CreateDirectory(importDir);
        var config = Config(Path.Combine(hotel.DataRoot, "exports"), importDir);
        var mapper = new CanonicalMapper(NullLogger<CanonicalMapper>.Instance);
        return new ImportService(
            new ZipBuilder(NullLogger<ZipBuilder>.Instance, config),
            mapper,
            new ApiDistributor(
                hotel.Store,
                hotel.Config,
                mapper,
                NullLogger<ApiDistributor>.Instance,
                ledgerRepository: ledger),
            NullLogger<ImportService>.Instance,
            hotel.Secure,
            ledger);
    }

    private static IConfiguration Config(string exportDir, string importDir)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:ExportDirectory"] = exportDir,
                ["Storage:ImportDirectory"] = importDir
            })
            .Build();

    private sealed record BackupPackage(byte[] Bytes, string Hash, string Salt);
    private sealed record RoomSnap(string Id, int? Capacity);
    private sealed record ClientSnap(string Id, string Name);
    private sealed record BookingSnap(string Id, string? ClientId, string? RoomId, string? Notes);
    private sealed record HotelSnapshot(
        Dictionary<string, RoomSnap> Rooms,
        List<ClientSnap> Clients,
        List<BookingSnap> Bookings,
        List<string> LedgerNotes,
        string? ExportHash,
        string? ExportSalt,
        string? RestoreHash,
        string? RestoreSalt);
}
