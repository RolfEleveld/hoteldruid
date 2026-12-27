namespace HotelDruid.Channels;

public static class ChannelComponentIds
{
    public const string Pat = "pat";
    public const string Channels = "channels";
    public const string LocalAgent = "local-agent";
    public const string HostedConnectivity = "hosted-connectivity";
    public const string OtaXml = "ota-xml";
    public const string SecurePath = "secure-path";
    public const string Tls = "tls";
    public const string BookingCom = "booking-com";
    public const string Google = "google";
    public const string Expedia = "expedia";
    public const string Airbnb = "airbnb";
    public const string CustomApi = "custom-api";
}

public static class ChannelComponentRecipes
{
    public const string StandIn = "stand-in";
    public const string BookingCom = "booking.com";
    public const string Google = "google";
    public const string Expedia = "expedia";
    public const string Airbnb = "airbnb";
    public const string Custom = "custom";
}

public sealed class ChannelComponent
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string Project { get; set; } = "";
    public List<string> DependsOn { get; set; } = [];
    public bool HotelInstallable { get; set; } = true;
    public bool Tested { get; set; } = true;
    public string Notes { get; set; } = "";
}

public sealed class ChannelComponentState
{
    public string Id { get; set; } = "installed";
    public List<string> Installed { get; set; } = [];
    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class ChannelComponentView
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string Project { get; set; } = "";
    public List<string> DependsOn { get; set; } = [];
    public bool Installed { get; set; }
    public bool HotelInstallable { get; set; }
    public bool Tested { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class ChannelComponentCatalogView
{
    public List<ChannelComponentView> Components { get; set; } = [];
    public List<string> Installed { get; set; } = [];
    public Dictionary<string, List<string>> Recipes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class ChannelComponentAddResult
{
    public string Id { get; set; } = "";
    public List<string> Added { get; set; } = [];
    public List<string> AlreadyPresent { get; set; } = [];
    public List<string> Installed { get; set; } = [];
    public ChannelRecord? Channel { get; set; }
}

public static class ChannelComponentCatalog
{
    public const string Collection = "channel_components";
    public const string StateKey = "installed";

    public static IReadOnlyList<ChannelComponent> All { get; } =
    [
        new()
        {
            Id = ChannelComponentIds.Pat,
            Name = "Personal access tokens",
            Role = "Optional hotel add-on. The channel agent can sign in with a token.",
            Project = "src/HotelDruid.Pat",
            Notes = "Stays a separate Setup switch."
        },
        new()
        {
            Id = ChannelComponentIds.Channels,
            Name = "Channel management",
            Role = "Generic room types, offers, sets, availability, and the shared booking path.",
            Project = "src/HotelDruid.Channels"
        },
        new()
        {
            Id = ChannelComponentIds.LocalAgent,
            Name = "Local channel agent",
            Role = "Runs on the hotel computer and calls the hotel on loopback.",
            Project = "src/HotelDruid.Channels.Agent",
            DependsOn = [ChannelComponentIds.Channels]
        },
        new()
        {
            Id = ChannelComponentIds.HostedConnectivity,
            Name = "Hosted connectivity",
            Role = "External container. The hotel connects outbound. The hotel needs no inbound channel port.",
            Project = "src/HotelDruid.Channels.Host",
            DependsOn = [ChannelComponentIds.Channels]
        },
        new()
        {
            Id = ChannelComponentIds.OtaXml,
            Name = "OTA XML",
            Role = "Shared OTA 2003/05 escape, stamp, money, and hash helpers.",
            Project = "src/HotelDruid.Channels.OtaXml",
            DependsOn = [ChannelComponentIds.HostedConnectivity]
        },
        new()
        {
            Id = ChannelComponentIds.SecurePath,
            Name = "Secure path and storage",
            Role = "Storage key, encrypted hotel files, and encrypted export packages.",
            Project = "src/HotelDruid.Api/Services/SecurePath",
            Notes = "The Setup switch stays the operator control. Adding the component does not turn the switch on."
        },
        new()
        {
            Id = ChannelComponentIds.Tls,
            Name = "TLS",
            Role = "Public path encryption for the desk and the hosted agent.",
            Project = "deploy",
            HotelInstallable = false,
            Tested = false,
            Notes = "Not tested in CI. The hotel sets up TLS and runs its own integration tests."
        },
        new()
        {
            Id = ChannelComponentIds.BookingCom,
            Name = "Booking.com",
            Role = "Booking.com Connectivity connector.",
            Project = "src/HotelDruid.Channels.BookingCom",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.OtaXml,
                ChannelComponentIds.SecurePath
            ]
        },
        new()
        {
            Id = ChannelComponentIds.Google,
            Name = "Google Hotels",
            Role = "Google Hotels ARI connector.",
            Project = "src/HotelDruid.Channels.Google",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.OtaXml,
                ChannelComponentIds.SecurePath
            ]
        },
        new()
        {
            Id = ChannelComponentIds.Expedia,
            Name = "Expedia",
            Role = "Sample Expedia connector. Same hosted routes and admin token. Live Expedia traffic is not implemented.",
            Project = "src/HotelDruid.Channels.Expedia",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.OtaXml,
                ChannelComponentIds.SecurePath
            ],
            Notes = "Sample code for a later Expedia connector."
        },
        new()
        {
            Id = ChannelComponentIds.Airbnb,
            Name = "Airbnb",
            Role = "Sample Airbnb connector. Same hosted routes and admin token. Live Airbnb traffic is not implemented.",
            Project = "src/HotelDruid.Channels.Airbnb",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.SecurePath
            ],
            Notes = "Sample code for a later Airbnb connector."
        },
        new()
        {
            Id = ChannelComponentIds.CustomApi,
            Name = "Custom API channel",
            Role = "Sample custom connector that uses the same hosted route and admin token.",
            Project = "src/HotelDruid.Channels.Host",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity
            ],
            Notes = "Copy the Expedia or Airbnb sample when a hotel needs its own API."
        }
    ];

    public static IReadOnlyDictionary<string, string[]> Recipes { get; } = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        [ChannelComponentRecipes.StandIn] = [ChannelComponentIds.Channels, ChannelComponentIds.LocalAgent],
        [ChannelComponentRecipes.BookingCom] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.OtaXml,
            ChannelComponentIds.SecurePath,
            ChannelComponentIds.BookingCom
        ],
        [ChannelComponentRecipes.Google] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.OtaXml,
            ChannelComponentIds.SecurePath,
            ChannelComponentIds.Google
        ],
        [ChannelComponentRecipes.Expedia] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.OtaXml,
            ChannelComponentIds.SecurePath,
            ChannelComponentIds.Expedia
        ],
        [ChannelComponentRecipes.Airbnb] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.SecurePath,
            ChannelComponentIds.Airbnb
        ],
        [ChannelComponentRecipes.Custom] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.CustomApi
        ]
    };

    public static ChannelComponent? Find(string? id)
        => All.FirstOrDefault(row => string.Equals(row.Id, id, StringComparison.OrdinalIgnoreCase));
}
