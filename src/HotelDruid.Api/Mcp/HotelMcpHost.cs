using System.Text.Json;
using System.Net.Security;
using HotelDruid.Shared;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace HotelDruid.Mcp;

/// <summary>
/// Lets a test point the desk tools at the in-memory hotel instead of the public URL.
/// The running hotel leaves this empty and calls itself on its own HTTPS port.
/// </summary>
public sealed class HotelHttpSlot
{
    public HttpClient? Override { get; set; }
}

public static class HotelMcpHost
{
    public const string Instructions = """
        You are the desk of this hotel, standing beside the clerk. Read hotel://guide.
        The desk tells you the open page and the selected stay, guest, or room. Suggest the one unfinished step for that selection. On home with nothing selected, suggest the first open piece of the day.
        Search before you create a guest or a stay. Speak rooms by name. The booking year is the arrival year.
        A suggestion is one question. Name the guest, the room, and what will change. Do it only after yes, yes please, sí, or sì.
        Any other sentence is the clerk's own question or instruction. Answer a read. Do a write they asked for. "This guest" means the selection.
        After a write, read the stay back and ask the next unfinished step for that same selection. Do not stack questions.
        Stay inside the tools. If none fits, say so in one sentence and ask the next real step.
        A stay with no price is saved and is not finished. Do not take money on it.
        Still to collect is the guest ledger minus deposits held, and not below zero. Do not collect a deposit again.
        After today's arrivals and departures, one reservation taken today or yesterday with no deposit and no payment is the next question. Do not invent the deposit. A stay with no entry time is not recent.
        Card and transfer need a confirmation code that contains a letter and a digit. Cash does not. Without that code, record nothing.
        The hotel queues messages and does not send them. Do not mark a message relayed unless it was actually sent.
        Do not refund, cancel, or mark a no-show unless the clerk asked for that stay. The question must name what will be lost.
        A signed night means the day was seen, not that it was paid. Ask to sign only after departures are done, and only for a date the clerk named.
        """;

    public static void Add(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<HotelHttpSlot>();
        services.AddSingleton(sp =>
        {
            var slot = sp.GetRequiredService<HotelHttpSlot>();
            var http = slot.Override ?? CreateLoopback(configuration);
            return new HotelClient(http, sp.GetService<Microsoft.AspNetCore.Http.IHttpContextAccessor>());
        });
        services.AddSingleton<IMcpEndpointToolBuilder, McpEndpointToolBuilder>();
        services.AddSingleton<EndpointMcpCatalog>();

        var assembly = typeof(HotelMcpHost).Assembly;
        services.AddMcpServer(options =>
            {
                options.ServerInstructions = Instructions;
                options.Filters.Request.ListToolsFilters.Add(next => async (request, ct) =>
                {
                    var result = await next(request, ct);
                    var sp = request.Services;
                    var catalog = sp?.GetService<EndpointMcpCatalog>();
                    if (catalog is null)
                        return result;

                    var (dynamicTools, disabledStatic, _) = await catalog.EvaluateAsync(ct);

                    if (await CompactMcp.ResolveModeAsync(sp) == CompactMcp.Compact)
                    {
                        result.Tools = CompactMcp.CompactList(result.Tools);
                        return result;
                    }

                    var merged = new List<Tool>();
                    var seen = new HashSet<string>(StringComparer.Ordinal);

                    if (result.Tools is not null)
                    {
                        foreach (var tool in result.Tools)
                        {
                            if (disabledStatic.Contains(tool.Name))
                                continue;
                            if (seen.Add(tool.Name))
                                merged.Add(tool);
                        }
                    }

                    foreach (var def in dynamicTools)
                    {
                        if (seen.Add(def.Name))
                            merged.Add(EndpointMcpCatalog.ToProtocolTool(def));
                    }

                    result.Tools = merged;
                    return result;
                });

                options.Filters.Request.CallToolFilters.Add(next => async (request, ct) =>
                {
                    var toolName = request.Params?.Name;
                    var sp = request.Services;
                    var catalog = sp?.GetService<EndpointMcpCatalog>();
                    if (string.IsNullOrWhiteSpace(toolName) || catalog is null)
                        return await next(request, ct);

                    var (dynamicTools, disabledStatic, disabledAddOnTools) = await catalog.EvaluateAsync(ct);

                    if (disabledStatic.Contains(toolName))
                    {
                        var addOn = disabledAddOnTools.TryGetValue(toolName, out var id) ? id : "add-on";
                        return EndpointMcpCatalog.ErrorResult($"Tool '{toolName}' is not available because the '{addOn}' add-on is disabled.");
                    }

                    if (CompactMcp.DiscoveryTools.Contains(toolName))
                    {
                        var index = await CompactMcp.BuildIndexAsync(catalog, request.Server?.ServerOptions.ToolCollection, null, ct);
                        return await CompactMcp.ExecuteDiscoveryAsync(
                            toolName,
                            request.Params?.Arguments,
                            index,
                            (name, arguments) => InvokeActionAsync(name, arguments, dynamicTools, sp!, next, request, ct),
                            ct);
                    }

                    var matched = dynamicTools.FirstOrDefault(t => string.Equals(t.Name, toolName, StringComparison.Ordinal));
                    if (matched is not null)
                    {
                        var client = sp!.GetRequiredService<HotelClient>();
                        return await EndpointMcpCatalog.InvokeAsync(matched, request.Params?.Arguments, client, ct);
                    }

                    return await next(request, ct);
                });
            })
            .WithHttpTransport()
            .WithToolsFromAssembly(assembly)
            .WithResourcesFromAssembly(assembly)
            .WithPromptsFromAssembly(assembly);
    }

