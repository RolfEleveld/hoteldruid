using System.Text.Json;

namespace HotelDruid.Channels.Host;

/// <summary>
/// One JSON file per hosted-agent record. No database.
/// </summary>
public sealed class HostFileStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _dataRoot;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HostFileStore(string dataRoot)
    {
        _dataRoot = dataRoot;
        Directory.CreateDirectory(_dataRoot);
    }

    public string DataRoot => _dataRoot;

    public async Task<IReadOnlyList<T>> ListAsync<T>(string collection)
    {
        await _gate.WaitAsync();
        try
        {
            return LoadAll<T>(collection);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<T?> GetAsync<T>(string collection, string id) where T : class
    {
        await _gate.WaitAsync();
        try
        {
            return Load<T>(collection, id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync<T>(string collection, string id, T record)
    {
        await _gate.WaitAsync();
        try
        {
            var directory = DirectoryOf(collection);
            Directory.CreateDirectory(directory);
            var path = FilePath(collection, id);
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(record, Json));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteAsync(string collection, string id)
    {
        await _gate.WaitAsync();
        try
        {
            var path = FilePath(collection, id);
            if (File.Exists(path))
                File.Delete(path);
        }
        finally
        {
            _gate.Release();
        }
    }

    public IEnumerable<string> AllJsonFiles()
    {
        if (!Directory.Exists(_dataRoot))
            yield break;
        foreach (var file in Directory.EnumerateFiles(_dataRoot, "*.json", SearchOption.AllDirectories))
            yield return file;
    }

    private List<T> LoadAll<T>(string collection)
    {
        var directory = DirectoryOf(collection);
        if (!Directory.Exists(directory))
            return [];
        var rows = new List<T>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            var row = ReadFile<T>(file);
            if (row is not null)
                rows.Add(row);
        }
        return rows;
    }

    private T? Load<T>(string collection, string id) where T : class
    {
        var path = FilePath(collection, id);
        return File.Exists(path) ? ReadFile<T>(path) : null;
    }

    private static T? ReadFile<T>(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private string DirectoryOf(string collection)
        => Path.Combine(_dataRoot, "collections", collection);

    private string FilePath(string collection, string id)
        => Path.Combine(DirectoryOf(collection), id + ".json");
}
