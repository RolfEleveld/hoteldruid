using System.Text.Json;
using System.Text.Json.Serialization;

namespace HotelDruid.Manager;

public sealed class ManagerStore
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ManagerStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(Path.Combine(root, "manager"));
        Directory.CreateDirectory(Path.Combine(root, "versions"));
        Directory.CreateDirectory(Path.Combine(root, "downloads"));
        Directory.CreateDirectory(Path.Combine(root, "backups"));
    }

    public string Root { get; }

    public string JsonPath => Path.Combine(Root, "manager", "manager.json");

    public ManagerDocument Load()
    {
        using var held = Lock();
        if (!File.Exists(JsonPath))
            return new ManagerDocument();
        return ReadDocument(JsonPath) ?? ReadDocument(JsonPath + ".bak")
            ?? throw new InvalidOperationException("manager.json exists but is empty or unreadable.");
    }

    public void Save(ManagerDocument document)
    {
        using var held = Lock();
        var tmp = JsonPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(document, Json));
            if (File.Exists(JsonPath) && ReadDocument(JsonPath) is not null)
                File.Copy(JsonPath, JsonPath + ".bak", overwrite: true);
            File.Move(tmp, JsonPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    private static ManagerDocument? ReadDocument(string path)
    {
        if (!File.Exists(path))
            return null;
        try
        {
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
                return null;
            return JsonSerializer.Deserialize<ManagerDocument>(json, Json);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private FileStream Lock()
    {
        var path = JsonPath + ".lock";
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(20);
            }
        }
    }
}