    /// <summary>Runs one action by name exactly as a direct tools/call would: derived/add-on tools through the HTTP pipeline, desk tools through the SDK handler.</summary>
    private static async Task<CallToolResult> InvokeActionAsync(
        string name,
        IDictionary<string, JsonElement>? arguments,
        IReadOnlyList<McpToolDefinition> dynamicTools,
        IServiceProvider sp,
        ModelContextProtocol.Server.McpRequestHandler<CallToolRequestParams, CallToolResult> next,
        ModelContextProtocol.Server.RequestContext<CallToolRequestParams> request,
        CancellationToken ct)
    {
        var matched = dynamicTools.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));
        if (matched is not null)
        {
            var client = sp.GetRequiredService<HotelClient>();
            return await EndpointMcpCatalog.InvokeAsync(matched, arguments, client, ct);
        }

        // The SDK resolves the target tool before filters run, so invoke the desk tool directly.
        var tool = request.Server?.ServerOptions.ToolCollection?.FirstOrDefault(t => string.Equals(t.ProtocolTool.Name, name, StringComparison.Ordinal));
        if (tool is null)
            return EndpointMcpCatalog.ErrorResult($"Unknown action '{name}'.");

        var originalParams = request.Params;
        var originalMatch = request.MatchedPrimitive;
        try
        {
            request.Params = new CallToolRequestParams { Name = name, Arguments = arguments };
            request.MatchedPrimitive = tool;
            return await tool.InvokeAsync(request, ct);
        }
        finally
        {
            request.Params = originalParams;
            request.MatchedPrimitive = originalMatch;
        }
    }

    private static HttpClient CreateLoopback(IConfiguration configuration)
    {
        var api = configuration["HotelDruid:Api"]
            ?? Environment.GetEnvironmentVariable("HOTELDRUID_API")
            ?? "https://127.0.0.1:5001";
        return new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (message, _, _, errors) =>
            {
                if (errors == SslPolicyErrors.None)
                    return true;
                var host = message.RequestUri?.Host;
                return host is "localhost" or "127.0.0.1";
            }
        })
        {
            BaseAddress = new Uri(api.TrimEnd('/') + "/"),
            Timeout = TimeSpan.FromSeconds(60)
        };
    }
}
