using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;

namespace HotelDruid.Manager;

public sealed class HouseRuntime
{
    private readonly ManagerStore _store;
    private readonly HttpClient _http;

    public HouseRuntime(ManagerStore store, HttpClient http)
    {
        _store = store;
        _http = http;
    }

    public string VersionDir(string label) => Path.Combine(_store.Root, "versions", label);

    public bool HasBuild(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return false;
        var dir = VersionDir(label);
        if (!Directory.Exists(dir))
            return false;
        try
        {
            FindExecutable(dir);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
    }

    public void Unpack(string zipPath, string label)
    {
        var dest = VersionDir(label);
        if (Directory.Exists(dest))
            Directory.Delete(dest, recursive: true);
        Directory.CreateDirectory(dest);
        ZipFile.ExtractToDirectory(zipPath, dest);
        MakeExecutable(dest);
    }

    public void KeepCurrentAndPrevious(ManagerDocument document)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var house in document.Houses)
        {
            if (!string.IsNullOrWhiteSpace(house.InstalledLabel))
                keep.Add(house.InstalledLabel);
            if (!string.IsNullOrWhiteSpace(house.PreviousLabel))
                keep.Add(house.PreviousLabel);
            if (!string.IsNullOrWhiteSpace(house.StagedLabel))
                keep.Add(house.StagedLabel);
        }

