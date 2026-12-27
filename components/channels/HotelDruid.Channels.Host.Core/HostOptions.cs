using Microsoft.Extensions.Configuration;

namespace HotelDruid.Channels.Host;

public sealed class HostOptions
{
    public string DataRoot { get; set; } = "";
    public string AdminToken { get; set; } = "";
    public int PendingHours { get; set; } = 48;
    public int PendingSeconds { get; set; }
    public int CacheHours { get; set; } = 168;
    public int WebFormLimitPerMinute { get; set; } = 20;
    public int OnlineWaitSeconds { get; set; } = 25;
    public string AllowedWidgetOrigins { get; set; } = "";
    public string BookingUsername { get; set; } = "";
    public string BookingPassword { get; set; } = "";
    public int BookingPollSeconds { get; set; } = 60;
    public string ExpediaUsername { get; set; } = "";
    public string ExpediaPassword { get; set; } = "";
    public int ExpediaPollSeconds { get; set; } = 60;
    public string AirbnbClientId { get; set; } = "";
    public string AirbnbToken { get; set; } = "";
    public int AirbnbPollSeconds { get; set; } = 60;
    public bool SecurePath { get; set; }

    public TimeSpan PendingLifetime
        => PendingSeconds > 0 ? TimeSpan.FromSeconds(PendingSeconds) : TimeSpan.FromHours(PendingHours);

    public static HostOptions FromEnvironment(string? dataRoot = null, string? adminToken = null, IConfiguration? configuration = null)
    {
        return new HostOptions
        {
            DataRoot = First(dataRoot, configuration?["HostData"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_DATA"), Path.Combine(Path.GetTempPath(), "hoteldruid-host")),
            AdminToken = First(adminToken, configuration?["HostAdminToken"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_ADMIN_TOKEN"), ""),
            PendingHours = ReadInt(configuration?["HostPendingHours"], "HOTELDRUID_HOST_PENDING_HOURS", 48),
            PendingSeconds = ReadInt(configuration?["HostPendingSeconds"], "HOTELDRUID_HOST_PENDING_SECONDS", 0),
            CacheHours = ReadInt(configuration?["HostCacheHours"], "HOTELDRUID_HOST_CACHE_HOURS", 168),
            WebFormLimitPerMinute = ReadInt(configuration?["HostWebFormLimit"], "HOTELDRUID_HOST_WEBFORM_LIMIT", 20),
            OnlineWaitSeconds = ReadInt(configuration?["HostOnlineWait"], "HOTELDRUID_HOST_ONLINE_WAIT", 25),
            AllowedWidgetOrigins = First(configuration?["HostAllowedWidgetOrigins"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_WIDGET_ORIGINS"), ""),
            BookingUsername = First(configuration?["HostBookingUsername"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_BOOKING_USERNAME"), ""),
            BookingPassword = First(configuration?["HostBookingPassword"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_BOOKING_PASSWORD"), ""),
            BookingPollSeconds = ReadInt(configuration?["HostBookingPollSeconds"], "HOTELDRUID_HOST_BOOKING_POLL_SECONDS", 60),
            ExpediaUsername = First(configuration?["HostExpediaUsername"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_EXPEDIA_USERNAME"), ""),
            ExpediaPassword = First(configuration?["HostExpediaPassword"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_EXPEDIA_PASSWORD"), ""),
            ExpediaPollSeconds = ReadInt(configuration?["HostExpediaPollSeconds"], "HOTELDRUID_HOST_EXPEDIA_POLL_SECONDS", 60),
            AirbnbClientId = First(configuration?["HostAirbnbClientId"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_AIRBNB_CLIENT_ID"), ""),
            AirbnbToken = First(configuration?["HostAirbnbToken"], Environment.GetEnvironmentVariable("HOTELDRUID_HOST_AIRBNB_TOKEN"), ""),
            AirbnbPollSeconds = ReadInt(configuration?["HostAirbnbPollSeconds"], "HOTELDRUID_HOST_AIRBNB_POLL_SECONDS", 60),
            SecurePath = ReadFlag(configuration?["HostSecurePath"], "HOTELDRUID_HOST_SECURE_PATH")
        };
    }

    private static string First(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
                return value.Trim();
        }
        return "";
    }

    private static int ReadInt(string? configured, string name, int fallback)
    {
        if (int.TryParse(configured, out var fromConfig) && fromConfig >= 0 && configured is not null)
            return fromConfig;
        return int.TryParse(Environment.GetEnvironmentVariable(name), out var value) && value >= 0 ? value : fallback;
    }

    private static bool ReadFlag(string? configured, string name)
    {
        var value = string.IsNullOrWhiteSpace(configured) ? Environment.GetEnvironmentVariable(name) : configured;
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || value == "1";
    }
}
