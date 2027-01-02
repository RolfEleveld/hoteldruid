using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;

namespace HotelDruid.Mcp;

/// <summary>
/// Explicit, justified list of HTTP routes that are intentionally excluded from core MCP tool derivation,
/// plus routes owned by optional add-ons (which are exposed dynamically only when their add-on is enabled).
/// </summary>
public static class EndpointMcpExclusions
{
    public sealed record ExclusionEntry(string RoutePattern, string Reason);

    /// <summary>
    /// Non-action infrastructure and protocol endpoints that are never exposed as MCP tools.
    /// </summary>
    public static IReadOnlyList<ExclusionEntry> Infrastructure { get; } =
    [
        new("/mcp", "MCP Streamable HTTP transport endpoint itself."),
        new("/mcp/{**path}", "MCP Streamable HTTP transport sub-routes."),
        new("/openapi/{documentName}.json", "OpenAPI specification metadata endpoint."),
        new("/health", "Infrastructure liveness probe."),
        new("/health/ready", "Infrastructure readiness probe.")
    ];

    /// <summary>
    /// Returns true if the normalized route is an explicitly excluded infrastructure/protocol endpoint.
    /// </summary>
    public static bool IsInfrastructureExcluded(string normalizedRoute)
    {
        if (string.Equals(normalizedRoute, "/mcp", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.StartsWith("/mcp/", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.StartsWith("/openapi/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedRoute, "/health", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedRoute, "/health/ready", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return false;
    }

    /// <summary>
    /// Returns the add-on ID that owns the given route, or null if the route belongs to core.
    /// Add-on-owned routes are never exposed unconditionally; their <see cref="IMcpToolContributor"/>
    /// contributes them dynamically only while the add-on is enabled.
    /// </summary>
    public static string? GetOwningAddOnId(string normalizedRoute)
    {
        if (string.Equals(normalizedRoute, "/api/channels", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.StartsWith("/api/channels/", StringComparison.OrdinalIgnoreCase))
            return "channels";

        if (string.Equals(normalizedRoute, "/api/pat", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.StartsWith("/api/pat/", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedRoute, "/api/access/principals/{id}/tokens/revoke-all", StringComparison.OrdinalIgnoreCase))
            return "pat";

        if (string.Equals(normalizedRoute, "/api/billing/documents/{id}/fatturapa", StringComparison.OrdinalIgnoreCase))
            return "fatturapa";

        if (normalizedRoute.StartsWith("/api/compliance/{countryCode}/obligations/", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.StartsWith("/api/compliance/{countryCode}/documents", StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedRoute, "/api/compliance/{countryCode}/run-due", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.StartsWith("/api/compliance/it/rt", StringComparison.OrdinalIgnoreCase))
            return "compliance-packs";

        return null;
    }
}

/// <summary>
/// Derives MCP tools from ASP.NET Core <see cref="EndpointDataSource"/> metadata so every core HTTP
/// action is reachable via MCP automatically, and merges tools from enabled <see cref="IMcpToolContributor"/>
/// add-ons at request time without requiring a restart.
/// </summary>
/// <summary>
/// Standalone endpoint-to-MCP tool builder (no dependency on <see cref="IMcpToolContributor"/>, avoiding DI cycles).
/// </summary>
public sealed class McpEndpointToolBuilder(
    IEnumerable<EndpointDataSource> endpointDataSources,
    IServiceProviderIsService serviceProbe) : IMcpEndpointToolBuilder
{
    public IReadOnlyList<McpToolDefinition> BuildForPrefix(string routePrefix, string addOnId)
        => EndpointMcpCatalog.BuildForPrefix(endpointDataSources, serviceProbe, routePrefix, addOnId);
}

public sealed partial class EndpointMcpCatalog(
    IEnumerable<EndpointDataSource> endpointDataSources,
    IServiceProviderIsService serviceProbe,
    IEnumerable<IMcpToolContributor> contributors)
{
    private readonly Lazy<IReadOnlyList<McpToolDefinition>> _coreTools = new(
        () => BuildCoreTools(endpointDataSources, serviceProbe),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>All core endpoint-derived MCP tools (excluding infrastructure and add-on-owned routes).</summary>
    public IReadOnlyList<McpToolDefinition> CoreTools => _coreTools.Value;

    /// <summary>Registered add-on contributors.</summary>
    public IReadOnlyList<IMcpToolContributor> Contributors { get; } = contributors.ToList();

    /// <summary>Derives MCP tools for all registered endpoints under a route prefix (used by route-based add-ons).</summary>
    public static IReadOnlyList<McpToolDefinition> BuildForPrefix(
        IEnumerable<EndpointDataSource> endpointDataSources,
        IServiceProviderIsService serviceProbe,
        string routePrefix,
        string addOnId)
    {
        var normalizedPrefix = NormalizePrefix(routePrefix);
        var results = new List<McpToolDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (endpoint, method, normalizedRoute) in EnumerateRouteEndpoints(endpointDataSources))
        {
            if (!string.Equals(normalizedRoute, normalizedPrefix, StringComparison.OrdinalIgnoreCase)
                && !normalizedRoute.StartsWith(normalizedPrefix + "/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var tool = DeriveTool(endpoint, method, normalizedRoute, serviceProbe, addOnId);
            if (seen.Add(tool.Name))
                results.Add(tool);
        }

        return results.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// Evaluates all add-on contributors dynamically at request time and returns:
    /// - active dynamic tools (core derived + enabled add-on tools)
    /// - static curated tool names that belong to currently disabled add-ons (must be hidden/refused)
    /// </summary>
    public async Task<(IReadOnlyList<McpToolDefinition> DynamicTools, IReadOnlySet<string> DisabledStaticTools, IReadOnlyDictionary<string, string> DisabledAddOnTools)> EvaluateAsync(
        CancellationToken cancellationToken = default)
    {
        var dynamicTools = new Dictionary<string, McpToolDefinition>(StringComparer.Ordinal);
        foreach (var tool in CoreTools)
            dynamicTools[tool.Name] = tool;

        var disabledStatic = new HashSet<string>(StringComparer.Ordinal);
        var disabledAddOnTools = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var contributor in Contributors)
        {
            var enabled = await contributor.IsEnabledAsync(cancellationToken);
            if (enabled)
            {
                var addOnTools = await contributor.GetToolsAsync(cancellationToken);
                foreach (var tool in addOnTools)
                    dynamicTools[tool.Name] = tool;
            }
            else
            {
                foreach (var staticName in contributor.OwnedStaticToolNames)
                {
                    disabledStatic.Add(staticName);
                    disabledAddOnTools[staticName] = contributor.AddOnId;
                }
            }
        }

        return (
            dynamicTools.Values.OrderBy(t => t.Name, StringComparer.Ordinal).ToList(),
            disabledStatic,
            disabledAddOnTools);
    }

    /// <summary>
    /// Audits every registered RouteEndpoint in the application for MCP parity tests.
    /// </summary>
    public IReadOnlyList<(string Method, string Route, string Category, string? ToolOrReason)> AuditEndpoints()
    {
        var report = new List<(string Method, string Route, string Category, string? ToolOrReason)>();
        var coreByKey = CoreTools.ToDictionary(
            t => $"{t.HttpMethod} {NormalizeRoute(t.RouteTemplate)}",
            t => t.Name,
            StringComparer.OrdinalIgnoreCase);

        foreach (var (_, method, normalizedRoute) in EnumerateRouteEndpoints(endpointDataSources))
        {
            if (EndpointMcpExclusions.IsInfrastructureExcluded(normalizedRoute))
            {
                report.Add((method, normalizedRoute, "excluded", "infrastructure"));
                continue;
            }

            var addOn = EndpointMcpExclusions.GetOwningAddOnId(normalizedRoute);
            if (addOn is not null)
            {
                report.Add((method, normalizedRoute, "addon", addOn));
                continue;
            }

            var key = $"{method} {normalizedRoute}";
            if (coreByKey.TryGetValue(key, out var toolName))
                report.Add((method, normalizedRoute, "core", toolName));
            else
                report.Add((method, normalizedRoute, "missing", null));
        }

        return report;
    }

    /// <summary>Converts an internal <see cref="McpToolDefinition"/> into the MCP protocol <see cref="Tool"/> descriptor.</summary>
    public static Tool ToProtocolTool(McpToolDefinition definition)
    {
        var properties = new JsonObject();
        var required = new JsonArray();

        foreach (var param in definition.Parameters)
        {
            var prop = new JsonObject
            {
                ["type"] = param.JsonType
            };
            if (param.JsonType == "array")
            {
                prop["items"] = new JsonObject { ["type"] = "string" };
            }
            if (!string.IsNullOrWhiteSpace(param.Description))
                prop["description"] = param.Description;

            properties[param.Name] = prop;
            if (param.Required)
                required.Add(param.Name);
        }

        if (definition.HasBody)
        {
            var bodySchema = new JsonObject
            {
                ["type"] = "object",
                ["description"] = definition.BodyDescription ?? "JSON request body."
            };
            if (definition.BodyProperties is { Count: > 0 })
            {
                var bodyProps = new JsonObject();
                foreach (var bp in definition.BodyProperties)
                {
                    var bpNode = new JsonObject { ["type"] = bp.JsonType };
                    if (bp.JsonType == "array")
                        bpNode["items"] = new JsonObject { ["type"] = "string" };
                    bodyProps[bp.Name] = bpNode;
                }
                bodySchema["properties"] = bodyProps;
            }
            properties["body"] = bodySchema;
        }

        var schemaObj = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties
        };
        if (required.Count > 0)
            schemaObj["required"] = required;

        using var schemaDoc = JsonDocument.Parse(schemaObj.ToJsonString());
        return new Tool
        {
            Name = definition.Name,
            Title = definition.Title,
            Description = definition.Description,
            InputSchema = schemaDoc.RootElement.Clone(),
            Annotations = new ToolAnnotations
            {
                Title = definition.Title,
                ReadOnlyHint = definition.ReadOnly,
                IdempotentHint = definition.Idempotent,
                DestructiveHint = definition.Destructive,
                OpenWorldHint = false
            }
        };
    }

    /// <summary>Executes an HTTP-backed MCP tool through <see cref="HotelClient"/> with full caller auth/PAT forwarding.</summary>
    public static async Task<CallToolResult> InvokeAsync(
        McpToolDefinition definition,
        IDictionary<string, JsonElement>? arguments,
        HotelClient client,
        CancellationToken cancellationToken)
    {
        var route = definition.RouteTemplate;
        var queryParts = new List<string>();

        foreach (var param in definition.Parameters)
        {
            var hasValue = TryGetArgument(arguments, param.Name, out var value)
                && value.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined;

            if (param.Source == "route")
            {
                if (!hasValue)
                {
                    return ErrorResult($"Missing required route parameter '{param.Name}' for {definition.Name}.");
                }
                var text = ElementToRouteString(value);
                route = ReplaceRouteParam(route, param.Name, Uri.EscapeDataString(text));
            }
            else if (param.Source == "query" && hasValue)
            {
                if (value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in value.EnumerateArray())
                    {
                        if (item.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
                        queryParts.Add($"{Uri.EscapeDataString(param.Name)}={Uri.EscapeDataString(ElementToRouteString(item))}");
                    }
                }
                else
                {
                    queryParts.Add($"{Uri.EscapeDataString(param.Name)}={Uri.EscapeDataString(ElementToRouteString(value))}");
                }
            }
        }

        if (queryParts.Count > 0)
            route = route + (route.Contains('?') ? "&" : "?") + string.Join("&", queryParts);

        string? jsonBody = null;
        if (definition.HasBody && TryGetArgument(arguments, "body", out var bodyEl)
            && bodyEl.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
        {
            jsonBody = bodyEl.GetRawText();
        }

        var response = await client.SendRawAsync(
            new HttpMethod(definition.HttpMethod),
            route,
            jsonBody,
            cancellationToken);

        if (!response.IsSuccess)
        {
            var detail = string.IsNullOrWhiteSpace(response.Body)
                ? $"HTTP {response.StatusCode}"
                : $"HTTP {response.StatusCode}: {response.Body}";
            return ErrorResult(detail);
        }

        if (string.IsNullOrWhiteSpace(response.Body))
        {
            return new CallToolResult
            {
                IsError = false,
                Content = [new TextContentBlock { Text = $"HTTP {response.StatusCode}" }]
            };
        }

        if (!definition.ExpectsTextResponse && LooksLikeJson(response.ContentType, response.Body))
        {
            try
            {
                using var doc = JsonDocument.Parse(response.Body);
                JsonElement structured;
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    structured = doc.RootElement.Clone();
                }
                else
                {
                    var wrapped = new JsonObject
                    {
                        ["status"] = response.StatusCode,
                        ["data"] = JsonNode.Parse(response.Body)
                    };
                    using var wdoc = JsonDocument.Parse(wrapped.ToJsonString());
                    structured = wdoc.RootElement.Clone();
                }
                return new CallToolResult
                {
                    IsError = false,
                    StructuredContent = structured,
                    Content = [new TextContentBlock { Text = response.Body }]
                };
            }
            catch (JsonException)
            {
                // Fall through to plain text return.
            }
        }

        return new CallToolResult
        {
            IsError = false,
            Content = [new TextContentBlock { Text = response.Body }]
        };
    }

    public static CallToolResult ErrorResult(string message) => new()
    {
        IsError = true,
        Content = [new TextContentBlock { Text = message }]
    };

    private static IReadOnlyList<McpToolDefinition> BuildCoreTools(
        IEnumerable<EndpointDataSource> endpointDataSources,
        IServiceProviderIsService serviceProbe)
    {
        var results = new List<McpToolDefinition>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (endpoint, method, normalizedRoute) in EnumerateRouteEndpoints(endpointDataSources))
        {
            if (EndpointMcpExclusions.IsInfrastructureExcluded(normalizedRoute))
                continue;
            if (EndpointMcpExclusions.GetOwningAddOnId(normalizedRoute) is not null)
                continue;

            var tool = DeriveTool(endpoint, method, normalizedRoute, serviceProbe, addOnId: null);
            if (seen.Add(tool.Name))
                results.Add(tool);
        }

        return results.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    private static IEnumerable<(RouteEndpoint Endpoint, string Method, string NormalizedRoute)> EnumerateRouteEndpoints(
        IEnumerable<EndpointDataSource> sources)
    {
        foreach (var source in sources)
        {
            foreach (var ep in source.Endpoints)
            {
                if (ep is not RouteEndpoint routeEp)
                    continue;
                var raw = routeEp.RoutePattern.RawText;
                if (string.IsNullOrWhiteSpace(raw))
                    continue;

                var methods = routeEp.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods;
                if (methods is null || methods.Count == 0)
                    continue;

                var normalizedRoute = NormalizeRoute(raw);
                foreach (var method in methods)
                {
                    if (string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
                        continue;
                    yield return (routeEp, method.ToUpperInvariant(), normalizedRoute);
                }
            }
        }
    }

    private static McpToolDefinition DeriveTool(
        RouteEndpoint endpoint,
        string httpMethod,
        string normalizedRoute,
        IServiceProviderIsService serviceProbe,
        string? addOnId)
    {
        var name = BuildToolName(httpMethod, normalizedRoute);
        var endpointName = endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName;
        var title = string.IsNullOrWhiteSpace(endpointName)
            ? $"{httpMethod} {normalizedRoute}"
            : $"{httpMethod} {normalizedRoute} ({endpointName})";

        var roleText = DescribeRoles(endpoint.Metadata.GetMetadata<HasRoleMetadata>());
        var description = string.IsNullOrWhiteSpace(endpointName)
            ? $"Execute {httpMethod} {normalizedRoute}.{roleText}"
            : $"Execute {httpMethod} {normalizedRoute} ({endpointName}).{roleText}";

        var routeParamNames = new HashSet<string>(
            endpoint.RoutePattern.Parameters.Select(p => p.Name),
            StringComparer.OrdinalIgnoreCase);

        var parameters = new List<McpToolParameter>();
        var addedParams = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasBody = false;
        string? bodyDescription = null;
        IReadOnlyList<McpToolBodyProperty>? bodyProperties = null;

        var methodInfo = endpoint.Metadata.GetMetadata<MethodInfo>();
        var nullabilityContext = new NullabilityInfoContext();

        if (methodInfo is not null)
        {
            foreach (var p in methodInfo.GetParameters())
            {
                var pName = p.Name ?? "arg";
                var pType = p.ParameterType;

                if (routeParamNames.Contains(pName))
                {
                    if (addedParams.Add(pName))
                    {
                        parameters.Add(new McpToolParameter(
                            Name: pName,
                            Source: "route",
                            JsonType: MapJsonType(pType),
                            Required: true,
                            Description: $"Route parameter '{pName}'."));
                    }
                    continue;
                }

                if (IsFrameworkOrServiceParameter(p, pType, serviceProbe))
                    continue;

                if (IsQueryScalarOrArray(pType))
                {
                    var fromQuery = p.GetCustomAttribute<FromQueryAttribute>();
                    var queryName = !string.IsNullOrWhiteSpace(fromQuery?.Name) ? fromQuery.Name : pName;
                    if (addedParams.Add(queryName))
                    {
                        var isNullable = IsNullableParameter(p, nullabilityContext);
                        parameters.Add(new McpToolParameter(
                            Name: queryName,
                            Source: "query",
                            JsonType: MapJsonType(pType),
                            Required: !isNullable && !p.HasDefaultValue,
                            Description: $"Query parameter '{queryName}'."));
                    }
                    continue;
                }

                // Complex body DTO / JsonElement / JsonObject
                if (httpMethod is "POST" or "PUT" or "PATCH" or "DELETE")
                {
                    hasBody = true;
                    bodyDescription = $"JSON request body ({pType.Name}).";
                    bodyProperties = ExtractBodyProperties(pType);
                }
            }
        }

        // Ensure every route parameter in the template is present even if handler didn't bind it by name
        foreach (var rp in endpoint.RoutePattern.Parameters)
        {
            if (addedParams.Add(rp.Name))
            {
                parameters.Add(new McpToolParameter(
                    Name: rp.Name,
                    Source: "route",
                    JsonType: "string",
                    Required: true,
                    Description: $"Route parameter '{rp.Name}'."));
            }
        }

        // Allow passing JSON body on write endpoints that read HttpContext.Request directly
        if (!hasBody && httpMethod is "POST" or "PUT" or "PATCH")
        {
            hasBody = true;
            bodyDescription = "Optional JSON request body.";
        }

        var expectsText = normalizedRoute.EndsWith("/render", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.EndsWith("/html", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.Contains("/calendar-html", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.Contains("/einvoice/", StringComparison.OrdinalIgnoreCase)
            || normalizedRoute.EndsWith("/fatturapa", StringComparison.OrdinalIgnoreCase);

        return new McpToolDefinition(
            Name: name,
            Title: title,
            Description: description,
            HttpMethod: httpMethod,
            RouteTemplate: normalizedRoute,
            Parameters: parameters,
            HasBody: hasBody,
            BodyDescription: bodyDescription,
            BodyProperties: bodyProperties,
            ReadOnly: httpMethod == "GET",
            Idempotent: httpMethod is "GET" or "PUT" or "DELETE",
            Destructive: httpMethod == "DELETE",
            ExpectsTextResponse: expectsText,
            AddOnId: addOnId);
    }

    public static string BuildToolName(string httpMethod, string normalizedRoute)
    {
        var sb = new StringBuilder("api_");
        sb.Append(httpMethod.ToLowerInvariant());

        var segments = normalizedRoute.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawSeg in segments)
        {
            if (string.Equals(rawSeg, "api", StringComparison.OrdinalIgnoreCase))
                continue;

            if (rawSeg.StartsWith('{') && rawSeg.EndsWith('}'))
            {
                var inner = rawSeg[1..^1].TrimStart('*');
                var colon = inner.IndexOf(':');
                if (colon >= 0) inner = inner[..colon];
                sb.Append("_by_");
                sb.Append(ToSnakeCase(inner));
            }
            else
            {
                sb.Append('_');
                sb.Append(ToSnakeCase(rawSeg));
            }
        }

        return sb.ToString();
    }

    public static string NormalizeRoute(string rawRoute)
    {
        var route = rawRoute.StartsWith('/') ? rawRoute : "/" + rawRoute;
        // Strip route parameter constraints like {year:int} -> {year}
        return RouteConstraintRegex().Replace(route, "{$1}");
    }

    private static string NormalizePrefix(string prefix)
    {
        var p = prefix.Trim();
        if (!p.StartsWith('/')) p = "/" + p;
        return p.TrimEnd('/');
    }

    private static string ToSnakeCase(string input)
    {
        var sb = new StringBuilder(input.Length + 4);
        for (int i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (c is '-' or '.' or ' ')
            {
                if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
            }
            else if (char.IsUpper(c))
            {
                if (sb.Length > 0 && sb[^1] != '_' && i > 0 && char.IsLower(input[i - 1]))
                    sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else if (char.IsLetterOrDigit(c) || c == '_')
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static string DescribeRoles(HasRoleMetadata? meta)
    {
        if (meta is null) return string.Empty;
        if (meta.SignedInOnly) return " Requires a signed-in user.";
        var roles = new List<string>();
        if ((meta.Mask & DeskRoleMask.Administrator) != 0) roles.Add("Administrator");
        if ((meta.Mask & DeskRoleMask.Clerk) != 0) roles.Add("Clerk");
        if ((meta.Mask & DeskRoleMask.RoomService) != 0) roles.Add("RoomService");
        if (roles.Count == 0) return string.Empty;
        return roles.Count == 1
            ? $" Requires {roles[0]} role."
            : $" Allowed roles: {string.Join(", ", roles)}.";
    }

    private static bool IsFrameworkOrServiceParameter(ParameterInfo param, Type type, IServiceProviderIsService serviceProbe)
    {
        if (type == typeof(HttpContext)
            || type == typeof(HttpRequest)
            || type == typeof(HttpResponse)
            || type == typeof(CancellationToken)
            || type == typeof(ClaimsPrincipal)
            || type == typeof(IServiceProvider)
            || typeof(Stream).IsAssignableFrom(type))
            return true;

        if (param.GetCustomAttributes().Any(a => a.GetType().Name == "FromServicesAttribute"))
            return true;

        if (type.IsInterface)
        {
            // IEnumerable<string> / IReadOnlyList<string> could be query params; other interfaces are DI services.
            if (type.IsGenericType && type.GetGenericArguments() is [var elem] && elem == typeof(string))
                return false;
            return true;
        }

        if (serviceProbe.IsService(type))
            return true;

        return false;
    }

    private static bool IsQueryScalarOrArray(Type type)
    {
        var underlying = Nullable.GetUnderlyingType(type) ?? type;
        if (underlying == typeof(string)
            || underlying.IsPrimitive
            || underlying.IsEnum
            || underlying == typeof(decimal)
            || underlying == typeof(DateOnly)
            || underlying == typeof(DateTime)
            || underlying == typeof(DateTimeOffset)
            || underlying == typeof(TimeOnly)
            || underlying == typeof(Guid))
            return true;

        if (underlying.IsArray && underlying.GetElementType() == typeof(string))
            return true;

        if (underlying.IsGenericType
            && typeof(IEnumerable).IsAssignableFrom(underlying)
            && underlying.GetGenericArguments() is [var elem]
            && elem == typeof(string))
            return true;

        return false;
    }

    private static bool IsNullableParameter(ParameterInfo param, NullabilityInfoContext ctx)
    {
        if (Nullable.GetUnderlyingType(param.ParameterType) is not null)
            return true;
        if (!param.ParameterType.IsValueType)
        {
            try
            {
                return ctx.Create(param).ReadState == NullabilityState.Nullable;
            }
            catch
            {
                return true;
            }
        }
        return false;
    }

    private static string MapJsonType(Type type)
    {
        var u = Nullable.GetUnderlyingType(type) ?? type;
        if (u == typeof(bool)) return "boolean";
        if (u == typeof(int) || u == typeof(long) || u == typeof(short) || u == typeof(byte)) return "integer";
        if (u == typeof(decimal) || u == typeof(double) || u == typeof(float)) return "number";
        if (u.IsArray || (u.IsGenericType && typeof(IEnumerable).IsAssignableFrom(u) && u != typeof(string))) return "array";
        return "string";
    }

    private static IReadOnlyList<McpToolBodyProperty>? ExtractBodyProperties(Type type)
    {
        if (type == typeof(JsonElement) || type == typeof(JsonObject) || type == typeof(JsonNode) || type == typeof(object))
            return null;

        var props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0)
            .Take(40)
            .Select(p =>
            {
                var pt = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
                var jsonType = pt == typeof(bool) ? "boolean"
                    : pt == typeof(int) || pt == typeof(long) || pt == typeof(short) || pt == typeof(byte) ? "integer"
                    : pt == typeof(decimal) || pt == typeof(double) || pt == typeof(float) ? "number"
                    : pt == typeof(string) || pt == typeof(DateOnly) || pt == typeof(DateTime) || pt == typeof(DateTimeOffset) || pt == typeof(Guid) || pt.IsEnum ? "string"
                    : (pt.IsArray || (typeof(IEnumerable).IsAssignableFrom(pt) && pt != typeof(string))) ? "array"
                    : "object";
                var camel = char.ToLowerInvariant(p.Name[0]) + p.Name[1..];
                return new McpToolBodyProperty(camel, jsonType, Required: false);
            })
            .ToList();

        return props.Count > 0 ? props : null;
    }

    private static bool TryGetArgument(IDictionary<string, JsonElement>? arguments, string name, out JsonElement value)
    {
        value = default;
        if (arguments is null) return false;
        if (arguments.TryGetValue(name, out value)) return true;
        foreach (var kv in arguments)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        return false;
    }

    private static string ElementToRouteString(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.String => el.GetString() ?? string.Empty,
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Number => el.GetRawText(),
        _ => el.GetRawText()
    };

    private static string ReplaceRouteParam(string route, string paramName, string encodedValue)
    {
        return Regex.Replace(
            route,
            @"{*?" + Regex.Escape(paramName) + @"(?::[^}]+)?}",
            encodedValue,
            RegexOptions.IgnoreCase);
    }

    private static bool LooksLikeJson(string? contentType, string body)
    {
        if (!string.IsNullOrWhiteSpace(contentType)
            && contentType.Contains("json", StringComparison.OrdinalIgnoreCase))
            return true;
        var trimmed = body.TrimStart();
        return trimmed.StartsWith('{') || trimmed.StartsWith('[');
    }

    [GeneratedRegex(@"{*?([A-Za-z0-9_]+):[^}]+}")]
    private static partial Regex RouteConstraintRegex();
}