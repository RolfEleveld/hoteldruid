namespace HotelDruid.Api.Services;

public static class ManagerPaths
{
    public const int DefaultLoopbackPort = 18741;

    public static string? FindRoot()
    {
        var fromEnv = Environment.GetEnvironmentVariable("HOTELDRUID_MANAGER_ROOT");
        if (!string.IsNullOrWhiteSpace(fromEnv) && Directory.Exists(fromEnv))
            return fromEnv;

        if (OperatingSystem.IsWindows())
        {
            var windows = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HotelDruid");
            if (File.Exists(Path.Combine(windows, "manager", "manager.json")))
                return windows;
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            foreach (var candidate in new[] { "/var/lib/hoteldruid", "/opt/hoteldruid", Path.Combine(home, ".hoteldruid", "var"), Path.Combine(home, ".hoteldruid") })
            {
                if (File.Exists(Path.Combine(candidate, "manager", "manager.json")))
                    return candidate;
            }
        }

        return null;
    }

    public static string ManagerJson(string root) => Path.Combine(root, "manager", "manager.json");
}