        var versions = Path.Combine(_store.Root, "versions");
        if (!Directory.Exists(versions))
            return;
        foreach (var dir in Directory.GetDirectories(versions))
        {
            var name = Path.GetFileName(dir);
            if (!keep.Contains(name))
                Directory.Delete(dir, recursive: true);
        }
    }

    public Process StartHouse(ManagerDocument document, ManagerHouse house, string label, int port, bool standby, bool https, bool forceSmokeFailure = false)
    {
        var dir = VersionDir(label);
        var exe = FindExecutable(dir);
        var start = new ProcessStartInfo
        {
            FileName = exe.FileName,
            Arguments = exe.Arguments,
            WorkingDirectory = dir,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var scheme = https && (!string.IsNullOrWhiteSpace(document.CertificatePath) || !string.IsNullOrWhiteSpace(document.CertificateThumbprint)) ? "https" : "http";
        start.Environment["HOTELDRUID_DATAROOT"] = house.DataFolder;
        start.Environment["HOTELDRUID_LOGDIR"] = Path.Combine(Path.GetDirectoryName(house.DataFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? house.DataFolder, "logs");
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        if (!standby && house.HttpPort > 0 && house.HttpsPort > 0 && scheme == "https")
            start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{house.HttpPort};https://127.0.0.1:{house.HttpsPort}";
        else
            start.Environment["ASPNETCORE_URLS"] = $"{scheme}://127.0.0.1:{port}";
        start.Environment["HOTELDRUID_MANAGER_ROOT"] = _store.Root;
        if (standby)
            start.Environment["HOTELDRUID_STANDBY"] = "true";
        if (forceSmokeFailure && !standby)
            start.Environment["HOTELDRUID_SMOKE_FAIL"] = "true";
        if (!string.IsNullOrWhiteSpace(document.CertificateThumbprint))
            start.Environment["ASPNETCORE_Kestrel__Certificates__Default__Thumbprint"] = document.CertificateThumbprint;
        if (!string.IsNullOrWhiteSpace(document.CertificatePath))
        {
            start.Environment["HOTELDRUID_CERT_PATH"] = document.CertificatePath;
            start.Environment["ASPNETCORE_Kestrel__Certificates__Default__Path"] = document.CertificatePath;
            var pem = document.CertificatePath.EndsWith(".crt", StringComparison.OrdinalIgnoreCase)
                || document.CertificatePath.EndsWith(".pem", StringComparison.OrdinalIgnoreCase)
                || document.CertificatePath.EndsWith(".cer", StringComparison.OrdinalIgnoreCase);
            if (pem && !string.IsNullOrWhiteSpace(document.CertificateKeyPath))
            {
                start.Environment["HOTELDRUID_CERT_KEY_PATH"] = document.CertificateKeyPath;
                start.Environment["ASPNETCORE_Kestrel__Certificates__Default__KeyPath"] = document.CertificateKeyPath;
            }
            if (!string.IsNullOrWhiteSpace(document.CertificatePassword))
            {
                start.Environment["HOTELDRUID_CERT_PASSWORD"] = document.CertificatePassword;
                start.Environment["ASPNETCORE_Kestrel__Certificates__Default__Password"] = document.CertificatePassword;
            }
        }

        Directory.CreateDirectory(house.DataFolder);
        var process = Process.Start(start) ?? throw new InvalidOperationException("The house process did not start.");
        return process;
    }

    public void StopPid(int? pid)
    {
        if (pid is null or <= 0)
            return;
        try
        {
            var process = Process.GetProcessById(pid.Value);
            process.Kill(entireProcessTree: false);
            process.WaitForExit(15000);
        }
        catch (ArgumentException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private static void StopListeners(int port)
    {
        if (port <= 0)
            return;
        foreach (var pid in ListenerPids(port))
        {
            if (pid == Environment.ProcessId)
                continue;
            try
            {
                var process = Process.GetProcessById(pid);
                process.Kill(entireProcessTree: false);
                process.WaitForExit(15000);
            }
            catch (ArgumentException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }
    }

    public bool ProcessIsRunning(ManagerHouse house)
    {
        if (PidAlive(house.PublicPid))
            return true;
        return ListenerPids(house.HttpPort).Count > 0 || ListenerPids(house.HttpsPort).Count > 0;
    }

    public async Task<bool> AnswersAsync(int port, bool https, CancellationToken cancellationToken)
    {
        var scheme = https ? "https" : "http";
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
        try
        {
            using var response = await client.GetAsync($"{scheme}://127.0.0.1:{port}/health", cancellationToken);
            return true;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    public static List<int> ParseNetstatListeners(string output, int port)
    {
        var pids = new List<int>();
        foreach (var raw in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5)
                continue;
            if (!parts[0].StartsWith("TCP", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!parts.Any(part => part.Equals("LISTENING", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!LocalPortMatches(parts[1], port))
                continue;
            if (int.TryParse(parts[^1], out var pid) && pid > 0)
                pids.Add(pid);
        }
        return pids.Distinct().ToList();
    }

    private static bool LocalPortMatches(string localAddress, int port)
    {
        var colon = localAddress.LastIndexOf(':');
        if (colon < 0)
            return false;
        return int.TryParse(localAddress[(colon + 1)..], out var found) && found == port;
    }

    private static bool PidAlive(int? pid)
    {
        if (pid is null or <= 0)
            return false;
        try
        {
            var process = Process.GetProcessById(pid.Value);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static List<int> ListenerPids(int port)
    {
        var pids = new List<int>();
        if (port <= 0)
            return pids;
        try
        {
            if (OperatingSystem.IsLinux())
            {
                foreach (var line in File.ReadAllLines("/proc/net/tcp").Concat(File.Exists("/proc/net/tcp6") ? File.ReadAllLines("/proc/net/tcp6") : []))
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 10 || parts[3] != "0A")
                        continue;
                    var local = parts[1];
                    var colon = local.LastIndexOf(':');
                    if (colon < 0)
                        continue;
                    var foundPort = Convert.ToInt32(local[(colon + 1)..], 16);
                    if (foundPort != port)
                        continue;
                    var inode = parts[9];
                    foreach (var dir in Directory.GetDirectories("/proc"))
                    {
                        var name = Path.GetFileName(dir);
                        if (!int.TryParse(name, out var pid))
                            continue;
                        var fdDir = Path.Combine(dir, "fd");
                        if (!Directory.Exists(fdDir))
                            continue;
                        try
                        {
                            foreach (var fd in Directory.GetFiles(fdDir))
                            {
                                var target = File.ResolveLinkTarget(fd, returnFinalTarget: false)?.Name ?? "";
                                if (target.Contains("socket:[" + inode + "]", StringComparison.Ordinal))
                                    pids.Add(pid);
                            }
                        }
                        catch (IOException)
                        {
                        }
                        catch (UnauthorizedAccessException)
                        {
                        }
                    }
                }
            }
            else if (OperatingSystem.IsWindows())
            {
                pids.AddRange(WindowsListenerPids(port));
            }
        }
        catch (IOException)
        {
        }

        return pids.Distinct().ToList();
    }

    private static List<int> WindowsListenerPids(int port)
    {
        try
        {
            var start = new ProcessStartInfo
            {
                FileName = "netstat",
                Arguments = "-ano",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var process = Process.Start(start);
            if (process is null)
                return [];
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit(10000);
            return ParseNetstatListeners(output, port);
        }
        catch (Exception)
        {
            return [];
        }
    }

    public void StopHouse(ManagerHouse house)
    {
        StopPid(house.PublicPid);
        StopPid(house.SidePid);
        StopListeners(house.HttpPort);
        StopListeners(house.HttpsPort);
        house.PublicPid = null;
        house.SidePid = null;
    }

    public async Task<ManagerSmoke> SmokeAsync(ManagerHouse house, int port, string expectedLabel, bool https, CancellationToken cancellationToken)
    {
        var scheme = https ? "https" : "http";
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        var healthUrl = $"{scheme}://127.0.0.1:{port}/health";
        var statusUrl = $"{scheme}://127.0.0.1:{port}/api/status";
        Exception? last = null;
        for (var attempt = 0; attempt < 20; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var health = await client.GetAsync(healthUrl, cancellationToken);
                if (!health.IsSuccessStatusCode)
                {
                    last = new InvalidOperationException($"/health returned {(int)health.StatusCode}");
                    await Task.Delay(500, cancellationToken);
                    continue;
                }

                var status = await client.GetFromJsonAsync<StatusResponse>(statusUrl, cancellationToken);
                var build = status?.BuildNumber ?? "";
                if (!string.IsNullOrWhiteSpace(expectedLabel)
                    && !build.Contains(expectedLabel, StringComparison.OrdinalIgnoreCase)
                    && !expectedLabel.Contains(build, StringComparison.OrdinalIgnoreCase)
                    && !build.EndsWith(expectedLabel, StringComparison.OrdinalIgnoreCase))
                {
                    // Accept either 4.10.9.412 or a label that contains the build number.
                    var expectedBuild = expectedLabel.Split('.').Last();
                    if (!build.EndsWith("." + expectedBuild, StringComparison.Ordinal) && build != expectedLabel)
                    {
                        return Fail($"/api/status reported {build}, expected {expectedLabel}");
                    }
                }

                return new ManagerSmoke
                {
                    Passed = true,
                    Detail = $"health ok, build {build}",
                    AtUtc = DateTime.UtcNow.ToString("o")
                };
            }
            catch (Exception ex)
            {
                last = ex;
                await Task.Delay(500, cancellationToken);
            }
        }

        return Fail(last?.Message ?? "The house did not answer.");
    }

    public async Task ActivateAsync(int port, bool https, CancellationToken cancellationToken)
    {
        var scheme = https ? "https" : "http";
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
        };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        using var response = await client.PostAsync($"{scheme}://127.0.0.1:{port}/api/system/activate", null, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    public void CopyData(ManagerHouse house, string label)
    {
        var dest = Path.Combine(_store.Root, "backups", house.Name, label);
        if (Directory.Exists(dest))
            Directory.Delete(dest, recursive: true);
        CopyDirectory(house.DataFolder, dest);
    }

    public void RestoreData(ManagerHouse house, string label)
    {
        var source = Path.Combine(_store.Root, "backups", house.Name, label);
        if (!Directory.Exists(source))
            return;
        if (Directory.Exists(house.DataFolder))
            Directory.Delete(house.DataFolder, recursive: true);
        CopyDirectory(source, house.DataFolder);
    }

    private static ManagerSmoke Fail(string detail) => new()
    {
        Passed = false,
        Detail = detail,
        AtUtc = DateTime.UtcNow.ToString("o")
    };

    private static (string FileName, string Arguments) FindExecutable(string dir)
    {
        var windows = Path.Combine(dir, "HotelDruid.Api.exe");
        if (File.Exists(windows))
            return (windows, "");
        var linux = Path.Combine(dir, "HotelDruid.Api");
        if (File.Exists(linux))
            return (linux, "");
        var dll = Path.Combine(dir, "HotelDruid.Api.dll");
        if (File.Exists(dll))
            return ("dotnet", $"\"{dll}\"");
        throw new FileNotFoundException("HotelDruid.Api was not found in " + dir);
    }

    private static void MakeExecutable(string dir)
    {
        if (OperatingSystem.IsWindows())
            return;
        foreach (var name in new[] { "HotelDruid.Api", "HotelDruid.Manager" })
        {
            var path = Path.Combine(dir, name);
            if (File.Exists(path))
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(directory.Replace(source, destination));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, file.Replace(source, destination), overwrite: true);
    }
}
