using HotelDruid.Manager;

var root = CliArgs.Option(args, "--root")
    ?? Environment.GetEnvironmentVariable("HOTELDRUID_MANAGER_ROOT")
    ?? DefaultRoot();
string? pending = ClaimPendingCommand(root);

var parsed = CliArgs.Parse(args);
var command = parsed.Command;
var house = parsed.House;
if (!string.IsNullOrWhiteSpace(pending))
{
    var parts = pending.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
    command = parts[0];
    house = parts.Length > 1 ? parts[1] : house;
}

var store = new ManagerStore(root);
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
http.DefaultRequestHeaders.UserAgent.ParseAdd("HotelDruid.Manager");
var runtime = new HouseRuntime(store, http);
var engine = new Engine(store, runtime, http);
var cancellation = CancellationToken.None;

try
{
    switch (command)
    {
        case "tick":
            await engine.TickAsync(cancellation);
            break;
        case "check":
            await engine.CheckAsync(stageOnly: false, cancellation);
            break;
        case "switch":
            await engine.SwitchAsync(house, cancellation);
            break;
        case "retest":
            await engine.RetestAsync(house, cancellation);
            break;
        case "retry":
            await engine.RetryAsync(house, cancellation);
            break;
        case "rollback-all":
            await engine.RollbackAllAsync(cancellation);
            break;
        case "confirm-mixed":
            engine.ConfirmMixed();
            break;
        case "recover":
            await engine.RecoverAsync(cancellation);
            break;
        case "start-house":
            if (!string.IsNullOrWhiteSpace(house))
                await engine.StartHouseAsync(house, cancellation);
            break;
        case "status":
            Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(store.Load(), ManagerStore.Json));
            break;
        case "dunning-run":
        {
            var url = CliArgs.Option(args, "--url") ?? Environment.GetEnvironmentVariable("HOTELDRUID_URL") ?? "";
            var token = CliArgs.Option(args, "--token") ?? Environment.GetEnvironmentVariable("HOTELDRUID_PAT") ?? "";
            var propertyId = CliArgs.Option(args, "--property");
            var output = await DunningCli.RunAsync(http, url, token, propertyId, cancellation);
            Console.WriteLine(output);
            break;
        }
        case "data-maintenance":
        {
            var url = CliArgs.Option(args, "--url") ?? Environment.GetEnvironmentVariable("HOTELDRUID_URL") ?? "";
            var token = CliArgs.Option(args, "--token") ?? Environment.GetEnvironmentVariable("HOTELDRUID_PAT") ?? "";
            var dryRun = CliArgs.HasFlag(args, "--dry-run");
            var batchRaw = CliArgs.Option(args, "--batch-size");
            int? batchSize = int.TryParse(batchRaw, out var parsedBatch) ? parsedBatch : null;
            var resumeToken = CliArgs.Option(args, "--resume-token");
            var includeRetention = !CliArgs.HasFlag(args, "--no-retention");
            var includeIndexes = !CliArgs.HasFlag(args, "--no-indexes");
            var output = await DataMaintenanceCli.RunAsync(
                http, url, token, dryRun, batchSize, resumeToken, includeRetention, includeIndexes, cancellation);
            Console.WriteLine(output);
            break;
        }
        case "compliance-run":
        {
            var url = CliArgs.Option(args, "--url") ?? Environment.GetEnvironmentVariable("HOTELDRUID_URL") ?? "";
            var token = CliArgs.Option(args, "--token") ?? Environment.GetEnvironmentVariable("HOTELDRUID_PAT") ?? "";
            var country = CliArgs.Option(args, "--country") ?? "IT";
            var asOf = CliArgs.Option(args, "--as-of");
            var output = await ComplianceRunCli.RunAsync(http, url, token, country, asOf, cancellation);
            Console.WriteLine(output);
            break;
        }
        case "compliance-rt-close":
        {
            var url = CliArgs.Option(args, "--url") ?? Environment.GetEnvironmentVariable("HOTELDRUID_URL") ?? "";
            var token = CliArgs.Option(args, "--token") ?? Environment.GetEnvironmentVariable("HOTELDRUID_PAT") ?? "";
            var date = CliArgs.Option(args, "--date") ?? CliArgs.Option(args, "--as-of");
            var output = await ComplianceRunCli.RunRtZReportAsync(http, url, token, date, cancellation);
            Console.WriteLine(output);
            break;
        }
        case "events-retry":
        {
            var url = CliArgs.Option(args, "--url") ?? Environment.GetEnvironmentVariable("HOTELDRUID_URL") ?? "";
            var token = CliArgs.Option(args, "--token") ?? Environment.GetEnvironmentVariable("HOTELDRUID_PAT") ?? "";
            var subscriptionId = CliArgs.Option(args, "--subscription");
            var deliveryId = CliArgs.Option(args, "--delivery");
            var limitRaw = CliArgs.Option(args, "--limit");
            int? limit = int.TryParse(limitRaw, out var parsedLimit) ? parsedLimit : null;
            var dryRun = CliArgs.HasFlag(args, "--dry-run");
            var output = await EventsRetryCli.RunAsync(
                http, url, token, subscriptionId, deliveryId, limit, dryRun, cancellation);
            Console.WriteLine(output);
            break;
        }
        default:
            Console.Error.WriteLine("Usage: HotelDruid.Manager [tick|check|switch|retest|retry|rollback-all|confirm-mixed|recover|status|dunning-run|data-maintenance] [--root path] [--url url --token pat --property id]");
            return 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

return 0;

static string? ClaimPendingCommand(string root)
{
    var pendingDir = Path.Combine(root, "manager", "pending");
    if (Directory.Exists(pendingDir))
    {
        foreach (var file in Directory.GetFiles(pendingDir, "*.cmd").OrderBy(path => path, StringComparer.Ordinal))
        {
            var claimed = file + ".claimed";
            try
            {
                File.Move(file, claimed);
            }
            catch (IOException)
            {
                continue;
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }

            try
            {
                return File.ReadAllText(claimed).Trim();
            }
            finally
            {
                try { File.Delete(claimed); } catch (IOException) { }
            }
        }
    }

    var legacy = Path.Combine(root, "manager", "pending-command.txt");
    var legacyClaimed = legacy + ".claimed";
    try
    {
        if (!File.Exists(legacy))
            return null;
        File.Move(legacy, legacyClaimed);
        return File.ReadAllText(legacyClaimed).Trim();
    }
    catch (IOException)
    {
        return null;
    }
    catch (UnauthorizedAccessException)
    {
        return null;
    }
    finally
    {
        try { if (File.Exists(legacyClaimed)) File.Delete(legacyClaimed); } catch (IOException) { }
    }
}

static string DefaultRoot()
{
    if (OperatingSystem.IsWindows())
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HotelDruid");
    if (Directory.Exists("/var/lib/hoteldruid") || Directory.Exists("/opt/hoteldruid"))
        return Directory.Exists("/var/lib/hoteldruid") ? "/var/lib/hoteldruid" : "/opt/hoteldruid";
    var userVar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".hoteldruid", "var");
    if (Directory.Exists(userVar))
        return userVar;
    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".hoteldruid");
}
