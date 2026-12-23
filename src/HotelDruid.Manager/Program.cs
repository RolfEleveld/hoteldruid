using HotelDruid.Manager;

var root = ReadOption(args, "--root")
    ?? Environment.GetEnvironmentVariable("HOTELDRUID_MANAGER_ROOT")
    ?? DefaultRoot();
var pendingPath = Path.Combine(root, "manager", "pending-command.txt");
string? pending = null;
if (File.Exists(pendingPath))
{
    pending = File.ReadAllText(pendingPath).Trim();
    File.Delete(pendingPath);
}

var command = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal) && a != root) ?? "tick";
var house = args.SkipWhile(a => a != command).Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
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
        default:
            Console.Error.WriteLine("Usage: HotelDruid.Manager [tick|check|switch|retest|retry|rollback-all|confirm-mixed|recover|status] [--root path]");
            return 1;
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

return 0;

static string DefaultRoot()
{
    if (OperatingSystem.IsWindows())
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HotelDruid");
    if (Directory.Exists("/var/lib/hoteldruid") || Directory.Exists("/opt/hoteldruid"))
        return Directory.Exists("/var/lib/hoteldruid") ? "/var/lib/hoteldruid" : "/opt/hoteldruid";
    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".hoteldruid");
}

static string? ReadOption(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (args[i] == name)
            return args[i + 1];
    }
    return null;
}
