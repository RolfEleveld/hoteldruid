using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Playwright;

namespace HotelDruid.Playwright.Tests;

[CollectionDefinition("desk")]
public sealed class DeskCollection : ICollectionFixture<DeskFixture>;

/// <summary>
/// Publishes the Blazor desk once, then starts it on a free port with a
/// temporary file-based data folder. Storage stays one JSON file per record.
/// </summary>
public sealed class DeskFixture : IAsyncLifetime
{
    private Process? _process;
    private readonly StringBuilder _log = new();

    public string RepoRoot { get; private set; } = "";
    public string BaseUrl { get; private set; } = "";
    public string DataRoot { get; private set; } = "";
    public string ArtifactRoot { get; private set; } = "";
    public HttpClient Http { get; private set; } = null!;
    public IPlaywright Playwright { get; private set; } = null!;
    public IBrowser Browser { get; private set; } = null!;
    public DeskApi Api { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        RepoRoot = FindRepoRoot();
        ArtifactRoot = Path.Combine(RepoRoot, "artifacts", "playwright");
        Directory.CreateDirectory(ArtifactRoot);

        var deskRoot = Path.Combine(RepoRoot, "artifacts", "playwright-desk");
        await PublishDeskAsync(deskRoot);

        DataRoot = Path.Combine(Path.GetTempPath(), "hoteldruid-playwright-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(DataRoot);

        await StartDeskOnFreePortAsync(Path.Combine(deskRoot, "api", "HotelDruid.Api.dll"), DataRoot);

        Http = new HttpClient { BaseAddress = new Uri(BaseUrl), Timeout = TimeSpan.FromSeconds(30) };
        Api = new DeskApi(Http);

        await EnsureChromiumAsync();
        Playwright = await Microsoft.Playwright.Playwright.CreateAsync();
        Browser = await Playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
    }

    public async Task DisposeAsync()
    {
        if (Browser is not null)
            await Browser.DisposeAsync();
        Playwright?.Dispose();
        Http?.Dispose();
        StopDesk();
        TryDelete(DataRoot);
    }

    private async Task PublishDeskAsync(string deskRoot)
    {
        var clientOut = Path.Combine(deskRoot, "client");
        var apiOut = Path.Combine(deskRoot, "api");
        DeleteDirectory(deskRoot);
        Directory.CreateDirectory(clientOut);
        Directory.CreateDirectory(apiOut);

        await RunAsync("dotnet", $"publish \"{Path.Combine(RepoRoot, "src", "HotelDruid.Client", "HotelDruid.Client.csproj")}\" -c Release -o \"{clientOut}\" --nologo --disable-build-servers -nodeReuse:false -p:UseSharedCompilation=false", RepoRoot);
        await RunAsync("dotnet", $"publish \"{Path.Combine(RepoRoot, "src", "HotelDruid.Api", "HotelDruid.Api.csproj")}\" -c Release -o \"{apiOut}\" --nologo --disable-build-servers -nodeReuse:false -p:UseSharedCompilation=false", RepoRoot);
        await RunAsync("dotnet", "build-server shutdown", RepoRoot);

        var python = FindPython();
        var linker = Path.Combine(RepoRoot, "deploy", "build", "docker", "link-assets.py");
        await RunAsync(python, $"\"{linker}\" \"{clientOut}\"", RepoRoot);

        var wwwroot = Path.Combine(apiOut, "wwwroot");
        DeleteDirectory(wwwroot);
        CopyDirectory(Path.Combine(clientOut, "wwwroot"), wwwroot);

        if (!File.Exists(Path.Combine(wwwroot, "index.html")))
            throw new InvalidOperationException("The published desk is missing index.html.");
        if (!File.Exists(Path.Combine(wwwroot, "_framework", "dotnet.js")))
            throw new InvalidOperationException("The published desk is missing _framework/dotnet.js.");
    }

    private async Task StartDeskOnFreePortAsync(string dll, string dataRoot)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var port = FreePort();
            BaseUrl = $"http://127.0.0.1:{port}";
            try
            {
                StartDesk(dll, dataRoot, BaseUrl);
                await WaitForDeskAsync();
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                var exited = _process is { HasExited: true };
                StopDesk();
                if (!exited)
                    throw;
            }
        }

