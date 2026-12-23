using System.Text.Json;
using System.Text.Json.Serialization;

namespace HotelDruid.Api.Services;

public sealed class ManagerDocument
{
    public string HouseMode { get; set; } = "independent";
    public bool AutoUpdate { get; set; }
    public string CheckKind { get; set; } = "daily";
    public string CheckAt { get; set; } = "03:00";
    public int CheckIntervalHours { get; set; } = 24;
    public string? LastCheckUtc { get; set; }
    public string? NextCheckUtc { get; set; }
    public bool LastCheckFailed { get; set; }
    public string? LastCheckError { get; set; }
    public string? LatestLabel { get; set; }
    public string? LatestPublishedUtc { get; set; }
    public string? MixedState { get; set; }
    public List<string> MixedHouses { get; set; } = [];
    public string? LastChangedBy { get; set; }
    public string? LastChangedUtc { get; set; }
    public int LoopbackPort { get; set; } = ManagerPaths.DefaultLoopbackPort;
    public string? DeployedBy { get; set; }
    public string? CertificatePath { get; set; }
    public string? CertificateKeyPath { get; set; }
    public string? CertificatePassword { get; set; }
    public string? CertificateThumbprint { get; set; }
    public string? VersionUrl { get; set; }
    public string? PackageBaseUrl { get; set; }
    public List<ManagerHouse> Houses { get; set; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class ManagerHouse
{
    public string Name { get; set; } = "";
    public int HttpPort { get; set; }
    public int HttpsPort { get; set; }
    public string DataFolder { get; set; } = "";
    public string? InstalledLabel { get; set; }
    public int InstalledBuild { get; set; }
    public string? PreviousLabel { get; set; }
    public int PreviousBuild { get; set; }
    public string? StagedLabel { get; set; }
    public int StagedBuild { get; set; }
    public int SidePort { get; set; }
    public string State { get; set; } = "idle";
    public string? ScheduledSwitchUtc { get; set; }
    public string? PreloadWarning { get; set; }
    public string? LastError { get; set; }
    public ManagerSmoke? StagedSmoke { get; set; }
    public ManagerSmoke? SwitchSmoke { get; set; }
    public int? PublicPid { get; set; }
    public int? SidePid { get; set; }
    public bool ForceSmokeFailure { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

public sealed class ManagerSmoke
{
    public bool Passed { get; set; }
    public string? Detail { get; set; }
    public string? AtUtc { get; set; }
}

public static class ManagerStateFile
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static ManagerDocument Load(string root)
    {
        var path = ManagerPaths.ManagerJson(root);
        using var held = Lock(path);
        if (!File.Exists(path))
            return new ManagerDocument();
        return ReadDocument(path) ?? ReadDocument(path + ".bak")
            ?? throw new InvalidOperationException("manager.json exists but is empty or unreadable.");
    }

    public static void Save(string root, ManagerDocument document)
    {
        var path = ManagerPaths.ManagerJson(root);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var held = Lock(path);
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(document, Json));
            if (File.Exists(path) && ReadDocument(path) is not null)
                File.Copy(path, path + ".bak", overwrite: true);
            File.Move(tmp, path, overwrite: true);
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

    private static FileStream Lock(string path)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (true)
        {
            try
            {
                return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(20);
            }
        }
    }
}
