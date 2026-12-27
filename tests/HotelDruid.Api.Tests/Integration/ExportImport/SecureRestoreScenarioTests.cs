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
/// A backup from one day is restored on a new hotel two days later.
/// The export key opens the package. Storage keys stay on each machine.
/// </summary>
[Collection(SecurePathCollection.Name)]
public sealed class SecureRestoreScenarioTests
{
    [Fact]
    public async Task Backup_from_25_December_restores_on_a_new_hotel_with_the_export_key()
    {
        using var source = new SecurePathHarness();
        await source.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 2 });
        await source.EnableAsync();
        source.Secure.EnsureExportKey();

        var sourceLedger = new LedgerRepository(source.DataRoot, NullLogger<LedgerRepository>.Instance, source.Secure);
        var exportDir = Path.Combine(source.DataRoot, "exports");
        Directory.CreateDirectory(exportDir);
        var export = CreateExport(source, exportDir, sourceLedger);
        var exportId = await export.CreateExportPackageAsync();
        Assert.Equal("completed", (await export.GetExportStatusAsync(exportId)).Status);

        var packagePath = Directory.GetFiles(exportDir, "*.hdenc").Single();
        var packed = await File.ReadAllBytesAsync(packagePath);
        Assert.True(ExportPackageCipher.IsEnvelope(packed));
        var sampleDir = Path.Combine(Path.GetTempPath(), "hoteldruid-sample-export");
        Directory.CreateDirectory(sampleDir);
        var samplePath = Path.Combine(sampleDir, "backup-20261225.zip.hdenc");
        File.Copy(packagePath, samplePath, overwrite: true);
        Assert.True(File.Exists(samplePath));

        var exportLine = (await sourceLedger.ReadAllAsync()).Last();
        Assert.Equal("export_snapshot", exportLine.EntryType);
        Assert.Equal(ExportPackageCipher.Hash(packed), exportLine.Reference);
        Assert.Equal(ExportPackageCipher.SaltText(ExportPackageCipher.ReadSalt(packed)), exportLine.Notes);

        using var restored = new SecurePathHarness();
        await restored.EnableAsync();

        var restoredLedger = new LedgerRepository(restored.DataRoot, NullLogger<LedgerRepository>.Instance, restored.Secure);
        var import = CreateImport(restored, restoredLedger);
        var validation = await import.ValidatePackageAsync(new FormFileWrapper(new MemoryStream(packed), "backup-20261225.zip.hdenc"));
        Assert.True(validation.NeedsKey);

        var exportKey = restored.Secure.ExportRecoveryText();
        Assert.Null(exportKey);
        var opened = await import.ApplyImportKeyAsync(
            validation.PackageId,
            Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "export.key"))));
        Assert.True(opened.Valid, string.Join(", ", opened.Errors));

        var executed = await import.ExecuteImportAsync(opened.PackageId, new ImportExecuteRequest(opened.PackageId));
        Assert.Equal("completed", (await import.GetImportStatusAsync(executed.ImportId)).Status);

        var rooms = await restored.Store.ListAsync<RoomStorageModel>("rooms");
        Assert.Contains(rooms, room => room.Name == "101");
        Assert.NotEqual(
            await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "storage", "rooms.key")),
            await File.ReadAllBytesAsync(Path.Combine(restored.KeyDirectory, "storage", "rooms.key")));

        var restoredLines = await restoredLedger.ReadAllAsync();
        var restoreLine = restoredLines.Last();
        var carriedExport = restoredLines[^2];
        Assert.Equal("export_snapshot", carriedExport.EntryType);
        Assert.Equal("restore_snapshot", restoreLine.EntryType);
        Assert.Equal(exportLine.Reference, restoreLine.Reference);
        Assert.Equal(exportLine.Notes, restoreLine.Notes);
        Assert.Equal(carriedExport.Reference, restoreLine.Reference);
        Assert.Equal(carriedExport.Notes, restoreLine.Notes);
    }

    private static ExportService CreateExport(SecurePathHarness hotel, string exportDir, ILedgerRepository ledger)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:ExportDirectory"] = exportDir,
                ["Storage:ImportDirectory"] = Path.Combine(hotel.DataRoot, "imports")
            })
            .Build();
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
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:ExportDirectory"] = Path.Combine(hotel.DataRoot, "exports"),
                ["Storage:ImportDirectory"] = importDir
            })
            .Build();
        var mapper = new CanonicalMapper(NullLogger<CanonicalMapper>.Instance);
        return new ImportService(
            new ZipBuilder(NullLogger<ZipBuilder>.Instance, config),
            mapper,
            new ApiDistributor(hotel.Store, hotel.Config, mapper, NullLogger<ApiDistributor>.Instance),
            NullLogger<ImportService>.Instance,
            hotel.Secure,
            ledger);
    }
}