        throw new InvalidOperationException("The desk did not start on a free loopback port.", last);
    }

    private void StartDesk(string dll, string dataRoot, string url)
    {
        if (!File.Exists(dll))
            throw new InvalidOperationException("The published API is missing HotelDruid.Api.dll.");

        var start = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"exec \"{dll}\"",
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["HOTELDRUID_DATAROOT"] = dataRoot;
        start.Environment["ASPNETCORE_URLS"] = url;
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["Logging__LogLevel__Default"] = "Warning";
        start.Environment["Logging__LogLevel__Microsoft.AspNetCore"] = "Warning";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";

        _process = new Process { StartInfo = start, EnableRaisingEvents = true };
        _process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (_log) _log.AppendLine(e.Data); };
        _process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (_log) _log.AppendLine(e.Data); };
        if (!_process.Start())
            throw new InvalidOperationException("The desk process did not start.");
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
    }

    private async Task WaitForDeskAsync()
    {
        using var probe = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var deadline = DateTime.UtcNow.AddMinutes(3);
        Exception? last = null;
        while (DateTime.UtcNow < deadline)
        {
            if (_process is { HasExited: true })
                throw new InvalidOperationException("The desk exited before it answered.\n" + SnapshotLog());
            try
            {
                var response = await probe.GetAsync(BaseUrl.TrimEnd('/') + "/api/status");
                if (response.StatusCode == HttpStatusCode.OK)
                    return;
            }
            catch (Exception ex)
            {
                last = ex;
            }

            await Task.Delay(250);
        }

        throw new TimeoutException("The desk did not answer /api/status.\n" + last + "\n" + SnapshotLog());
    }

    private void StopDesk()
    {
        if (_process is null)
            return;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(10_000);
            }

            try
            {
                _process.CancelOutputRead();
                _process.CancelErrorRead();
            }
            catch (InvalidOperationException)
            {
            }
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            _process.Dispose();
            _process = null;
        }
    }

    private static async Task EnsureChromiumAsync()
    {
        try
        {
            using var playwright = await Microsoft.Playwright.Playwright.CreateAsync();
            await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        }
        catch (PlaywrightException)
        {
            var exit = Microsoft.Playwright.Program.Main(["install", "chromium"]);
            if (exit != 0)
                throw new InvalidOperationException("Playwright could not install Chromium. Exit code " + exit + ". On Linux, run playwright.ps1 install --with-deps chromium.");
        }
    }

    private static async Task RunAsync(string fileName, string arguments, string workingDirectory)
    {
        var logPath = Path.Combine(Path.GetTempPath(), "hoteldruid-playwright-cmd-" + Guid.NewGuid().ToString("N") + ".log");
        var start = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        start.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";

        using var process = Process.Start(start) ?? throw new InvalidOperationException(fileName + " did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await ReadCompletedAsync(stdout) + await ReadCompletedAsync(stderr);
        await File.WriteAllTextAsync(logPath, output);
        try { File.Delete(logPath); } catch (IOException) { }

        if (process.ExitCode != 0)
            throw new InvalidOperationException($"{fileName} {arguments} exited with {process.ExitCode}.\n{output}");
    }

    private static async Task<string> ReadCompletedAsync(Task<string> read)
    {
        var finished = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(15)));
        return finished == read ? await read : "";
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "HotelDruid.slnx")))
                return directory.FullName;
            directory = directory.Parent;
        }

        throw new InvalidOperationException("HotelDruid.slnx was not found above the test output folder.");
    }

    private static string FindPython()
    {
        var names = OperatingSystem.IsWindows()
            ? new[] { "python", "python3" }
            : new[] { "python3", "python" };
        foreach (var name in names)
        {
            try
            {
                var start = new ProcessStartInfo
                {
                    FileName = name,
                    Arguments = "--version",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using var process = Process.Start(start);
                if (process is null)
                    continue;
                if (!process.WaitForExit(5_000))
                {
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    continue;
                }

                if (process.ExitCode == 0)
                    return name;
            }
            catch (Exception)
            {
            }
        }

        throw new InvalidOperationException("Python is required to link the Blazor file names.");
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Server.ExclusiveAddressUse = false;
        }
        catch (SocketException)
        {
        }

        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest, overwrite: true);
        }
    }

    private static void TryDelete(string path) => DeleteDirectory(path, throwOnFailure: false);

    private static void DeleteDirectory(string path, bool throwOnFailure = true)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return;

        Exception? last = null;
        for (var attempt = 0; attempt < 8; attempt++)
        {
            try
            {
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                last = ex;
                Thread.Sleep(250);
            }
        }

        if (throwOnFailure)
            throw new IOException("Could not delete " + path + ".", last);
    }

    private string SnapshotLog()
    {
        lock (_log) return _log.ToString();
    }
}
