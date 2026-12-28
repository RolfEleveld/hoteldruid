using System.IO.Compression;
using System.Security.Claims;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Api.Services.ExportImport;
using HotelDruid.Api.Tests;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HotelDruid.Api.Tests.Integration.ExportImport;

public class PackageBuilderMetadataTests : IAsyncLifetime
{
    private readonly string _tempDirectory;
    private readonly ICanonicalMapper _canonicalMapper;
    private readonly IZipBuilder _zipBuilder;
    private readonly IImportService _importService;

    public PackageBuilderMetadataTests()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), $"package_meta_{Guid.NewGuid()}");
        Directory.CreateDirectory(_tempDirectory);
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Storage:ExportDirectory"] = Path.Combine(_tempDirectory, "exports"),
                ["Storage:ImportDirectory"] = Path.Combine(_tempDirectory, "imports")
            })
            .Build();
        _canonicalMapper = new CanonicalMapper(LoggingHelper.CreateLogger<CanonicalMapper>());
        _zipBuilder = new ZipBuilder(LoggingHelper.CreateLogger<ZipBuilder>(), config);
        var store = new MockFileKeyValueStore();
        var distributor = new ApiDistributor(store, new SystemConfigurationStore(store), _canonicalMapper, LoggingHelper.CreateLogger<ApiDistributor>());
        _importService = new ImportService(_zipBuilder, _canonicalMapper, distributor, LoggingHelper.CreateLogger<ImportService>());
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync()
    {
        try { Directory.Delete(_tempDirectory, true); } catch { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Export_RecordsFileStorageAndSystemWhenNobodyIsSignedIn()
    {
        var package = await BuildAsync(http: null);
        Assert.Equal(PackageBuilder.FileStorageType, package.Manifest.SourceSystem.DatabaseType);
        Assert.Equal(PackageBuilder.SystemExporter, package.Manifest.SourceMachine.ExportedBy);
        Assert.DoesNotContain("SQLite", package.Manifest.SourceSystem.DatabaseType, StringComparison.OrdinalIgnoreCase);
        var info = package.DocumentFiles.Single(file => file.FileName == "EXPORT_INFO.txt").Content;
        Assert.Contains("Database Type: Files", info);
    }

    [Fact]
    public async Task Export_RecordsTheSignedInUser()
    {
        var context = new DefaultHttpContext();
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("preferred_username", "maria.desk")],
            authenticationType: "Bearer"));
        var package = await BuildAsync(context);
        Assert.Equal("maria.desk", package.Manifest.SourceMachine.ExportedBy);
        Assert.Equal(PackageBuilder.FileStorageType, package.Manifest.SourceSystem.DatabaseType);
    }

    [Fact]
    public async Task Import_AcceptsALegacySqliteDatabaseType()
    {
        var rooms = new[] { new RoomDto("room1", "Room 1", 2, "1", "101", null, null, "S", null, null) };
        var builder = new PackageBuilder(_canonicalMapper, LoggingHelper.CreateLogger<PackageBuilder>());
        var package = await builder.BuildAsync(new() { ["rooms"] = _canonicalMapper.ToCanonical(rooms) }, new ExportRequest());
        var zipPath = await _zipBuilder.CreateZipAsync(package);
        var rewritten = RewriteDatabaseType(zipPath, "SQLite");

        var validation = await _importService.ValidatePackageAsync(new FormFileWrapper(new MemoryStream(rewritten), "legacy-sqlite.zip"));
        Assert.True(validation.Valid, string.Join(", ", validation.Errors));
        Assert.Contains(validation.Tables, table => table.Name == "rooms");
    }

    [Fact]
    public async Task Import_AcceptsTheFileStorageDatabaseType()
    {
        var rooms = new[] { new RoomDto("room1", "Room 1", 2, "1", "101", null, null, "S", null, null) };
        var builder = new PackageBuilder(_canonicalMapper, LoggingHelper.CreateLogger<PackageBuilder>());
        var package = await builder.BuildAsync(new() { ["rooms"] = _canonicalMapper.ToCanonical(rooms) }, new ExportRequest());
        var zipPath = await _zipBuilder.CreateZipAsync(package);
        var zipBytes = await File.ReadAllBytesAsync(zipPath);

        var validation = await _importService.ValidatePackageAsync(new FormFileWrapper(new MemoryStream(zipBytes), "files.zip"));
        Assert.True(validation.Valid, string.Join(", ", validation.Errors));
        Assert.Equal("HotelDruid.API", validation.Manifest?.SourceSystem);
    }

    private async Task<ExportPackage> BuildAsync(HttpContext? http)
    {
        var accessor = new FixedHttpContextAccessor { HttpContext = http };
        var builder = new PackageBuilder(_canonicalMapper, LoggingHelper.CreateLogger<PackageBuilder>(), accessor);
        var rooms = new[] { new RoomDto("room1", "Room 1", 2, "1", "101", null, null, "S", null, null) };
        return await builder.BuildAsync(new() { ["rooms"] = _canonicalMapper.ToCanonical(rooms) }, new ExportRequest());
    }

    private static byte[] RewriteDatabaseType(string zipPath, string databaseType)
    {
        var rewritten = Path.Combine(Path.GetDirectoryName(zipPath)!, "legacy-" + Path.GetFileName(zipPath));
        using (var source = ZipFile.OpenRead(zipPath))
        using (var target = ZipFile.Open(rewritten, ZipArchiveMode.Create))
        {
            foreach (var entry in source.Entries)
            {
                var copy = target.CreateEntry(entry.FullName);
                using var input = entry.Open();
                using var output = copy.Open();
                if (entry.FullName.Equals("manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    using var reader = new StreamReader(input);
                    var json = reader.ReadToEnd();
                    using var document = JsonDocument.Parse(json);
                    using var stream = new MemoryStream();
                    using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
                    {
                        writer.WriteStartObject();
                        foreach (var property in document.RootElement.EnumerateObject())
                        {
                            if (property.NameEquals("SourceSystem") && property.Value.ValueKind == JsonValueKind.Object)
                            {
                                writer.WritePropertyName(property.Name);
                                writer.WriteStartObject();
                                foreach (var field in property.Value.EnumerateObject())
                                {
                                    if (field.NameEquals("DatabaseType"))
                                        writer.WriteString(field.Name, databaseType);
                                    else
                                        field.WriteTo(writer);
                                }
                                writer.WriteEndObject();
                            }
                            else
                            {
                                property.WriteTo(writer);
                            }
                        }
                        writer.WriteEndObject();
                    }

                    var bytes = stream.ToArray();
                    output.Write(bytes, 0, bytes.Length);
                }
                else
                {
                    input.CopyTo(output);
                }
            }
        }

        return File.ReadAllBytes(rewritten);
    }

    private sealed class FixedHttpContextAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }
}
