namespace HotelDruid.Channels;

public static class ChannelComponentIds
{
    public const string Pat = "pat";
    public const string Channels = "channels";
    public const string LocalAgent = "local-agent";
    public const string HostedConnectivity = "hosted-connectivity";
    public const string OtaXml = "ota-xml";
    public const string SecureStorage = "secure-storage";
    public const string SecurePath = SecureStorage;
    public const string Tls = "tls";
    public const string BookingCom = "booking-com";
    public const string Google = "google";
    public const string Expedia = "expedia";
    public const string Airbnb = "airbnb";
    public const string Website = "website";
    public const string CustomApi = "custom-api";
}

public static class ChannelComponentRecipes
{
    public const string StandIn = "stand-in";
    public const string BookingCom = "booking.com";
    public const string Google = "google";
    public const string Expedia = "expedia";
    public const string Airbnb = "airbnb";
    public const string Website = "website";
    public const string Custom = "custom";
}

public sealed class ChannelComponent
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Role { get; set; } = "";
    public string Project { get; set; } = "";
    public string Kind { get; set; } = "channel";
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
    public string Kind { get; set; } = "channel";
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
            Project = "components/channels/HotelDruid.Channels"
        },
        new()
        {
            Id = ChannelComponentIds.LocalAgent,
            Name = "Local channel agent",
            Role = "Runs on the hotel computer and calls the hotel on loopback.",
            Project = "components/channels/HotelDruid.Channels.Agent",
            DependsOn = [ChannelComponentIds.Channels]
        },
        new()
        {
            Id = ChannelComponentIds.HostedConnectivity,
            Name = "Hosted connectivity",
            Role = "External container. The hotel connects outbound. The hotel needs no inbound channel port.",
            Project = "components/channels/HotelDruid.Channels.Host",
            DependsOn = [ChannelComponentIds.Channels]
        },
        new()
        {
            Id = ChannelComponentIds.OtaXml,
            Name = "OTA XML",
            Role = "Shared OTA 2003/05 escape, stamp, money, and hash helpers.",
            Project = "components/channels/HotelDruid.Channels.OtaXml",
            DependsOn = [ChannelComponentIds.HostedConnectivity]
        },
        new()
        {
            Id = ChannelComponentIds.SecureStorage,
            Name = "Secure storage",
            Role = "Storage key, encrypted hotel files, and encrypted export packages.",
            Project = "components/extensions/HotelDruid.Extensions.SecureStorage",
            Kind = "extension",
            Notes = "The Setup switch stays the operator control. Adding the extension does not turn the switch on."
        },
        new()
        {
            Id = ChannelComponentIds.Tls,
            Name = "TLS",
            Role = "Public path encryption for the desk and the hosted agent.",
            Project = "components/extensions/HotelDruid.Extensions.Tls",
            Kind = "extension",
            DependsOn = [ChannelComponentIds.SecureStorage],
            Notes = "Local TLS setup can be validated. Browser certificate trust is the hotel's responsibility."
        },
        new()
        {
            Id = ChannelComponentIds.BookingCom,
            Name = "Booking.com",
            Role = "Booking.com Connectivity connector.",
            Project = "components/channels/HotelDruid.Channels.BookingCom",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.OtaXml,
                ChannelComponentIds.SecureStorage,
                ChannelComponentIds.Tls
            ]
        },
        new()
        {
            Id = ChannelComponentIds.Google,
            Name = "Google Hotels",
            Role = "Google Hotels ARI connector.",
            Project = "components/channels/HotelDruid.Channels.Google",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.OtaXml,
                ChannelComponentIds.SecureStorage,
                ChannelComponentIds.Tls
            ]
        },
        new()
        {
            Id = ChannelComponentIds.Expedia,
            Name = "Expedia",
            Role = "Expedia ARI connector. Publishes only hotel-enabled channel-set offers.",
            Project = "components/channels/HotelDruid.Channels.Expedia",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.OtaXml,
                ChannelComponentIds.SecureStorage,
                ChannelComponentIds.Tls
            ]
        },
        new()
        {
            Id = ChannelComponentIds.Airbnb,
            Name = "Airbnb",
            Role = "Airbnb calendar connector. Publishes only hotel-enabled channel-set offers.",
            Project = "components/channels/HotelDruid.Channels.Airbnb",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.SecureStorage,
                ChannelComponentIds.Tls
            ]
        },
        new()
        {
            Id = ChannelComponentIds.Website,
            Name = "Hotel website",
            Role = "Hotel website booking widget. Ticks like the local agent and posts quotes and stays to the hosted agent.",
            Project = "components/channels/HotelDruid.Channels.Website",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity,
                ChannelComponentIds.SecureStorage,
                ChannelComponentIds.Tls
            ]
        },
        new()
        {
            Id = ChannelComponentIds.CustomApi,
            Name = "Custom API channel",
            Role = "Sample custom connector that uses the same hosted route and admin token.",
            Project = "components/channels/HotelDruid.Channels.Host",
            DependsOn =
            [
                ChannelComponentIds.Channels,
                ChannelComponentIds.LocalAgent,
                ChannelComponentIds.HostedConnectivity
            ],
            Notes = "Copy the custom connector shape when a hotel needs its own API."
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
            ChannelComponentIds.SecureStorage,
            ChannelComponentIds.Tls,
            ChannelComponentIds.BookingCom
        ],
        [ChannelComponentRecipes.Google] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.OtaXml,
            ChannelComponentIds.SecureStorage,
            ChannelComponentIds.Tls,
            ChannelComponentIds.Google
        ],
        [ChannelComponentRecipes.Expedia] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.OtaXml,
            ChannelComponentIds.SecureStorage,
            ChannelComponentIds.Tls,
            ChannelComponentIds.Expedia
        ],
        [ChannelComponentRecipes.Airbnb] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.SecureStorage,
            ChannelComponentIds.Tls,
            ChannelComponentIds.Airbnb
        ],
        [ChannelComponentRecipes.Website] =
        [
            ChannelComponentIds.Channels,
            ChannelComponentIds.LocalAgent,
            ChannelComponentIds.HostedConnectivity,
            ChannelComponentIds.SecureStorage,
            ChannelComponentIds.Tls,
            ChannelComponentIds.Website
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
    {
        if (string.Equals(id, "secure-path", StringComparison.OrdinalIgnoreCase))
            id = ChannelComponentIds.SecureStorage;
        return All.FirstOrDefault(row => string.Equals(row.Id, id, StringComparison.OrdinalIgnoreCase));
    }
}
