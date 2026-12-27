using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services.ExportImport;

/// <summary>
/// Orchestrates the import process - validates packages and distributes data
/// </summary>
public class ImportService : IImportService
{
    private readonly IZipBuilder _zipBuilder;
    private readonly ICanonicalMapper _canonicalMapper;
    private readonly IApiDistributor _apiDistributor;
    private readonly ILogger<ImportService> _logger;
    private readonly HotelDruid.Api.Services.SecurePath.SecurePathService? _secure;
    private readonly ILedgerRepository? _ledger;
    private static readonly ConcurrentDictionary<string, ExportAudit> ImportAudits = new();

    // JSON options matching PackageBuilder for consistency
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    // Shared across requests so validate, execute, and status see the same package.
    private static readonly ConcurrentDictionary<string, ImportStatusTracker> ImportStatus = new();
    private static readonly ConcurrentDictionary<string, ImportPackageInfo> ValidatedPackages = new();
    private static readonly ConcurrentDictionary<string, string> ExtractedDirectories = new();
    private static readonly ConcurrentDictionary<string, PendingImport> PendingEncrypted = new();

    public ImportService(
        IZipBuilder zipBuilder,
        ICanonicalMapper canonicalMapper,
        IApiDistributor apiDistributor,
        ILogger<ImportService> logger,
        HotelDruid.Api.Services.SecurePath.SecurePathService? secure = null,
        ILedgerRepository? ledger = null)
    {
        _zipBuilder = zipBuilder;
        _canonicalMapper = canonicalMapper;
        _apiDistributor = apiDistributor;
        _logger = logger;
        _secure = secure;
        _ledger = ledger;
    }

    public async Task<ImportValidationResponse> ValidatePackageAsync(IFormFile zipFile, string? key = null)
    {
        var packageId = Guid.NewGuid().ToString();
        await using var input = zipFile.OpenReadStream();
        using var memory = new MemoryStream();
        await input.CopyToAsync(memory);
        return await ValidateBytesAsync(packageId, zipFile.FileName, memory.ToArray(), key);
    }

    public async Task<ImportValidationResponse> ApplyImportKeyAsync(string packageId, string key)
    {
        if (!PendingEncrypted.TryGetValue(packageId, out var pending))
            throw new KeyNotFoundException($"Package {packageId} not found");

        var result = await ValidateBytesAsync(packageId, pending.FileName, pending.Bytes, key);
        if (!result.NeedsKey)
            PendingEncrypted.TryRemove(packageId, out _);
        return result;
    }

