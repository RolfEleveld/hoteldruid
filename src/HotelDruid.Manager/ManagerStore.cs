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
        if (!File.Exists(JsonPath))
            return new ManagerDocument();
        return JsonSerializer.Deserialize<ManagerDocument>(File.ReadAllText(JsonPath), Json) ?? new ManagerDocument();
    }

    public void Save(ManagerDocument document)
    {
        var tmp = JsonPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(document, Json));
        File.Copy(tmp, JsonPath, overwrite: true);
        File.Delete(tmp);
    }
}
