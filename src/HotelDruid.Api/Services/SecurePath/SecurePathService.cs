using System.Diagnostics;
using System.Security.Cryptography;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services.SecurePath;

public sealed record ExportSeal(byte[] Bytes, string Hash, string Salt);

public sealed record SecurePathReport(
    bool Allowed,
    bool Ready,
    bool Tls,
    bool Tls13,
    string DiskEncryption,
    string FolderEncryption,
    bool StorageKey,
    bool ApplicationEncryption,
    bool ExportEncryption,
    string KeyPath,
    IReadOnlyList<string> Notes);

/// <summary>
/// Assure secure path and storage. One switch turns on TLS, encrypted files,
/// and encrypted export. Linux and Windows use the same steps.
/// </summary>
public sealed class SecurePathService : HotelDruid.Channels.ISecurePathSwitch
{
    private readonly string _dataRoot;
    private readonly string _keyDirectory;
    private readonly IServiceProvider _services;
    private readonly ILogger<SecurePathService> _logger;
    private SecurePathCipher? _cipher;
    private readonly Dictionary<string, SecurePathCipher> _folderCiphers = new(StringComparer.OrdinalIgnoreCase);
    private byte[]? _exportKey;
    private bool _encryptWrites;

    public SecurePathService(string dataRoot, IServiceProvider services, ILogger<SecurePathService> logger)
    {
        _dataRoot = dataRoot;
        _services = services;
        _logger = logger;
        _keyDirectory = KeyDirectoryFor(dataRoot);
        _cipher = TryLoadCipher();
    }

    public SecurePathCipher? Cipher => _cipher;

    public static string KeyDirectoryFor(string dataRoot)
    {
        var configured = Environment.GetEnvironmentVariable("HOTELDRUID_STORAGE_KEY_DIR");
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim();
        var full = Path.GetFullPath(dataRoot);
        var parent = Path.GetDirectoryName(full) ?? full;
        return Path.Combine(parent, Path.GetFileName(full) + ".keys");
    }

    public async Task<SecurePathReport> InspectAsync(HttpContext? context)
    {
        var config = await Store().GetAsync();
        var allowed = config?.AssureSecurePathAndStorage == true;
        var tls = TlsState(context);
        var disk = DetectDiskEncryption(_dataRoot);
        var folder = DetectFolderEncryption(_dataRoot);
        var key = _cipher is not null || File.Exists(KeyPath());
        var notes = new List<string>();
        if (!tls.Https)
            notes.Add("tls-required");
        if (tls.Https && !tls.Tls13 && !tls.Proxy)
            notes.Add("tls13-required");
        if (disk != "encrypted" && folder != "encrypted")
            notes.Add("application-encryption");
        var ready = tls.Https && (tls.Tls13 || tls.Proxy) && key;
        return new SecurePathReport(
            allowed,
            ready,
            tls.Https,
            tls.Tls13 || tls.Proxy,
            disk,
            folder,
            key,
            _cipher?.EncryptWrites == true,
            allowed,
            KeyPath(),
            notes);
    }

    public async Task<(bool Ok, string? Error)> PrepareAsync(HttpContext context, bool enable)
    {
        if (!enable)
        {
            await RewriteStoreAsync(encrypt: false);
            SetEncryptWrites(false);
            return (true, null);
        }

        var tls = TlsState(context);
        if (!tls.Https)
            return (false, "tls-required");
        if (!tls.Tls13 && !tls.Proxy)
            return (false, "tls13-required");

        EnsureStorageKeys();
        TryEnableFolderEncryption(_dataRoot);
        SetEncryptWrites(true);
        await RewriteStoreAsync(encrypt: true);
        return (true, null);
    }

    public async Task ApplySavedConfigurationAsync()
    {
        LoadExistingStorageKeys();
        var config = await Store().GetAsync();
        if (config?.AssureSecurePathAndStorage == true)
        {
            EnsureStorageKeys();
            SetEncryptWrites(true);
        }
        else
        {
            SetEncryptWrites(false);
        }
    }

