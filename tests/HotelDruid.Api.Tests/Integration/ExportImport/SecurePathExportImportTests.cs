using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Api.Services.ExportImport;
using HotelDruid.Api.Services.SecurePath;
using HotelDruid.Api.Tests.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HotelDruid.Api.Tests.Integration.ExportImport;

[Collection(SecurePathCollection.Name)]
public sealed class SecurePathExportImportTests
{
    [Fact]
    public async Task Secure_export_writes_an_encrypted_package_and_import_restores_the_room()
    {
        using var source = new SecurePathHarness();
        await source.Store.CreateAsync("rooms", "101", new RoomStorageModel
        {
            Name = "101",
            Capacity = 2,
            HouseNumber = "A"
        });
        await source.EnableAsync();

        var exportDir = Path.Combine(source.DataRoot, "exports");
        var export = CreateExport(source, exportDir);
        var exportId = await export.CreateExportPackageAsync();
        var status = await export.GetExportStatusAsync(exportId);
        Assert.Equal("completed", status.Status);

        var packagePath = Directory.GetFiles(exportDir).Single();
        Assert.EndsWith(".hdenc", packagePath, StringComparison.OrdinalIgnoreCase);
        var packed = await File.ReadAllBytesAsync(packagePath);
        Assert.True(ExportPackageCipher.IsEnvelope(packed));
        Assert.False(packed.Length >= 2 && packed[0] == (byte)'P' && packed[1] == (byte)'K');
        var sourceKey = await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "export.key"));
        var zipBytes = ExportPackageCipher.Unprotect(sourceKey, packed);
        var zipPath = Path.Combine(source.DataRoot, "opened.zip");
        await File.WriteAllBytesAsync(zipPath, zipBytes);
        using (var archive = System.IO.Compression.ZipFile.OpenRead(zipPath))
        {
            Assert.DoesNotContain(archive.Entries, entry => entry.FullName.Contains("export.key", StringComparison.OrdinalIgnoreCase));
        }

        using var target = new SecurePathHarness();
        Directory.CreateDirectory(target.KeyDirectory);
        File.Copy(Path.Combine(source.KeyDirectory, "export.key"), Path.Combine(target.KeyDirectory, "export.key"));
        target.ReloadSecure();
        await target.EnableAsync();

        var import = CreateImport(target, Path.Combine(target.DataRoot, "imports"));
        var form = new FormFileWrapper(new MemoryStream(packed), Path.GetFileName(packagePath));
        var validation = await import.ValidatePackageAsync(form);
        Assert.True(validation.Valid, string.Join(", ", validation.Errors));

        var executed = await import.ExecuteImportAsync(validation.PackageId, new ImportExecuteRequest(validation.PackageId));
        var importStatus = await import.GetImportStatusAsync(executed.ImportId);
        Assert.Equal("completed", importStatus.Status);

        var rooms = await target.Store.ListAsync<RoomStorageModel>("rooms");
        Assert.Contains(rooms, room => room.Name == "101" && room.Capacity == 2 && room.HouseNumber == "A");
        var stored = Directory.GetFiles(Path.Combine(target.DataRoot, "collections", "rooms"), "*.json", SearchOption.AllDirectories)
            .Single(path => Path.GetFileName(path) is not "_index.json" and not "_cache.json");
        Assert.True(SecurePathCipher.IsEnvelope(Convert.FromBase64String(await File.ReadAllTextAsync(stored))));
    }

    [Fact]
    public async Task Encrypted_package_is_refused_when_the_storage_key_is_missing()
    {
        using var source = new SecurePathHarness();
        await source.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 2 });
        await source.EnableAsync();

        var exportDir = Path.Combine(source.DataRoot, "exports");
        var export = CreateExport(source, exportDir);
        var exportId = await export.CreateExportPackageAsync();
        Assert.Equal("completed", (await export.GetExportStatusAsync(exportId)).Status);
        var packed = await File.ReadAllBytesAsync(Directory.GetFiles(exportDir, "*.hdenc").Single());

        using var target = new SecurePathHarness();
        var import = CreateImport(target, Path.Combine(target.DataRoot, "imports"));
        var validation = await import.ValidatePackageAsync(new FormFileWrapper(new MemoryStream(packed), "hotel.zip.hdenc"));
        Assert.False(validation.Valid);
        Assert.True(validation.NeedsKey);
        Assert.Contains("storage-key-required", validation.Errors);

        var key = Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "export.key")));
        var opened = await import.ApplyImportKeyAsync(validation.PackageId, "HDKEY1:" + key);
        Assert.True(opened.Valid, string.Join(", ", opened.Errors));
        Assert.True(File.Exists(Path.Combine(target.KeyDirectory, "export.key")));
        Assert.Equal(
            await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "export.key")),
            await File.ReadAllBytesAsync(Path.Combine(target.KeyDirectory, "export.key")));
    }

    [Fact]
    public async Task Encrypted_package_is_refused_when_the_destination_has_a_different_storage_key()
    {
        using var source = new SecurePathHarness();
        await source.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 2 });
        await source.EnableAsync();

        var exportDir = Path.Combine(source.DataRoot, "exports");
        var export = CreateExport(source, exportDir);
        var exportId = await export.CreateExportPackageAsync();
        Assert.Equal("completed", (await export.GetExportStatusAsync(exportId)).Status);
        var packed = await File.ReadAllBytesAsync(Directory.GetFiles(exportDir, "*.hdenc").Single());

        using var target = new SecurePathHarness();
        await target.Store.CreateAsync("rooms", "202", new RoomStorageModel { Name = "202", Capacity = 1 });
        await target.EnableAsync();
        Assert.NotEqual(
            await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "storage", "rooms.key")),
            await File.ReadAllBytesAsync(Path.Combine(target.KeyDirectory, "storage", "rooms.key")));

        var import = CreateImport(target, Path.Combine(target.DataRoot, "imports"));
        var validation = await import.ValidatePackageAsync(new FormFileWrapper(new MemoryStream(packed), "hotel.zip.hdenc"));
        Assert.False(validation.Valid);
        Assert.True(validation.NeedsKey);
        var roomsBeforeKey = await target.Store.ListAsync<RoomStorageModel>("rooms");
        Assert.Contains(roomsBeforeKey, room => room.Name == "202");
        Assert.DoesNotContain(roomsBeforeKey, room => room.Name == "101");

        var sourceKey = Convert.ToBase64String(await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "export.key")));
        var opened = await import.ApplyImportKeyAsync(validation.PackageId, sourceKey);
        Assert.True(opened.Valid, string.Join(", ", opened.Errors));
        Assert.NotEqual(
            await File.ReadAllBytesAsync(Path.Combine(source.KeyDirectory, "storage", "rooms.key")),
            await File.ReadAllBytesAsync(Path.Combine(target.KeyDirectory, "storage", "rooms.key")));
    }

    [Fact]
    public async Task Export_stays_a_plain_zip_while_the_secure_path_switch_is_off()
    {
        using var hotel = new SecurePathHarness();
        await hotel.Store.CreateAsync("rooms", "101", new RoomStorageModel { Name = "101", Capacity = 2 });

        var exportDir = Path.Combine(hotel.DataRoot, "exports");
        var export = CreateExport(hotel, exportDir);
        var exportId = await export.CreateExportPackageAsync();
        Assert.Equal("completed", (await export.GetExportStatusAsync(exportId)).Status);

        var packagePath = Directory.GetFiles(exportDir).Single();
        Assert.EndsWith(".zip", packagePath, StringComparison.OrdinalIgnoreCase);
        var bytes = await File.ReadAllBytesAsync(packagePath);
        Assert.Equal((byte)'P', bytes[0]);
        Assert.Equal((byte)'K', bytes[1]);
    }

    private static ExportService CreateExport(SecurePathHarness hotel, string exportDir)
    {
        Directory.CreateDirectory(exportDir);
        var config = Config(exportDir, Path.Combine(hotel.DataRoot, "imports"));
        var mapper = new CanonicalMapper(NullLogger<CanonicalMapper>.Instance);
        return new ExportService(
            mapper,
            new PackageBuilder(mapper, NullLogger<PackageBuilder>.Instance),
            new ZipBuilder(NullLogger<ZipBuilder>.Instance, config),
            hotel.Store,
            NullLogger<ExportService>.Instance,
            secure: hotel.Secure);
    }

    private static ImportService CreateImport(SecurePathHarness hotel, string importDir)
    {
        Directory.CreateDirectory(importDir);
        var config = Config(Path.Combine(hotel.DataRoot, "exports"), importDir);
        var mapper = new CanonicalMapper(NullLogger<CanonicalMapper>.Instance);
        return new ImportService(
            new ZipBuilder(NullLogger<ZipBuilder>.Instance, config),
            mapper,
            new ApiDistributor(hotel.Store, hotel.Config, mapper, NullLogger<ApiDistributor>.Instance),
            NullLogger<ImportService>.Instance,
            hotel.Secure);
    }

    private static IConfiguration Config(string exportDir, string importDir)
        => new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:ExportDirectory"] = exportDir,
                ["Storage:ImportDirectory"] = importDir
            })
            .Build();
}