    private async Task<ImportValidationResponse> ValidateBytesAsync(string packageId, string fileName, byte[] bytes, string? key)
    {
        try
        {
            _logger.LogInformation("Validating package {PackageId}", packageId);

            byte[] plain;
            try
            {
                plain = OpenBytes(bytes, key);
            }
            catch (Exception ex) when (IsEncryptedPackage(bytes))
            {
                PendingEncrypted[packageId] = new PendingImport(fileName, bytes);
                _logger.LogInformation(ex, "Package {PackageId} needs its storage key", packageId);
                return new ImportValidationResponse(
                    Valid: false,
                    PackageId: packageId,
                    Manifest: null,
                    Tables: new(),
                    NameMapping: new(),
                    Errors: new() { "storage-key-required" },
                    NeedsKey: true);
            }

            if (IsEncryptedPackage(bytes))
            {
                ImportAudits[packageId] = new ExportAudit(
                    HotelDruid.Extensions.SecureStorage.ExportPackageCipher.IsEnvelope(bytes)
                        ? HotelDruid.Extensions.SecureStorage.ExportPackageCipher.Hash(bytes)
                        : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant(),
                    HotelDruid.Extensions.SecureStorage.ExportPackageCipher.IsEnvelope(bytes)
                        ? HotelDruid.Extensions.SecureStorage.ExportPackageCipher.SaltText(HotelDruid.Extensions.SecureStorage.ExportPackageCipher.ReadSalt(bytes))
                        : "");
            }

            var opened = new FormFile(new MemoryStream(plain), 0, plain.Length, "file", fileName);
            var tempDir = await _zipBuilder.ExtractZipAsync(opened);

            // Read and validate manifest
            var manifestPath = Path.Combine(tempDir, "manifest.json");
            if (!File.Exists(manifestPath))
            {
                return new ImportValidationResponse(
                    Valid: false,
                    PackageId: packageId,
                    Manifest: null,
                    Tables: new(),
                    NameMapping: new(),
                    Errors: new() { "manifest.json not found in package" }
                );
            }

            var manifestJson = await File.ReadAllTextAsync(manifestPath);
            var manifest = PhpExportJson.ReadManifest(manifestJson);

            // Discover tables
            var tablesDir = Path.Combine(tempDir, "data", "tables");
            var tables = new List<TablePreview>();
            var errors = new List<string>();
            var nameMapping = new Dictionary<string, string>();

            if (Directory.Exists(tablesDir))
            {
                foreach (var tableFile in Directory.GetFiles(tablesDir, "*.json"))
                {
                    try
                    {
                        var tableJson = await File.ReadAllTextAsync(tableFile);
                        var table = PhpExportJson.ReadTable(tableJson, Path.GetFileNameWithoutExtension(tableFile));

                        if (table != null)
                        {
                            var normalized = _canonicalMapper.NormalizeTableName(table.TableName);
                            var exportName = _canonicalMapper.GetExportTableName(normalized);

                            var preview = new TablePreview(
                                Name: exportName,
                                SourceNames: new() { table.TableName },
                                RowCount: table.RowCount,
                                Columns: table.Columns.Select(c => c.Name).ToList()
                            );

                            tables.Add(preview);

                            // Add to mapping info
                            nameMapping[table.TableName] = exportName;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error reading table file {File}", tableFile);
                        errors.Add($"Error reading table file: {Path.GetFileName(tableFile)}");
                    }
                }
            }
            else
            {
                errors.Add("data/tables directory not found in package");
            }

            // Store validated package info
            ValidatedPackages[packageId] = new ImportPackageInfo(
                PackageId: packageId,
                FileName: fileName,
                FileSizeBytes: bytes.Length,
                Manifest: manifest,
                Tables: tables,
                UploadedAt: DateTime.UtcNow
            );
            var isValid = !errors.Any();
            if (isValid)
                ExtractedDirectories[packageId] = tempDir;
            else
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
            _logger.LogInformation("Package {PackageId} validation completed. Valid: {IsValid}", packageId, isValid);

            return new ImportValidationResponse(
                Valid: isValid,
                PackageId: packageId,
                Manifest: new ManifestInfo(
                    ExportTimestamp: manifest?.ExportTimestamp.ToString("O") ?? "unknown",
                    SourceSystem: manifest?.SourceSystem.Application ?? "unknown",
                    Version: manifest?.SourceSystem.Version
                ),
                Tables: tables,
                NameMapping: nameMapping,
                Errors: errors
            );
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error validating package {PackageId}", packageId);
            return new ImportValidationResponse(
                Valid: false,
                PackageId: packageId,
                Manifest: null,
                Tables: new(),
                NameMapping: new(),
                Errors: new() { $"Validation error: {ex.Message}" }
            );
        }
    }

    public async Task<ImportValidationResponse> GetImportPreviewAsync(string packageId)
    {
        if (!ValidatedPackages.TryGetValue(packageId, out var pkgInfo))
        {
            throw new KeyNotFoundException($"Package {packageId} not found");
        }

        var nameMapping = new Dictionary<string, string>();
        foreach (var table in pkgInfo.Tables)
        {
            foreach (var sourceName in table.SourceNames)
            {
                nameMapping[sourceName] = table.Name;
            }
        }

        return new ImportValidationResponse(
            Valid: true,
            PackageId: packageId,
            Manifest: new ManifestInfo(
                ExportTimestamp: pkgInfo.Manifest?.ExportTimestamp.ToString("O") ?? "unknown",
                SourceSystem: pkgInfo.Manifest?.SourceSystem.Application ?? "unknown",
                Version: pkgInfo.Manifest?.SourceSystem.Version
            ),
            Tables: pkgInfo.Tables,
            NameMapping: nameMapping,
            Errors: new()
        );
    }

    public async Task<ImportExecuteResponse> ExecuteImportAsync(
        string packageId,
        ImportExecuteRequest request)
    {
        var importId = Guid.NewGuid().ToString();

        if (!ValidatedPackages.TryGetValue(packageId, out var pkgInfo))
        {
            throw new KeyNotFoundException($"Package {packageId} not found");
        }

        _logger.LogInformation("Executing import {ImportId} from package {PackageId}", importId, packageId);

        var tracker = new ImportStatusTracker
        {
            ImportId = importId,
            Status = "processing",
            CreatedAt = DateTime.UtcNow
        };
        ImportStatus[importId] = tracker;

        await ExecuteImportInternalAsync(importId, pkgInfo, request, tracker);

        return new ImportExecuteResponse(
            ImportId: importId,
            Status: tracker.Status,
            StatusUrl: $"/api/import/{importId}/status"
        );
    }

    public async Task<ImportStatusResponse> GetImportStatusAsync(string importId)
    {
        if (!ImportStatus.TryGetValue(importId, out var tracker))
        {
            throw new KeyNotFoundException($"Import {importId} not found");
        }

        return new ImportStatusResponse(
            ImportId: importId,
            Status: tracker.Status,
            ProgressPercent: tracker.ProgressPercent,
            TablesProcessed: tracker.TablesProcessed,
            TotalRows: tracker.TotalRows,
            Errors: tracker.Errors,
            CompletedAt: tracker.CompletedAt
        );
    }

    public async Task<bool> CancelImportAsync(string importId)
    {
        if (ImportStatus.TryGetValue(importId, out var tracker))
        {
            if (tracker.Status == "processing")
            {
                tracker.Status = "cancelled";
                return true;
            }
        }
        return false;
    }

    private async Task ExecuteImportInternalAsync(
        string importId,
        ImportPackageInfo pkgInfo,
        ImportExecuteRequest request,
        ImportStatusTracker tracker)
    {
        var tempDir = "";

        try
        {
            _logger.LogInformation("Starting import {ImportId}", importId);

            // Step 1: Re-extract package (since temp dir was deleted after validation)
            tracker.ProgressPercent = 10;
            if (!ExtractedDirectories.TryGetValue(pkgInfo.PackageId, out tempDir) || !Directory.Exists(tempDir))
                throw new InvalidOperationException("The validated package is no longer available. Validate it again.");

            tracker.ProgressPercent = 30;
            var canonicalData = new Dictionary<string, CanonicalData>();
            var tablesDir = Path.Combine(tempDir, "data", "tables");

            if (Directory.Exists(tablesDir))
            {
                foreach (var tableFile in Directory.GetFiles(tablesDir, "*.json"))
                {
                    try
                    {
                        var tableJson = await File.ReadAllTextAsync(tableFile);
                        var table = PhpExportJson.ReadTable(tableJson, Path.GetFileNameWithoutExtension(tableFile));
                        if (table != null)
                        {
                            canonicalData[table.TableName] = table;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Error loading table file {File}", tableFile);
                    }
                }
            }

            if (canonicalData.Count == 0)
            {
                throw new InvalidOperationException("No valid tables found in package");
            }

            // Step 3: Distribute to APIs
            tracker.ProgressPercent = 50;
            if (!request.DryRun)
            {
                var distributionResult = await _apiDistributor.DistributeAsync(canonicalData);

                tracker.TablesProcessed = distributionResult.ByTable.Count;
                tracker.TotalRows = distributionResult.TotalImported;

                foreach (var error in distributionResult.Errors)
                {
                    tracker.Errors.Add($"{error.TableName}: {error.ErrorMessage}");
                }
            }
            else
            {
                // Dry-run: just count what would be imported
                tracker.TablesProcessed = canonicalData.Count;
                tracker.TotalRows = canonicalData.Values.Sum(t => t.RowCount);
            }

            tracker.ProgressPercent = 100;
            tracker.Status = "completed";
            tracker.CompletedAt = DateTime.UtcNow;
            if (!request.DryRun && _ledger is not null && ImportAudits.TryRemove(pkgInfo.PackageId, out var audit))
            {
                var restored = await _ledger.ReadAllAsync();
                if (restored.LastOrDefault()?.EntryType != "export_snapshot"
                    || restored.LastOrDefault()?.Reference != audit.Hash)
                {
                    await _ledger.AppendEntryAsync(DateTime.UtcNow.Date, new LedgerEntry
                    {
                        EntryType = "export_snapshot",
                        SourceType = "export",
                        Reference = audit.Hash,
                        Notes = audit.Salt,
                        Status = "completed",
                        CreatedBy = "import"
                    });
                }
                await _ledger.AppendEntryAsync(DateTime.UtcNow.Date, new LedgerEntry
                {
                    EntryType = "restore_snapshot",
                    SourceType = "import",
                    SourceId = importId,
                    Reference = audit.Hash,
                    Notes = audit.Salt,
                    Status = "completed",
                    CreatedBy = "import"
                });
            }
            if (ExtractedDirectories.TryGetValue(pkgInfo.PackageId, out var extracted))
            {
                ExtractedDirectories.TryRemove(pkgInfo.PackageId, out _);
                try { Directory.Delete(extracted, true); } catch { }
            }

            _logger.LogInformation(
                "Import {ImportId} completed. Tables: {Tables}, Rows: {Rows}",
                importId, tracker.TablesProcessed, tracker.TotalRows);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Import {ImportId} failed", importId);
            tracker.Status = "failed";
            tracker.Errors.Add($"Import failed: {ex.Message}");
        }
        finally
        {
            // Clean up temp directory
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
        }
    }

    private byte[] OpenBytes(byte[] bytes, string? key)
    {
        if (!IsEncryptedPackage(bytes))
            return bytes;
        if (_secure is null)
            throw new System.Security.Cryptography.CryptographicException("The storage key is missing.");

        byte[]? supplied = null;
        if (!string.IsNullOrWhiteSpace(key))
        {
            supplied = HotelDruid.Api.Services.SecurePath.SecurePathService.ParseKey(key);
            _secure.AcceptImportKey(supplied);
        }

        return _secure.OpenExport(bytes, supplied);
    }

    private static bool IsEncryptedPackage(byte[] bytes)
        => HotelDruid.Extensions.SecureStorage.ExportPackageCipher.IsEnvelope(bytes)
            || HotelDruid.Extensions.SecureStorage.SecurePathCipher.IsEnvelope(bytes);

    private sealed record PendingImport(string FileName, byte[] Bytes);
    private sealed record ExportAudit(string Hash, string Salt);

    private class ImportStatusTracker
    {
        public string ImportId { get; set; } = string.Empty;
        public string Status { get; set; } = "pending";
        public int ProgressPercent { get; set; } = 0;
        public int TablesProcessed { get; set; } = 0;
        public int TotalRows { get; set; } = 0;
        public List<string> Errors { get; set; } = new();
        public DateTime CreatedAt { get; set; }
        public DateTime? CompletedAt { get; set; }
    }
}