    public async Task<(bool Ok, string? Error)> AllowsKnownConnectorAsync()
    {
        var config = await Store().GetAsync();
        if (config?.AssureSecurePathAndStorage != true)
            return (false, "secure-path-required");
        return (true, null);
    }

    public async Task<ExportSeal> ProtectExportAsync(byte[] zip)
    {
        var config = await Store().GetAsync();
        if (config?.AssureSecurePathAndStorage != true)
            return new ExportSeal(zip, "", "");
        EnsureExportKey();
        var salt = config.ExportSaltPerBackup
            ? RandomNumberGenerator.GetBytes(ExportPackageCipher.SaltLength)
            : new byte[ExportPackageCipher.SaltLength];
        var packed = ExportPackageCipher.Protect(_exportKey!, zip, salt);
        return new ExportSeal(packed, ExportPackageCipher.Hash(packed), ExportPackageCipher.SaltText(salt));
    }

    public void EnsureExportKey()
    {
        if (_exportKey is not null)
            return;
        var path = ExportKeyPath();
        if (File.Exists(path))
        {
            var stored = File.ReadAllBytes(path);
            if (stored.Length == 32)
            {
                _exportKey = stored;
                return;
            }
        }

        Directory.CreateDirectory(_keyDirectory);
        Restrict(_keyDirectory);
        _exportKey = RandomNumberGenerator.GetBytes(32);
        File.WriteAllBytes(path, _exportKey);
        Restrict(path);
        _logger.LogInformation("Export key created at {KeyPath}", path);
    }

    public string? ExportRecoveryText()
    {
        EnsureExportKeyLoaded();
        return _exportKey is null ? null : Convert.ToBase64String(_exportKey);
    }

    public string? ExportQrPayload()
    {
        var text = ExportRecoveryText();
        return text is null ? null : KeyPrefix + text;
    }

    public bool AcceptImportKey(byte[] key)
    {
        if (key.Length != 32)
            throw new CryptographicException("The export key must be 32 bytes.");
        EnsureExportKeyLoaded();
        if (_exportKey is not null)
            return _exportKey.AsSpan().SequenceEqual(key);

        Directory.CreateDirectory(_keyDirectory);
        Restrict(_keyDirectory);
        File.WriteAllBytes(ExportKeyPath(), key);
        Restrict(ExportKeyPath());
        _exportKey = key;
        return true;
    }

    public byte[] OpenExport(byte[] stored, byte[]? key = null)
    {
        if (ExportPackageCipher.IsEnvelope(stored))
        {
            var use = key ?? LoadedExportKey() ?? throw new CryptographicException("The export key is missing.");
            return ExportPackageCipher.Unprotect(use, stored);
        }

        if (!SecurePathCipher.IsEnvelope(stored))
            return stored;
        if (key is not null)
            return new SecurePathCipher(key).Unprotect(stored);
        if (_cipher is null)
            throw new CryptographicException("The storage key is missing.");
        return _cipher.Unprotect(stored);
    }

    public SecurePathCipher? CipherFor(string folder)
    {
        if (_folderCiphers.TryGetValue(folder, out var cipher))
            return cipher;
        var loaded = LoadFolderCipher(folder, create: _encryptWrites);
        if (loaded is not null)
            return loaded;
        return _cipher;
    }

    public string ReadStoredText(string folder, string stored)
    {
        var cipher = CipherFor(folder);
        if (cipher is null)
            return stored;
        try
        {
            return cipher.ReadStoredText(stored);
        }
        catch (CryptographicException) when (_cipher is not null && !ReferenceEquals(cipher, _cipher))
        {
            return _cipher.ReadStoredText(stored);
        }
    }

    public string WriteStoredText(string folder, string plain)
    {
        var cipher = CipherFor(folder);
        if (cipher is null || !cipher.EncryptWrites)
            return plain;
        return cipher.ProtectText(plain);
    }

    public const string KeyPrefix = "HDKEY1:";

    public byte[]? TryReadKey()
    {
        var path = KeyPath();
        if (!File.Exists(path))
            return null;
        try
        {
            var stored = File.ReadAllBytes(path);
            if (stored.Length != 32)
                return null;
            _cipher ??= new SecurePathCipher(stored);
            return stored;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Secure path storage key could not be read.");
            return null;
        }
    }

