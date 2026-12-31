using HotelDruid.Shared;

namespace HotelDruid.Channels;

/// <summary>
/// Contributes Channels MCP tools only while channel management is enabled.
/// Exposes zero channel tools (both curated and endpoint-derived) when disabled.
/// </summary>
public sealed class ChannelMcpToolContributor(
    ChannelService channels,
    IMcpEndpointToolBuilder endpointToolBuilder) : IMcpToolContributor
{
    public const string AddOnKey = "channels";

    private static readonly string[] CuratedChannelTools =
    [
        "submit_channel_request",
        "confirm_channel_request",
        "process_channel_inbox",
        "list_channels",
        "read_channel",
        "list_channel_bookings"
    ];

    public string AddOnId => AddOnKey;

    public IReadOnlyCollection<string> OwnedStaticToolNames => CuratedChannelTools;

    public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
        => channels.FeatureAllowedAsync();

    public Task<IReadOnlyList<McpToolDefinition>> GetToolsAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(endpointToolBuilder.BuildForPrefix("/api/channels", AddOnKey));
}
