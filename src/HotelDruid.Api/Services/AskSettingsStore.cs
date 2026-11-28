using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public sealed class AskSettingsStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AskSettingsStore(string path) => _path = path;

    public async Task<AskFile> ReadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(_path))
                return new AskFile();
            await using var stream = File.OpenRead(_path);
            return await JsonSerializer.DeserializeAsync<AskFile>(stream, Json) ?? new AskFile();
        }
        catch (JsonException)
        {
            return new AskFile { LastError = "The language-model settings file could not be read." };
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<AskSettings> UpdateAsync(AskSettingsUpdate update)
    {
        var where = string.IsNullOrWhiteSpace(update.Where) ? AskPlacement.Off : update.Where.Trim().ToLowerInvariant();
        var face = string.IsNullOrWhiteSpace(update.Interface) ? AskInterface.OpenAi : update.Interface.Trim().ToLowerInvariant();
        if (!AskPlacement.Known(where))
            throw new InvalidOperationException("Where must be off, local, or remote.");
        if (!AskInterface.Known(face))
            throw new InvalidOperationException("Interface must be openai or ollama.");

        var url = (update.BaseUrl ?? "").Trim().TrimEnd('/');
        var model = (update.Model ?? "").Trim();
        if (update.Enabled && where == AskPlacement.Off)
            throw new InvalidOperationException("Choose local or remote before showing the question bar.");
        if (update.Enabled && (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(model)))
            throw new InvalidOperationException("A shown question bar needs an address and a model name.");
        if (update.Enabled && (!Uri.TryCreate(url, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https")))
            throw new InvalidOperationException("The address must be an absolute http or https URL.");

        await _gate.WaitAsync();
        try
        {
            var current = new AskFile();
            if (File.Exists(_path))
            {
                await using var existing = File.OpenRead(_path);
                current = await JsonSerializer.DeserializeAsync<AskFile>(existing, Json) ?? new AskFile();
            }

            current.Enabled = update.Enabled && where != AskPlacement.Off;
            current.Where = where;
            current.Interface = face;
            current.BaseUrl = url;
            current.Model = model;
            current.LastError = null;
            if (update.ApiKey is not null)
                current.ApiKey = string.IsNullOrEmpty(update.ApiKey) ? null : update.ApiKey;

            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(current, Json));
            File.Move(temp, _path, overwrite: true);
            return current.ToPublic();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RememberErrorAsync(string error)
    {
        await _gate.WaitAsync();
        try
        {
            var current = new AskFile();
            if (File.Exists(_path))
            {
                await using var existing = File.OpenRead(_path);
                current = await JsonSerializer.DeserializeAsync<AskFile>(existing, Json) ?? new AskFile();
            }

            current.LastError = error;
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var temp = _path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(current, Json));
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            _gate.Release();
        }
    }
}

public sealed class AskFile
{
    public bool Enabled { get; set; }
    public string Where { get; set; } = AskPlacement.Off;
    public string Interface { get; set; } = AskInterface.OpenAi;
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public string? ApiKey { get; set; }
    public string? LastError { get; set; }

    public AskSettings ToPublic() => new()
    {
        Enabled = Enabled,
        Where = Where,
        Interface = Interface,
        BaseUrl = BaseUrl,
        Model = Model,
        HasKey = !string.IsNullOrEmpty(ApiKey),
        LastError = LastError
    };
}
