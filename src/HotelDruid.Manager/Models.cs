using System.Text.Json;
using System.Text.Json.Serialization;

namespace HotelDruid.Manager;

public sealed class VersionFile
{
    public string Version { get; set; } = "";
    public int Build { get; set; }
    public string Label { get; set; } = "";
    public string Commit { get; set; } = "";
    public string PublishedUtc { get; set; } = "";
    public Dictionary<string, VersionPackage> Packages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public VersionContainer? Container { get; set; }
}

public sealed class VersionPackage
{
    public string File { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

public sealed class VersionContainer
{
    public string Image { get; set; } = "";
    public string Digest { get; set; } = "";
}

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
    public int LoopbackPort { get; set; } = 18741;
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

public sealed class StatusResponse
{
    [JsonPropertyName("BuildNumber")]
    public string? BuildNumber { get; set; }

    [JsonPropertyName("Standby")]
    public bool Standby { get; set; }
}
