using System.Security.Cryptography;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Api.Services.SecurePath;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HotelDruid.Api.Tests.Services;

[Collection(SecurePathCollection.Name)]
public sealed class SecurePathStoreTests : IDisposable
{
    private readonly SecurePathHarness _hotel = new();

    public void Dispose() => _hotel.Dispose();

    [Fact]
    public async Task Enabling_secure_path_encrypts_existing_hotel_files_and_keeps_the_key_outside_the_data_root()
    {
        // The stored file is checked for the plaintext JSON property names rather than the short value
        // "101", which can occur by chance inside the base64 ciphertext and made this check fail at random.
        var id = await _hotel.Store.CreateAsync("rooms", "101", new RoomStorageModel
        {
            Name = "101",
            Capacity = 2,
            HouseNumber = "A"
        });
        await _hotel.EnableAsync();

        var roomPath = RoomDocument(_hotel.DataRoot);
        var indexPath = Path.Combine(_hotel.DataRoot, "collections", "rooms", "_index.json");
        AssertEnvelope(roomPath);
        AssertEnvelope(indexPath);
        var storedRoom = await File.ReadAllTextAsync(roomPath);
        Assert.DoesNotContain("\"capacity\"", storedRoom, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"houseNumber\"", storedRoom, StringComparison.OrdinalIgnoreCase);

        var keyPath = Path.Combine(_hotel.KeyDirectory, "storage", "rooms.key");
        Assert.True(File.Exists(keyPath));
        Assert.False(keyPath.StartsWith(_hotel.DataRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        Assert.Empty(Directory.GetFiles(_hotel.DataRoot, "*.key", SearchOption.AllDirectories));
        Assert.Null(_hotel.Secure.ExportRecoveryText());

        var room = await _hotel.Store.GetAsync<RoomStorageModel>("rooms", id);
        Assert.NotNull(room);
        Assert.Equal("101", room!.Name);
        Assert.Equal(2, room.Capacity);
        var byName = await _hotel.Store.GetByNameAsync<RoomStorageModel>("rooms", "101");
        Assert.Equal(id, (await _hotel.Store.GetIndexAsync("rooms"))["101"]);
        Assert.Equal("A", byName!.HouseNumber);
    }

    [Fact]
    public async Task Encrypted_store_writes_and_reads_new_records()
    {
        await _hotel.EnableAsync();
        var id = await _hotel.Store.CreateAsync("rooms", "202", new RoomStorageModel
        {
            Name = "202",
            Capacity = 3
        });

        var roomPath = RoomDocument(_hotel.DataRoot);
        AssertEnvelope(roomPath);

        var room = await _hotel.Store.GetAsync<RoomStorageModel>("rooms", id);
        Assert.Equal("202", room!.Name);
        Assert.Equal(3, room.Capacity);
    }

    [Fact]
    public async Task Plain_files_stay_readable_until_the_store_is_rewritten()
    {
        var id = await _hotel.Store.CreateAsync("rooms", "303", new RoomStorageModel { Name = "303", Capacity = 1 });
        var roomPath = RoomDocument(_hotel.DataRoot);
        Assert.Contains("303", await File.ReadAllTextAsync(roomPath), StringComparison.Ordinal);

        await _hotel.Config.SaveAsync(new SystemConfiguration { AssureSecurePathAndStorage = true });
        Directory.CreateDirectory(_hotel.KeyDirectory);
        Directory.CreateDirectory(Path.Combine(_hotel.KeyDirectory, "storage"));
        await File.WriteAllBytesAsync(Path.Combine(_hotel.KeyDirectory, "storage", "rooms.key"), RandomNumberGenerator.GetBytes(32));
        _hotel.ReloadSecure();
        await _hotel.Secure.ApplySavedConfigurationAsync();

        var room = await _hotel.Store.GetAsync<RoomStorageModel>("rooms", id);
        Assert.Equal("303", room!.Name);
        Assert.Contains("303", await File.ReadAllTextAsync(roomPath), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_different_storage_key_cannot_read_the_hotel_files()
    {
        var id = await _hotel.Store.CreateAsync("rooms", "404", new RoomStorageModel { Name = "404", Capacity = 2 });
        await _hotel.EnableAsync();

        Directory.CreateDirectory(Path.Combine(_hotel.KeyDirectory, "storage"));
        await File.WriteAllBytesAsync(Path.Combine(_hotel.KeyDirectory, "storage", "rooms.key"), RandomNumberGenerator.GetBytes(32));
        _hotel.ReloadSecure();
        await _hotel.Secure.ApplySavedConfigurationAsync();

        await Assert.ThrowsAnyAsync<CryptographicException>(() => _hotel.Store.GetAsync<RoomStorageModel>("rooms", id));
    }

    private static string RoomDocument(string dataRoot)
        => Directory.GetFiles(Path.Combine(dataRoot, "collections", "rooms"), "*.json", SearchOption.AllDirectories)
            .Single(path => Path.GetFileName(path) is not "_index.json" and not "_cache.json");

    private static void AssertEnvelope(string path)
    {
        var stored = File.ReadAllText(path);
        var bytes = Convert.FromBase64String(stored);
        Assert.True(SecurePathCipher.IsEnvelope(bytes), path + " is not an encrypted envelope.");
        Assert.False(stored.TrimStart().StartsWith('{'));
        Assert.DoesNotContain("\"name\"", stored, StringComparison.OrdinalIgnoreCase);
    }
}

[CollectionDefinition(SecurePathCollection.Name, DisableParallelization = true)]
public sealed class SecurePathCollection
{
    public const string Name = "secure-path";
}

internal sealed class SecurePathHarness : IDisposable
{
    private readonly ConfigHolder _services = new();
    private readonly string? _previousProxy;

    public SecurePathHarness()
    {
        DataRoot = Path.Combine(Path.GetTempPath(), "hd-secure-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataRoot);
        KeyDirectory = SecurePathService.KeyDirectoryFor(DataRoot);
        _previousProxy = Environment.GetEnvironmentVariable("HOTELDRUID_TRUST_PROXY");
        Environment.SetEnvironmentVariable("HOTELDRUID_TRUST_PROXY", "true");
        ReloadSecure();
    }

    public string DataRoot { get; }
    public string KeyDirectory { get; }
    public FileKeyValueStore Store { get; private set; } = null!;
    public SystemConfigurationStore Config { get; private set; } = null!;
    public SecurePathService Secure { get; private set; } = null!;

    public void ReloadSecure()
    {
        Store?.Dispose();
        Secure = new SecurePathService(DataRoot, _services, NullLogger<SecurePathService>.Instance);
        Store = new FileKeyValueStore(DataRoot, NullLogger<FileKeyValueStore>.Instance, Secure);
        Config = new SystemConfigurationStore(Store);
        _services.Config = Config;
    }

    public async Task EnableAsync()
    {
        await Config.SaveAsync(new SystemConfiguration { AssureSecurePathAndStorage = true });
        var context = new DefaultHttpContext();
        context.Request.Headers["X-Forwarded-Proto"] = "https";
        var prepared = await Secure.PrepareAsync(context, enable: true);
        Assert.True(prepared.Ok, prepared.Error);
    }

    public void Dispose()
    {
        Store?.Dispose();
        Environment.SetEnvironmentVariable("HOTELDRUID_TRUST_PROXY", _previousProxy);
        try { Directory.Delete(DataRoot, recursive: true); } catch { }
        try { if (Directory.Exists(KeyDirectory)) Directory.Delete(KeyDirectory, recursive: true); } catch { }
    }

    private sealed class ConfigHolder : IServiceProvider
    {
        public ISystemConfigurationStore? Config { get; set; }
        public object? GetService(Type serviceType)
            => serviceType == typeof(ISystemConfigurationStore) ? Config : null;
    }
}
