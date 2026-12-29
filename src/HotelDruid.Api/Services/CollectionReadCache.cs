using System.Text.Json;
using System.Text.Json.Serialization;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// Derived read cache for a large collection. Individual entity files stay the
/// source of truth. A missing, stale, or unreadable cache is ignored and rebuilt
/// from those files.
/// </summary>
internal sealed class CollectionReadCache
{
    private readonly string _dataRoot;
    private readonly SecurePath.SecurePathService? _secure;
    private readonly JsonSerializerOptions _jsonOptions;

    public CollectionReadCache(string dataRoot, SecurePath.SecurePathService? secure = null)
    {
        _dataRoot = dataRoot ?? throw new ArgumentNullException(nameof(dataRoot));
        _secure = secure;
        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = false,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    public bool TryLoad<T>(string collectionName, out Dictionary<string, T> documents) where T : class
    {
        documents = new Dictionary<string, T>(StringComparer.Ordinal);
        var collectionPath = CollectionPath(collectionName);
        var cachePath = CachePath(collectionName);
        if (!Directory.Exists(collectionPath) || !File.Exists(cachePath))
            return false;

        try
        {
            var stored = ReadShared(cachePath);
            var json = ReadStored(collectionName, stored);
            var parsed = JsonSerializer.Deserialize<CacheFile<T>>(json, _jsonOptions);
            if (parsed?.Documents is null || parsed.Version != 2)
                return false;

            var files = EnumerateDocumentFiles(collectionPath);
            if (files.Count != parsed.Documents.Count || parsed.EntryCount != parsed.Documents.Count)
                return false;
            if (parsed.Files is null || parsed.Files.Count != files.Count)
                return false;

            foreach (var file in files)
            {
                var id = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(id) || !parsed.Documents.TryGetValue(id, out var document) || document is null)
                    return false;
                if (!parsed.Files.TryGetValue(id, out var stamp) || !StampMatches(file, stamp))
                    return false;
                documents[id] = document;
            }

            return documents.Count == files.Count;
        }
        catch (Exception)
        {
            documents.Clear();
            return false;
        }
    }

    public void Save<T>(string collectionName, IReadOnlyDictionary<string, T> documents) where T : class
    {
        var collectionPath = CollectionPath(collectionName);
        Directory.CreateDirectory(collectionPath);
        var cachePath = CachePath(collectionName);
        var payload = new CacheFile<T>
        {
            Version = 2,
            EntryCount = documents.Count,
            Documents = new Dictionary<string, T>(documents, StringComparer.Ordinal),
            Files = ReadStamps(collectionPath)
        };
        var json = JsonSerializer.Serialize(payload, _jsonOptions);
        var stored = WriteStored(collectionName, json);
        var tempPath = cachePath + ".tmp";
        File.WriteAllText(tempPath, stored);
        MoveIntoPlace(tempPath, cachePath);
    }

    public void Invalidate(string collectionName)
    {
        var cachePath = CachePath(collectionName);
        try
        {
            if (File.Exists(cachePath))
                File.Delete(cachePath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public static List<string> EnumerateDocumentFiles(string collectionPath)
    {
        if (!Directory.Exists(collectionPath))
            return [];

        return Directory.GetFiles(collectionPath, "*.json", SearchOption.AllDirectories)
            .Where(path => !StoreLayout.IsCollectionMetaFile(Path.GetFileName(path)))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static void MoveIntoPlace(string tempPath, string cachePath)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(tempPath, cachePath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 40)
            {
                Thread.Sleep(15);
            }
        }
    }

    private string CollectionPath(string collectionName)
        => Path.Combine(_dataRoot, "collections", collectionName);

    private string CachePath(string collectionName)
        => Path.Combine(CollectionPath(collectionName), StoreLayout.CacheFileName);

    private string ReadStored(string collectionName, string stored)
        => _secure is null ? stored : _secure.ReadStoredText(collectionName, stored);

    private string WriteStored(string collectionName, string plain)
        => _secure is null ? plain : _secure.WriteStoredText(collectionName, plain);

    private static Dictionary<string, FileStamp> ReadStamps(string collectionPath)
    {
        var stamps = new Dictionary<string, FileStamp>(StringComparer.Ordinal);
        foreach (var file in EnumerateDocumentFiles(collectionPath))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var info = new FileInfo(file);
            stamps[id] = new FileStamp
            {
                Length = info.Length,
                WriteTicks = info.LastWriteTimeUtc.Ticks
            };
        }

        return stamps;
    }

    private static bool StampMatches(string file, FileStamp stamp)
    {
        var info = new FileInfo(file);
        return info.Exists && info.Length == stamp.Length && info.LastWriteTimeUtc.Ticks == stamp.WriteTicks;
    }

    private sealed class CacheFile<T> where T : class
    {
        public int Version { get; set; }
        public int EntryCount { get; set; }
        public Dictionary<string, T>? Documents { get; set; }
        public Dictionary<string, FileStamp>? Files { get; set; }
    }

    private sealed class FileStamp
    {
        public long Length { get; set; }
        public long WriteTicks { get; set; }
    }
}
