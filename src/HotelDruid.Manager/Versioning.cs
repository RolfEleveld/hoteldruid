using System.Security.Cryptography;
using System.Text.Json;

namespace HotelDruid.Manager;

public static class Versioning
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public static bool IsNewer(int installedBuild, int availableBuild)
        => availableBuild > installedBuild;

    public static int ParseBuild(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return 0;
        var last = label.Split('.').Last();
        return int.TryParse(last, out var build) ? build : 0;
    }

    public static int RestoredBuild(int previousBuild, string? previousLabel)
        => previousBuild > 0 ? previousBuild : ParseBuild(previousLabel);

    public const string NoPreviousBuild = "This house has no previous build to roll back to.";

    public static bool IsNoPreviousBuild(string? error)
        => !string.IsNullOrWhiteSpace(error)
            && error.Trim().EndsWith("has no previous build to roll back to.", StringComparison.OrdinalIgnoreCase);

    public static string PackageKey()
    {
        if (OperatingSystem.IsWindows())
            return "win-x64";
        return "linux-x64";
    }

    public static async Task<VersionFile> DownloadVersionAsync(HttpClient http, string url, CancellationToken cancellationToken)
    {
        await using var stream = await http.GetStreamAsync(url, cancellationToken);
        var file = await JsonSerializer.DeserializeAsync<VersionFile>(stream, Json, cancellationToken);
        if (file is null || file.Build <= 0 || string.IsNullOrWhiteSpace(file.Label))
            throw new InvalidOperationException("version.json is missing the build label.");
        return file;
    }

    public static async Task DownloadPackageAsync(HttpClient http, string url, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var partial = destination + ".partial";
        try
        {
            await using var input = await http.GetStreamAsync(url, cancellationToken);
            await using var output = File.Create(partial);
            await input.CopyToAsync(output, cancellationToken);
            output.Close();
            File.Copy(partial, destination, overwrite: true);
        }
        finally
        {
            if (File.Exists(partial))
                File.Delete(partial);
        }
    }

    public static string Sha256File(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool HashMatches(string path, string expected)
        => string.Equals(Sha256File(path), expected.Trim(), StringComparison.OrdinalIgnoreCase);
}
