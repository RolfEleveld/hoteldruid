using System.Text.Json;

namespace HotelDruid.Pat;

/// <summary>
/// One JSON file per token under collections/personal_access_tokens. No database.
/// </summary>
public sealed class PatFileStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public PatFileStore(string dataRoot)
    {
        _directory = Path.Combine(dataRoot, "collections", PatLimits.Collection);
    }

    public string DirectoryPath => _directory;

    public async Task<IReadOnlyList<PatRecord>> ListAsync()
    {
        await _gate.WaitAsync();
        try
        {
            return LoadAll();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PatRecord?> GetAsync(string id)
    {
        await _gate.WaitAsync();
        try
        {
            return Load(id);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<PatRecord?> FindByHashAsync(string hash)
    {
        await _gate.WaitAsync();
        try
        {
            return LoadAll().FirstOrDefault(row => string.Equals(row.Hash, hash, StringComparison.Ordinal));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveAsync(PatRecord record)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(_directory);
            var path = FilePath(record.Id);
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(record, Json));
            File.Move(temp, path, overwrite: true);
            await WriteIndexAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private List<PatRecord> LoadAll()
    {
        if (!Directory.Exists(_directory))
            return [];
        var rows = new List<PatRecord>();
        foreach (var file in Directory.EnumerateFiles(_directory, "*.json"))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith('_'))
                continue;
            var row = ReadFile(file);
            if (row is not null)
                rows.Add(row);
        }
        return rows;
    }

    private PatRecord? Load(string id)
    {
        var path = FilePath(id);
        return File.Exists(path) ? ReadFile(path) : null;
    }

    private static PatRecord? ReadFile(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<PatRecord>(File.ReadAllText(path), Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task WriteIndexAsync()
    {
        var index = LoadAll()
            .Where(row => !string.IsNullOrWhiteSpace(row.Hash))
            .ToDictionary(row => row.Hash, row => row.Id, StringComparer.Ordinal);
        var path = Path.Combine(_directory, "_index.json");
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(index, Json));
        File.Move(temp, path, overwrite: true);
    }

    private string FilePath(string id) => Path.Combine(_directory, id + ".json");
}