    public string? ExportKeyText() => ExportRecoveryText();

    public string? QrPayload() => ExportQrPayload();

    public static byte[] ParseKey(string text)
    {
        var value = (text ?? "").Trim();
        if (value.StartsWith(KeyPrefix, StringComparison.OrdinalIgnoreCase))
            value = value[KeyPrefix.Length..].Trim();
        var key = Convert.FromBase64String(value);
        if (key.Length != 32)
            throw new CryptographicException("The storage key must be 32 bytes.");
        return key;
    }

    /// <summary>
    /// Keep a supplied key as this hotel's storage key when none is stored yet.
    /// An existing key is left in place.
    /// </summary>

    private ISystemConfigurationStore Store()
        => _services.GetRequiredService<ISystemConfigurationStore>();

    private void EnsureKey()
    {
        if (_cipher is not null)
            return;
        Directory.CreateDirectory(_keyDirectory);
        Restrict(_keyDirectory);
        var key = RandomNumberGenerator.GetBytes(32);
        var path = KeyPath();
        File.WriteAllBytes(path, key);
        Restrict(path);
        _cipher = new SecurePathCipher(key);
        _logger.LogInformation("Secure path storage key created at {KeyPath}", path);
    }

    private SecurePathCipher? TryLoadCipher()
    {
        var path = KeyPath();
        if (!File.Exists(path))
            return null;
        try
        {
            var stored = File.ReadAllBytes(path);
            if (stored.Length != 32)
                return null;
            return new SecurePathCipher(stored);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Secure path storage key could not be read.");
            return null;
        }
    }

    private string KeyPath() => Path.Combine(_keyDirectory, "storage.key");

    private async Task RewriteStoreAsync(bool encrypt)
    {
        if (!Directory.Exists(_dataRoot))
            return;
        if (encrypt)
            EnsureStorageKeys();
        foreach (var file in Directory.EnumerateFiles(_dataRoot, "*.json", SearchOption.AllDirectories))
        {
            var folder = FolderOf(file);
            var stored = await File.ReadAllTextAsync(file);
            var plain = ReadStoredText(folder, stored);
            var cipher = CipherFor(folder);
            var next = encrypt && cipher is not null ? cipher.ProtectText(plain) : plain;
            if (!string.Equals(stored, next, StringComparison.Ordinal))
                await File.WriteAllTextAsync(file, next);
        }
    }

    private void LoadExistingStorageKeys()
    {
        var storageDir = Path.Combine(_keyDirectory, "storage");
        if (!Directory.Exists(storageDir))
            return;
        foreach (var file in Directory.GetFiles(storageDir, "*.key"))
            LoadFolderCipher(Path.GetFileNameWithoutExtension(file));
    }

    private void EnsureStorageKeys()
    {
        Directory.CreateDirectory(_keyDirectory);
        Restrict(_keyDirectory);
        var storageDir = Path.Combine(_keyDirectory, "storage");
        Directory.CreateDirectory(storageDir);
        Restrict(storageDir);
        foreach (var folder in StorageFolders())
            LoadFolderCipher(folder, create: true);
    }

    private IEnumerable<string> StorageFolders()
    {
        yield return "ledger";
        var collections = Path.Combine(_dataRoot, "collections");
        if (!Directory.Exists(collections))
            yield break;
        foreach (var dir in Directory.GetDirectories(collections))
            yield return Path.GetFileName(dir);
    }

    private SecurePathCipher? LoadFolderCipher(string folder, bool create = false)
    {
        if (_folderCiphers.TryGetValue(folder, out var existing))
            return existing;
        var path = Path.Combine(_keyDirectory, "storage", folder + ".key");
        if (!File.Exists(path))
        {
            if (!create)
                return null;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(path, key);
            Restrict(path);
        }

        var stored = File.ReadAllBytes(path);
        if (stored.Length != 32)
            return null;
        var cipher = new SecurePathCipher(stored) { EncryptWrites = _encryptWrites };
        _folderCiphers[folder] = cipher;
        return cipher;
    }

