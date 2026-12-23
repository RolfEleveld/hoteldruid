using System.Diagnostics;
using System.Net.Http.Json;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Api.Services;

public static class UpdateEndpoints
{
    public static void Map(WebApplication app)
    {
        app.MapGet("/api/system/update", (HttpContext context) =>
        {
            if (!IsAdministrator(context))
                return Results.Json(new { error = "access-denied" }, statusCode: StatusCodes.Status403Forbidden);

            var root = ManagerPaths.FindRoot();
            if (root is null)
                return Results.Ok(new { installed = false });

            var document = ManagerStateFile.Load(root);
            return Results.Ok(new { installed = true, root, document });
        });

        app.MapPut("/api/system/update/settings", async (HttpContext context, UpdateSettingsRequest request) =>
        {
            if (!IsAdministrator(context))
                return Results.Json(new { error = "access-denied" }, statusCode: StatusCodes.Status403Forbidden);

            var root = ManagerPaths.FindRoot();
            if (root is null)
                return Results.NotFound(new { error = "manager-missing" });

            var document = ManagerStateFile.Load(root);
            if (!string.IsNullOrWhiteSpace(request.HouseMode))
            {
                var mode = request.HouseMode.Trim().ToLowerInvariant();
                if (mode is not ("independent" or "resort"))
                    return Results.BadRequest(new { error = "house-mode" });
                document.HouseMode = mode;
            }

            if (request.AutoUpdate is not null)
                document.AutoUpdate = request.AutoUpdate.Value;

            if (!string.IsNullOrWhiteSpace(request.CheckKind))
            {
                var kind = request.CheckKind.Trim().ToLowerInvariant();
                if (kind is not ("daily" or "interval"))
                    return Results.BadRequest(new { error = "check-kind" });
                document.CheckKind = kind;
            }

            if (!string.IsNullOrWhiteSpace(request.CheckAt))
                document.CheckAt = request.CheckAt.Trim();

            if (request.CheckIntervalHours is not null)
            {
                if (request.CheckIntervalHours < 1)
                    return Results.BadRequest(new { error = "interval", message = "The check interval is at least one hour." });
                document.CheckIntervalHours = request.CheckIntervalHours.Value;
            }

            if (request.ScheduledSwitchUtc is not null)
            {
                foreach (var house in document.Houses)
                {
                    if (string.IsNullOrWhiteSpace(request.House) || string.Equals(house.Name, request.House, StringComparison.OrdinalIgnoreCase))
                    {
                        house.ScheduledSwitchUtc = string.IsNullOrWhiteSpace(request.ScheduledSwitchUtc) ? null : request.ScheduledSwitchUtc;
                        if (house.ScheduledSwitchUtc is not null && house.State is "staged" or "idle")
                            house.State = "scheduled";
                    }
                }
            }

            document.LastChangedBy = ActorName(context);
            document.LastChangedUtc = DateTime.UtcNow.ToString("o");
            ManagerStateFile.Save(root, document);
            return Results.Ok(document);
        });

        app.MapPost("/api/system/update/houses", async (HttpContext context, AddHouseRequest request) =>
        {
            if (!IsAdministrator(context))
                return Results.Json(new { error = "access-denied" }, statusCode: StatusCodes.Status403Forbidden);

            var root = ManagerPaths.FindRoot();
            if (root is null)
                return Results.NotFound(new { error = "manager-missing" });
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.DataFolder) || request.HttpPort <= 0)
                return Results.BadRequest(new { error = "house" });

            var document = ManagerStateFile.Load(root);
            if (document.Houses.Any(house => string.Equals(house.Name, request.Name, StringComparison.OrdinalIgnoreCase)))
                return Results.Conflict(new { error = "exists" });

            var installedLabel = request.InstalledLabel;
            var installedBuild = ParseBuild(installedLabel);
            if (installedBuild <= 0)
            {
                installedLabel = await ProbeBuildAsync(request.HttpPort, request.HttpsPort, context.RequestAborted) ?? installedLabel;
                installedBuild = ParseBuild(installedLabel);
            }
            if (installedBuild <= 0)
            {
                installedLabel = ReadHouseVersion(request.DataFolder) ?? installedLabel;
                installedBuild = ParseBuild(installedLabel);
            }

            document.Houses.Add(new ManagerHouse
            {
                Name = request.Name.Trim(),
                HttpPort = request.HttpPort,
                HttpsPort = request.HttpsPort,
                DataFolder = request.DataFolder.Trim(),
                InstalledLabel = installedLabel,
                InstalledBuild = installedBuild,
                State = "idle"
            });
            document.LastChangedBy = ActorName(context);
            document.LastChangedUtc = DateTime.UtcNow.ToString("o");
            ManagerStateFile.Save(root, document);
            StartManager(root, "start-house " + request.Name.Trim());
            return Results.Ok(document);
        });

        app.MapPost("/api/system/update/action", (HttpContext context, UpdateActionRequest request) =>
        {
            if (!IsAdministrator(context))
                return Results.Json(new { error = "access-denied" }, statusCode: StatusCodes.Status403Forbidden);

            var root = ManagerPaths.FindRoot();
            if (root is null)
                return Results.NotFound(new { error = "manager-missing" });

            var action = (request.Action ?? "").Trim().ToLowerInvariant();
            if (action is not ("check" or "switch" or "retest" or "retry" or "rollback-all" or "confirm-mixed"))
                return Results.BadRequest(new { error = "action" });

            var document = ManagerStateFile.Load(root);
            document.LastChangedBy = ActorName(context);
            document.LastChangedUtc = DateTime.UtcNow.ToString("o");
            ManagerStateFile.Save(root, document);

            var extra = action;
            if (!string.IsNullOrWhiteSpace(request.House))
                extra += " " + request.House.Trim();
            StartManager(root, extra);
            return Results.Ok(new { started = true, action });
        });

        app.MapPost("/api/system/update/trigger", (HttpContext context) =>
        {
            if (!CertificateBinding.IsLoopback(context))
                return Results.Json(new { error = "local-only" }, statusCode: StatusCodes.Status403Forbidden);

            var root = ManagerPaths.FindRoot();
            if (root is null)
                return Results.NotFound(new { error = "manager-missing" });

            StartManager(root, "check");
            return Results.Ok(new { started = true });
        });

        app.MapPost("/api/system/activate", async (HttpContext context, StandbyState standby, CachePreloader preloader, DocumentTemplateSeeder seeder) =>
        {
            if (!CertificateBinding.IsLoopback(context))
                return Results.Json(new { error = "local-only" }, statusCode: StatusCodes.Status403Forbidden);

            if (!standby.IsStandby)
                return Results.Ok(new { activated = false, standby = false });

            await preloader.ReloadAsync(context.RequestAborted);
            standby.TryActivate();
            await seeder.StartAsync(context.RequestAborted);
            return Results.Ok(new { activated = true, standby = false, preload = preloader.LastSucceeded, preloadError = preloader.LastError });
        });
    }

    private static bool IsAdministrator(HttpContext context)
    {
        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        if (!DeskAccessGate.Enforced(configuration))
            return true;
        if (context.Items.TryGetValue(DeskAccessMiddleware.RolesItem, out var roles) && roles is IEnumerable<string> list)
            return list.Contains(DeskAccess.Administrator, StringComparer.OrdinalIgnoreCase);
        return false;
    }

    private static string ActorName(HttpContext context)
        => RequestActor.KnownName(context) ?? "admin";

    private static int ParseBuild(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
            return 0;
        var last = label.Split('.').Last();
        return int.TryParse(last, out var build) ? build : 0;
    }

    private static string? ReadHouseVersion(string? dataFolder)
    {
        if (string.IsNullOrWhiteSpace(dataFolder))
            return null;

        foreach (var directory in new[] { dataFolder, Path.GetDirectoryName(dataFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) })
        {
            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                continue;

            var versionFile = Path.Combine(directory, "version.json");
            if (File.Exists(versionFile))
            {
                try
                {
                    using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(versionFile));
                    if (document.RootElement.TryGetProperty("label", out var label) && !string.IsNullOrWhiteSpace(label.GetString()))
                        return label.GetString();
                }
                catch (Exception)
                {
                }
            }

            foreach (var name in new[] { "HotelDruid.Api.dll", "HotelDruid.Api.exe", "HotelDruid.Api" })
            {
                var path = Path.Combine(directory, name);
                if (!File.Exists(path))
                    continue;
                var info = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                var product = info.ProductVersion?.Split('+')[0];
                if (!string.IsNullOrWhiteSpace(product) && ParseBuild(product) > 0)
                    return product;
            }
        }

        return null;
    }

    private static async Task<string?> ProbeBuildAsync(int httpPort, int httpsPort, CancellationToken cancellationToken)
    {
        var urls = new List<string>();
        if (httpsPort > 0)
            urls.Add($"https://127.0.0.1:{httpsPort}/api/status");
        if (httpPort > 0)
            urls.Add($"http://127.0.0.1:{httpPort}/api/status");

        foreach (var url in urls)
        {
            try
            {
                var handler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(2) };
                var status = await client.GetFromJsonAsync<StatusProbe>(url, cancellationToken);
                if (!string.IsNullOrWhiteSpace(status?.BuildNumber))
                    return status.BuildNumber;
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
            }
        }

        return null;
    }

    private sealed class StatusProbe
    {
        public string? BuildNumber { get; set; }
    }

    internal static void StartManager(string root, string arguments)
    {
        var exe = Environment.GetEnvironmentVariable("HOTELDRUID_MANAGER_EXE");
        if (string.IsNullOrWhiteSpace(exe))
        {
            var windows = Path.Combine(root, "manager", "HotelDruid.Manager.exe");
            var linux = Path.Combine(root, "manager", "HotelDruid.Manager");
            exe = File.Exists(windows) ? windows : linux;
        }

        var pendingDir = Path.Combine(root, "manager", "pending");
        Directory.CreateDirectory(pendingDir);
        var pending = Path.Combine(pendingDir, DateTime.UtcNow.Ticks.ToString("D20") + "-" + Guid.NewGuid().ToString("N") + ".cmd");
        File.WriteAllText(pending, arguments);

        if (OperatingSystem.IsWindows())
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = "/Run /TN \"HotelDruid Manager\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                return;
            }
            catch
            {
                // Fall through to the Manager program when the task is not registered.
            }
        }

        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            return;

        var start = new ProcessStartInfo
        {
            FileName = exe,
            Arguments = "--root \"" + root + "\" " + arguments,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        if (!OperatingSystem.IsWindows() && File.Exists("/usr/bin/setsid"))
        {
            start.FileName = "/usr/bin/setsid";
            start.Arguments = "\"" + exe + "\" --root \"" + root + "\" " + arguments;
        }
        start.Environment["HOTELDRUID_MANAGER_ROOT"] = root;
        Process.Start(start);
    }

    public sealed class UpdateSettingsRequest
    {
        public string? HouseMode { get; set; }
        public bool? AutoUpdate { get; set; }
        public string? CheckKind { get; set; }
        public string? CheckAt { get; set; }
        public int? CheckIntervalHours { get; set; }
        public string? House { get; set; }
        public string? ScheduledSwitchUtc { get; set; }
    }

    public sealed class AddHouseRequest
    {
        public string? Name { get; set; }
        public int HttpPort { get; set; }
        public int HttpsPort { get; set; }
        public string? DataFolder { get; set; }
        public string? InstalledLabel { get; set; }
    }

    public sealed class UpdateActionRequest
    {
        public string? Action { get; set; }
        public string? House { get; set; }
    }
}
