namespace HotelDruid.Shared;

/// <summary>
/// Describes a single HTTP-backed MCP tool contributed by the endpoint catalog or an optional add-on.
/// Invocation executes through the hotel's own HTTP pipeline with the caller's credentials and PAT scopes,
/// so endpoint authorization (roles, PAT scopes, Admin-only financial gates) is enforced identically.
/// </summary>
public sealed record McpToolDefinition(
    string Name,
    string Title,
    string Description,
    string HttpMethod,
    string RouteTemplate,
    IReadOnlyList<McpToolParameter> Parameters,
    bool HasBody = false,
    string? BodyDescription = null,
    IReadOnlyList<McpToolBodyProperty>? BodyProperties = null,
    bool ReadOnly = false,
    bool Idempotent = false,
    bool Destructive = false,
    bool ExpectsTextResponse = false,
    string? AddOnId = null);

public sealed record McpToolParameter(
    string Name,
    string Source,
    string JsonType,
    bool Required,
    string? Description = null);

public sealed record McpToolBodyProperty(
    string Name,
    string JsonType,
    bool Required);

/// <summary>
/// Implemented by optional add-ons (FatturaPA, PAT, Channels, and future add-ons) to contribute
/// MCP tools dynamically. Evaluated at request time so enabling or disabling an add-on takes effect
/// without restarting the application.
/// </summary>
public interface IMcpToolContributor
{
    /// <summary>Stable identifier of the add-on (e.g. "fatturapa", "pat", "channels").</summary>
    string AddOnId { get; }

    /// <summary>Curated static MCP tool names (if any) that belong to this add-on and must be hidden when disabled.</summary>
    IReadOnlyCollection<string> OwnedStaticToolNames => Array.Empty<string>();

    /// <summary>Returns true only when this add-on is currently enabled and allowed to expose MCP tools.</summary>
    Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default);

    /// <summary>Returns the MCP tools contributed by this add-on while enabled.</summary>
    Task<IReadOnlyList<McpToolDefinition>> GetToolsAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Builds MCP tool definitions from registered ASP.NET Core HTTP endpoints matching a route prefix.
/// Used by route-based add-ons (such as Channels) so newly added add-on endpoints automatically gain MCP parity.
/// </summary>
public interface IMcpEndpointToolBuilder
{
    IReadOnlyList<McpToolDefinition> BuildForPrefix(string routePrefix, string addOnId);
}