    private void SetEncryptWrites(bool encrypt)
    {
        _encryptWrites = encrypt;
        if (_cipher is not null)
            _cipher.EncryptWrites = encrypt;
        foreach (var cipher in _folderCiphers.Values)
            cipher.EncryptWrites = encrypt;
    }

    private string FolderOf(string file)
    {
        var relative = Path.GetRelativePath(_dataRoot, file);
        var parts = relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parts.Length >= 2 && parts[0].Equals("collections", StringComparison.OrdinalIgnoreCase))
            return parts[1];
        return parts.Length > 0 ? parts[0] : "ledger";
    }

    private void EnsureExportKeyLoaded()
    {
        if (_exportKey is not null)
            return;
        var path = ExportKeyPath();
        if (!File.Exists(path))
            return;
        var stored = File.ReadAllBytes(path);
        if (stored.Length == 32)
            _exportKey = stored;
    }

    private byte[]? LoadedExportKey()
    {
        EnsureExportKeyLoaded();
        return _exportKey;
    }

    private string ExportKeyPath() => Path.Combine(_keyDirectory, "export.key");

    private static (bool Https, bool Tls13, bool Proxy) TlsState(HttpContext? context)
    {
        if (context is null)
            return (false, false, false);
        var proxy = string.Equals(context.Request.Headers["X-Forwarded-Proto"], "https", StringComparison.OrdinalIgnoreCase)
            && string.Equals(Environment.GetEnvironmentVariable("HOTELDRUID_TRUST_PROXY"), "true", StringComparison.OrdinalIgnoreCase);
        var https = context.Request.IsHttps || proxy;
        var feature = context.Features.Get<Microsoft.AspNetCore.Connections.Features.ITlsHandshakeFeature>();
        var tls13 = feature?.Protocol == System.Security.Authentication.SslProtocols.Tls13;
        return (https, tls13, proxy);
    }

    private static string DetectDiskEncryption(string dataRoot)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var root = Path.GetPathRoot(Path.GetFullPath(dataRoot));
                var output = Run("manage-bde", $"-status {root}");
                if (output.Contains("Protection On", StringComparison.OrdinalIgnoreCase)
                    || output.Contains("Fully Encrypted", StringComparison.OrdinalIgnoreCase))
                    return "encrypted";
                if (output.Contains("Protection Off", StringComparison.OrdinalIgnoreCase))
                    return "plain";
                return "unknown";
            }

            var source = Run("findmnt", $"-n -o SOURCE --target {dataRoot}");
            if (source.Contains("/dev/mapper/", StringComparison.Ordinal) || source.Contains("crypt", StringComparison.OrdinalIgnoreCase))
                return "encrypted";
            return string.IsNullOrWhiteSpace(source) ? "unknown" : "plain";
        }
        catch
        {
            return "unknown";
        }
    }

    private static string DetectFolderEncryption(string dataRoot)
    {
        try
        {
            if (!Directory.Exists(dataRoot))
                return "unknown";
            if (OperatingSystem.IsWindows())
            {
                var encrypted = (File.GetAttributes(dataRoot) & FileAttributes.Encrypted) != 0;
                return encrypted ? "encrypted" : "plain";
            }

            return "unsupported";
        }
        catch
        {
            return "unknown";
        }
    }

    private static void TryEnableFolderEncryption(string dataRoot)
    {
        if (!OperatingSystem.IsWindows() || !Directory.Exists(dataRoot))
            return;
        if (DetectDiskEncryption(dataRoot) == "encrypted")
            return;
        try
        {
            Run("cipher", $"/e /s:\"{dataRoot}\"");
        }
        catch
        {
        }
    }

    private static void Restrict(string path)
    {
        if (OperatingSystem.IsWindows())
            return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | (Directory.Exists(path) ? UnixFileMode.UserExecute : 0));
        }
        catch
        {
        }
    }

    private static string Run(string file, string arguments)
    {
        var start = new ProcessStartInfo(file, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        using var process = Process.Start(start);
        if (process is null)
            return "";
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit(5000);
        return output;
    }
}
