using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Http;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace HotelDruid.Mcp;

/// <summary>
/// Progressive disclosure for MCP clients with a small context window.
/// Compact mode (default) lists only the four discovery tools plus ten high-frequency desk tools.
/// Every other action stays reachable: list_areas -> search_actions -> describe_action -> call_action.
/// Full mode lists every curated and endpoint-derived tool, as before.
/// </summary>
public static class CompactMcp
{
    public const string Compact = "compact";
    public const string Full = "full";

    public const string ListAreas = "list_areas";
    public const string SearchActions = "search_actions";
    public const string DescribeAction = "describe_action";
    public const string CallAction = "call_action";

    public const int SearchPageSize = 20;
    public const int SummaryListItems = 10;
    public const int SummaryMaxChars = 4000;
    public const int SummaryMaxStringChars = 300;

    /// <summary>High-frequency desk tools kept in the compact tools/list.</summary>
    public static readonly string[] DeskTools =
    [
        "search_hotel",
        "find_availability",
        "read_booking",
        "create_reservation",
        "change_reservation",
        "cancel_reservation",
        "check_in",
        "check_out",
        "read_booking_account",
        "take_payment"
    ];

    public static readonly IReadOnlySet<string> DiscoveryTools = new HashSet<string>(StringComparer.Ordinal)
    {
        ListAreas, SearchActions, DescribeAction, CallAction
    };

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    /// <summary>
    /// Resolves the mode for this request: ?mode=compact|full on the /mcp URL wins, then the
    /// system setting McpToolListMode, then compact.
    /// </summary>
    public static async Task<string> ResolveModeAsync(IServiceProvider? sp)
    {
        var query = sp?.GetService<IHttpContextAccessor>()?.HttpContext?.Request.Query["mode"].ToString();
        if (IsMode(query, Full)) return Full;
        if (IsMode(query, Compact)) return Compact;

        var store = sp?.GetService<ISystemConfigurationStore>();
        var configured = store is null ? null : (await store.GetAsync())?.McpToolListMode;
        return IsMode(configured, Full) ? Full : Compact;
    }

    private static bool IsMode(string? value, string mode)
        => string.Equals(value?.Trim(), mode, StringComparison.OrdinalIgnoreCase);

    // ---------- action index ----------

    public sealed record ActionEntry(
        string Name,
        string Area,
        string Summary,
        string? AddOnId,
        Tool? Curated,
        McpToolDefinition? Derived);

    public sealed record ActionIndex(
        IReadOnlyList<ActionEntry> Actions,
        IReadOnlySet<string> EnabledAddOns,
        IReadOnlyDictionary<string, string> DisabledAddOnActions)
    {
        public ActionEntry? Find(string name)
            => Actions.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.Ordinal))
               ?? Actions.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Builds the index of every action reachable right now (curated + derived, enabled add-ons only).</summary>
    public static async Task<ActionIndex> BuildIndexAsync(
        EndpointMcpCatalog catalog,
        McpServerPrimitiveCollection<McpServerTool>? curatedTools,
        IReadOnlyList<Tool>? curatedFromList,
        CancellationToken ct)
    {
        var (dynamicTools, disabledStatic, _) = await catalog.EvaluateAsync(ct);

        var enabledAddOns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disabledAddOns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disabledActions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var contributor in catalog.Contributors)
        {
            if (await contributor.IsEnabledAsync(ct))
            {
                enabledAddOns.Add(contributor.AddOnId);
            }
            else
            {
                disabledAddOns.Add(contributor.AddOnId);
                foreach (var owned in contributor.OwnedStaticToolNames)
                    disabledActions[owned] = contributor.AddOnId;
                // Names of a disabled add-on's own tools, so call_action can say why they are refused.
                foreach (var tool in await contributor.GetToolsAsync(ct))
                    disabledActions[tool.Name] = contributor.AddOnId;
            }
        }
        foreach (var name in disabledStatic)
            disabledActions.TryAdd(name, "add-on");

        var entries = new Dictionary<string, ActionEntry>(StringComparer.Ordinal);

        IEnumerable<Tool> curated = curatedFromList
            ?? curatedTools?.Select(t => t.ProtocolTool).ToList()
            ?? [];
        foreach (var tool in curated)
        {
            if (DiscoveryTools.Contains(tool.Name))
                continue;
            if (disabledStatic.Contains(tool.Name))
                continue;
            var addOn = ChannelCuratedTools.Contains(tool.Name) ? "channels" : null;
            entries[tool.Name] = new ActionEntry(tool.Name, addOn ?? CuratedArea(tool.Name), OneLine(tool.Description), addOn, tool, null);
        }

        foreach (var def in dynamicTools)
        {
            if (entries.ContainsKey(def.Name))
                continue;
            entries[def.Name] = new ActionEntry(def.Name, DerivedArea(def), OneLine(def.Description), def.AddOnId, null, def);
        }

        return new ActionIndex(
            entries.Values.OrderBy(e => e.Area, StringComparer.Ordinal).ThenBy(e => e.Name, StringComparer.Ordinal).ToList(),
            enabledAddOns,
            disabledActions);
    }

    private static readonly HashSet<string> ChannelCuratedTools = new(StringComparer.Ordinal)
    {
        "submit_channel_request", "confirm_channel_request", "process_channel_inbox",
        "list_channels", "read_channel", "list_channel_bookings"
    };

    private static string CuratedArea(string name) => name switch
    {
        "read_guest" or "save_guest" or "attach_guest" => "guests",
        "read_booking_account" or "take_payment" or "refund_payment" or "sell_at_desk" or "record_expense"
            or "record_drawer" or "issue_document" => "money",
        "list_billing_documents" or "issue_billing_invoice" => "billing",
        "read_ledger" => "ledger",
        "read_night" or "sign_night" or "read_registration" => "night-audit",
        "read_report" => "reports",
        "read_hotel" or "set_message_automation" => "system",
        "list_messages" or "queue_message" or "mark_message_relayed" => "messages",
        "list_inbox" or "confirm_inbox_booking" or "decline_inbox_booking" => "inbox",
        _ => "bookings"
    };

    private static readonly Dictionary<string, string> SegmentAreas = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bookings"] = "bookings",
        ["booking-costs"] = "bookings",
        ["booking-guests"] = "bookings",
        ["cancelled-bookings"] = "bookings",
        ["stay-groups"] = "bookings",
        ["group-memberships"] = "bookings",
        ["assignment-rules"] = "bookings",
        ["rooms"] = "rooms",
        ["clients"] = "guests",
        ["bookers"] = "guests",
        ["guest-files"] = "guests",
        ["retention"] = "guests",
        ["tariffs"] = "tariffs",
        ["tariff-assignments"] = "tariffs",
        ["tariff-seasons"] = "tariffs",
        ["billing"] = "billing",
        ["ledger"] = "ledger",
        ["money-history"] = "money",
        ["cash-registers"] = "money",
        ["expenses"] = "money",
        ["pos-sales"] = "money",
        ["link"] = "link",
        ["access"] = "access",
        ["me"] = "access",
        ["users"] = "access",
        ["user-groups"] = "access",
        ["user-privileges"] = "access",
        ["user-relations"] = "access",
        ["role-confirmations"] = "access",
        ["documents"] = "documents",
        ["contract-templates"] = "documents",
        ["dispatch"] = "messages",
        ["messages"] = "messages",
        ["reports"] = "reports",
        ["calendar"] = "reports",
        ["night-audits"] = "night-audit",
        ["inventory"] = "inventory",
        ["warehouses"] = "inventory",
        ["assets"] = "inventory",
        ["extra-costs"] = "inventory",
        ["periods"] = "inventory",
        ["export"] = "export-import",
        ["import"] = "export-import",
        ["system"] = "system",
        ["status"] = "system",
        ["settings"] = "system",
        ["channels"] = "channels",
        ["pat"] = "pat",
        ["privacy"] = "privacy",
        ["maintenance"] = "maintenance",
        ["events"] = "events",
        ["compliance"] = "compliance"
    };

    public static string DerivedArea(McpToolDefinition def)
    {
        if (!string.IsNullOrWhiteSpace(def.AddOnId))
            return def.AddOnId!;
        var segments = def.RouteTemplate.Trim('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var first = segments.Length > 0 && string.Equals(segments[0], "api", StringComparison.OrdinalIgnoreCase)
            ? (segments.Length > 1 ? segments[1] : "")
            : (segments.Length > 0 ? segments[0] : "");
        return SegmentAreas.TryGetValue(first, out var area) ? area : "system";
    }

    private static readonly Dictionary<string, string> AreaTitles = new(StringComparer.Ordinal)
    {
        ["bookings"] = "Bookings and stays",
        ["rooms"] = "Rooms",
        ["guests"] = "Guests and clients",
        ["tariffs"] = "Tariffs and prices",
        ["billing"] = "Billing, invoices, debtors, dunning",
        ["ledger"] = "Ledger",
        ["money"] = "Desk money: payments, cash, POS, expenses",
        ["link"] = "Sync between hotel desks",
        ["access"] = "Access, users, roles",
        ["privacy"] = "GDPR privacy requests, exports, rectification, and erasure",
        ["maintenance"] = "Data maintenance, retention cleanup, and index/cache validation",
        ["events"] = "Integration pub/sub events, subscriptions, and webhook deliveries",
        ["documents"] = "Documents and templates",
        ["messages"] = "Messages and dispatch",
        ["inbox"] = "Received inbox",
        ["reports"] = "Reports and calendar",
        ["night-audit"] = "Night audit and guest file",
        ["inventory"] = "Inventory, extras, periods",
        ["export-import"] = "Export and import",
        ["system"] = "System and settings",
        ["channels"] = "Add-on: channel management",
        ["pat"] = "Add-on: personal access tokens",
        ["fatturapa"] = "Add-on: FatturaPA (Italy)",
        ["compliance"] = "Country compliance packs and active guest field requirements",
        ["compliance-it"] = "Add-on: Italy compliance pack (Alloggiati Web, ISTAT, Imposta di Soggiorno, FatturaPA, Corrispettivi, Registratore Telematico RT)",
        ["compliance-de"] = "Add-on: Germany compliance pack (Meldeschein, Beherbergungsstatistik, E-Rechnung, Übernachtungssteuer)",
        ["compliance-es"] = "Add-on: Spain compliance pack (SES.HOSPEDAJES / Mossos / Ertzaintza, INE EOH, VeriFactu, IEET/ITS)",
        ["compliance-ch"] = "Add-on: Switzerland compliance pack (Cantonal Meldeschein, BFS HESTA, SIX QR-bill, Kurtaxe)",
        ["compliance-at"] = "Add-on: Austria compliance pack (Gästeverzeichnis, Statistik Austria, ebInterface/PEPPOL, RKSV, Ortstaxe)",
        ["compliance-gb"] = "Add-on: United Kingdom compliance pack (Hotel Records 1972, HMRC MTD VAT, Scotland/Wales Visitor Levies, Occupancy Survey)"
    };

    public static string OneLine(string? description)
    {
        var text = (description ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        while (text.Contains("  ")) text = text.Replace("  ", " ");
        var end = text.IndexOf(". ", StringComparison.Ordinal);
        if (end > 0) text = text[..(end + 1)];
        if (text.Length > 110) text = text[..107].TrimEnd() + "...";
        return text;
    }

    // ---------- discovery tool descriptors ----------

    private static Tool MakeTool(string name, string title, string description, JsonObject properties, string[] required, bool readOnly, bool destructive = false)
    {
        var schema = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Length > 0)
            schema["required"] = new JsonArray(required.Select(r => (JsonNode)r!).ToArray());
        using var doc = JsonDocument.Parse(schema.ToJsonString());
        return new Tool
        {
            Name = name,
            Description = description,
            InputSchema = doc.RootElement.Clone(),
            Annotations = new ToolAnnotations
            {
                Title = title,
                ReadOnlyHint = readOnly,
                IdempotentHint = readOnly,
                DestructiveHint = destructive,
                OpenWorldHint = false
            }
        };
    }

    public static IReadOnlyList<Tool> DiscoveryToolDescriptors() =>
    [
        MakeTool(ListAreas, "List action areas",
            "List the action areas (bookings, rooms, guests, tariffs, billing, ...) with action counts. Enabled add-ons appear as areas.",
            new JsonObject(), [], readOnly: true),
        MakeTool(SearchActions, "Search actions",
            "Find actions by words and/or area. Returns name and one line per action, paged.",
            new JsonObject
            {
                ["query"] = new JsonObject { ["type"] = "string", ["description"] = "Words to match in name, description, or route." },
                ["area"] = new JsonObject { ["type"] = "string", ["description"] = "Area id from list_areas." },
                ["page"] = new JsonObject { ["type"] = "integer", ["description"] = "Page number, from 1." }
            }, [], readOnly: true),
        MakeTool(DescribeAction, "Describe an action",
            "Full input schema, HTTP route, and authorization of one action.",
            new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string", ["description"] = "Action name from search_actions." }
            }, ["name"], readOnly: true),
        MakeTool(CallAction, "Call an action",
            "Run any action by name. detail=summary (default) trims large results; detail=full returns everything.",
            new JsonObject
            {
                ["name"] = new JsonObject { ["type"] = "string", ["description"] = "Action name from search_actions." },
                ["arguments"] = new JsonObject { ["type"] = "object", ["description"] = "Arguments as described by describe_action." },
                ["detail"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("summary", "full"), ["description"] = "summary (default) or full." }
            }, ["name"], readOnly: false)
    ];

    /// <summary>Compact tools/list: discovery tools plus the desk tools.</summary>
    public static List<Tool> CompactList(IEnumerable<Tool>? curated)
    {
        var list = new List<Tool>(DiscoveryToolDescriptors());
        var byName = (curated ?? []).ToDictionary(t => t.Name, StringComparer.Ordinal);
        foreach (var name in DeskTools)
        {
            if (byName.TryGetValue(name, out var tool))
                list.Add(ShortenForCompactList(tool));
        }
        return list;
    }

    /// <summary>
    /// Compact listing keeps each desk tool's name, a one-line description, and its argument names, types,
    /// and required flags. Parameter descriptions, titles, and annotations are left out; describe_action
    /// returns the complete schema.
    /// </summary>
    public static Tool ShortenForCompactList(Tool tool)
    {
        var schema = JsonNode.Parse(tool.InputSchema.GetRawText()) as JsonObject ?? new JsonObject();
        var slim = new JsonObject { ["type"] = "object" };
        if (schema["properties"] is JsonObject props)
        {
            var slimProps = new JsonObject();
            foreach (var (key, value) in props)
            {
                var type = (value as JsonObject)?["type"]?.DeepClone();
                slimProps[key] = type is null ? new JsonObject() : new JsonObject { ["type"] = type };
            }
            slim["properties"] = slimProps;
        }
        if (schema["required"] is JsonArray required && required.Count > 0)
            slim["required"] = required.DeepClone();

        using var doc = JsonDocument.Parse(slim.ToJsonString());
        return new Tool
        {
            Name = tool.Name,
            Description = OneLine(tool.Description),
            InputSchema = doc.RootElement.Clone()
        };
    }

    // ---------- discovery tool execution ----------

    public static async Task<CallToolResult> ExecuteDiscoveryAsync(
        string toolName,
        IDictionary<string, JsonElement>? args,
        ActionIndex index,
        Func<string, IDictionary<string, JsonElement>?, Task<CallToolResult>> invokeAction,
        CancellationToken ct)
    {
        switch (toolName)
        {
            case ListAreas:
                return JsonResult(ListAreasResult(index));
            case SearchActions:
                return Search(index, args);
            case DescribeAction:
            {
                var name = ArgString(args, "name");
                if (string.IsNullOrWhiteSpace(name))
                    return EndpointMcpCatalog.ErrorResult("describe_action needs 'name'.");
                var entry = index.Find(name);
                if (entry is null)
                    return NotFound(index, name);
                return JsonResult(Describe(entry));
            }
            case CallAction:
            {
                var name = ArgString(args, "name");
                if (string.IsNullOrWhiteSpace(name))
                    return EndpointMcpCatalog.ErrorResult("call_action needs 'name'.");
                if (DiscoveryTools.Contains(name))
                    return EndpointMcpCatalog.ErrorResult($"'{name}' is a discovery tool; call it directly.");
                var detail = ArgString(args, "detail") ?? "summary";
                if (!string.Equals(detail, "summary", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(detail, "full", StringComparison.OrdinalIgnoreCase))
                    return EndpointMcpCatalog.ErrorResult("detail must be 'summary' or 'full'.");

                var entry = index.Find(name);
                if (entry is null)
                    return NotFound(index, name);

                IDictionary<string, JsonElement>? inner = null;
                if (args is not null && TryGet(args, "arguments", out var argumentsEl))
                {
                    if (argumentsEl.ValueKind == JsonValueKind.Object)
                        inner = argumentsEl.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
                    else if (argumentsEl.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined)
                        return EndpointMcpCatalog.ErrorResult("'arguments' must be an object.");
                }

                var result = await invokeAction(entry.Name, inner);
                return string.Equals(detail, "full", StringComparison.OrdinalIgnoreCase) ? result : Summarize(result);
            }
            default:
                return EndpointMcpCatalog.ErrorResult($"Unknown discovery tool '{toolName}'.");
        }
    }

    private static CallToolResult NotFound(ActionIndex index, string name)
    {
        if (index.DisabledAddOnActions.TryGetValue(name, out var addOn))
            return EndpointMcpCatalog.ErrorResult($"Action '{name}' is not available because the '{addOn}' add-on is disabled.");
        var prefix = name.Split('_')[0];
        if ((prefix is "fatturapa" or "pat") && !index.EnabledAddOns.Contains(prefix))
            return EndpointMcpCatalog.ErrorResult($"Action '{name}' is not available because the '{prefix}' add-on is disabled.");
        if (name.Contains("_channels", StringComparison.Ordinal) && !index.EnabledAddOns.Contains("channels"))
            return EndpointMcpCatalog.ErrorResult($"Action '{name}' is not available because the 'channels' add-on is disabled.");
        return EndpointMcpCatalog.ErrorResult($"Unknown action '{name}'. Use search_actions to find actions.");
    }

    private static JsonObject ListAreasResult(ActionIndex index)
    {
        var groups = index.Actions.GroupBy(a => a.Area, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var core = new JsonArray();
        var addOns = new JsonArray();
        foreach (var (area, count) in groups.OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var node = new JsonObject
            {
                ["area"] = area,
                ["title"] = AreaTitles.TryGetValue(area, out var title) ? title : area,
                ["actions"] = count
            };
            if (area is "channels" or "pat" or "fatturapa")
                addOns.Add(node);
            else
                core.Add(node);
        }
        return new JsonObject
        {
            ["core"] = core,
            ["addOns"] = addOns,
            ["totalActions"] = index.Actions.Count,
            ["next"] = "search_actions with an area or query"
        };
    }

    private static CallToolResult Search(ActionIndex index, IDictionary<string, JsonElement>? args)
    {
        var query = ArgString(args, "query")?.Trim();
        var area = ArgString(args, "area")?.Trim();
        var page = 1;
        if (args is not null && TryGet(args, "page", out var pageEl))
        {
            if (pageEl.ValueKind == JsonValueKind.Number && pageEl.TryGetInt32(out var p)) page = p;
            else if (pageEl.ValueKind == JsonValueKind.String && int.TryParse(pageEl.GetString(), out var ps)) page = ps;
        }
        if (page < 1) page = 1;

        if (!string.IsNullOrWhiteSpace(area) && (area is "channels" or "pat" or "fatturapa") && !index.EnabledAddOns.Contains(area))
            return EndpointMcpCatalog.ErrorResult($"Area '{area}' is not available because the '{area}' add-on is disabled.");

        IEnumerable<ActionEntry> matches = index.Actions;
        if (!string.IsNullOrWhiteSpace(area))
            matches = matches.Where(a => string.Equals(a.Area, area, StringComparison.OrdinalIgnoreCase));

        var terms = (query ?? string.Empty)
            .Split([' ', ',', '_', '-'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(t => t.ToLowerInvariant())
            .ToArray();
        if (terms.Length > 0)
        {
            matches = matches
                .Select(a => (Action: a, Score: Score(a, terms)))
                .Where(x => x.Score > 0)
                .OrderByDescending(x => x.Score)
                .ThenBy(x => x.Action.Name, StringComparer.Ordinal)
                .Select(x => x.Action);
        }

        var all = matches.ToList();
        var pages = Math.Max(1, (int)Math.Ceiling(all.Count / (double)SearchPageSize));
        var rows = new JsonArray();
        foreach (var a in all.Skip((page - 1) * SearchPageSize).Take(SearchPageSize))
            rows.Add(new JsonObject { ["name"] = a.Name, ["area"] = a.Area, ["summary"] = a.Summary });

        return JsonResult(new JsonObject
        {
            ["total"] = all.Count,
            ["page"] = page,
            ["pages"] = pages,
            ["actions"] = rows,
            ["next"] = "describe_action with a name"
        });
    }

    private static int Score(ActionEntry a, string[] terms)
    {
        var name = a.Name.ToLowerInvariant();
        var summary = a.Summary.ToLowerInvariant();
        var route = (a.Derived?.RouteTemplate ?? string.Empty).ToLowerInvariant();
        var score = 0;
        foreach (var term in terms)
        {
            if (name.Contains(term)) score += 3;
            else if (route.Contains(term)) score += 2;
            else if (summary.Contains(term) || a.Area.Contains(term, StringComparison.OrdinalIgnoreCase)) score += 1;
        }
        return score;
    }

    private static JsonObject Describe(ActionEntry entry)
    {
        var result = new JsonObject
        {
            ["name"] = entry.Name,
            ["area"] = entry.Area
        };
        if (entry.Curated is { } tool)
        {
            result["kind"] = "desk";
            result["description"] = tool.Description;
            result["inputSchema"] = JsonNode.Parse(tool.InputSchema.GetRawText());
            result["authorization"] = "Runs as the MCP caller. The desk tools call the hotel API with the caller's sign-in or PAT, so the same roles and PAT scopes apply.";
            if (tool.Annotations is { } ann)
            {
                result["readOnly"] = ann.ReadOnlyHint ?? false;
                result["destructive"] = ann.DestructiveHint ?? false;
            }
        }
        else if (entry.Derived is { } def)
        {
            result["kind"] = def.AddOnId is null ? "api" : "addon:" + def.AddOnId;
            result["description"] = def.Description;
            result["http"] = $"{def.HttpMethod} {def.RouteTemplate}";
            result["inputSchema"] = JsonNode.Parse(EndpointMcpCatalog.ToProtocolTool(def).InputSchema.GetRawText());
            result["authorization"] = AuthorizationOf(def);
            result["readOnly"] = def.ReadOnly;
            result["destructive"] = def.Destructive;
        }
        result["call"] = "call_action { name, arguments, detail? }";
        return result;
    }

    private static string AuthorizationOf(McpToolDefinition def)
    {
        var marker = def.Description.IndexOf(" Requires ", StringComparison.Ordinal);
        var alt = def.Description.IndexOf(" Allowed roles:", StringComparison.Ordinal);
        var start = marker >= 0 ? marker : alt;
        var roles = start >= 0 ? def.Description[start..].Trim() : "No explicit role on the route.";
        return roles + " Enforced by the hotel HTTP pipeline with the caller's sign-in or PAT scopes, exactly as for the HTTP endpoint.";
    }

    // ---------- summary ----------

    /// <summary>
    /// Summary rules (detail=summary):
    /// - lists longer than 10 items keep the first 10 and report the total count;
    /// - strings longer than 300 characters are cut and marked with the original length;
    /// - objects keep all fields, but nested lists and strings follow the rules above;
    /// - if the result is still over 4000 characters, nested objects below depth 2 are replaced by their field names;
    /// - errors are returned unchanged.
    /// </summary>
    public static CallToolResult Summarize(CallToolResult result)
    {
        if (result.IsError == true)
            return result;

        JsonNode? payload = null;
        if (result.StructuredContent is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } structured)
            payload = JsonNode.Parse(structured.GetRawText());
        else
        {
            var text = string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text));
            if (LooksJson(text))
            {
                try { payload = JsonNode.Parse(text); } catch (JsonException) { payload = null; }
            }
            if (payload is null)
            {
                if (text.Length <= SummaryMaxChars)
                    return result;
                return TextResult(text[..SummaryMaxChars] + $"\n[summary: cut at {SummaryMaxChars} of {text.Length} characters; call again with detail=full]", false);
            }
        }

        var trimmed = false;
        var summary = Trim(payload, 0, ref trimmed);
        var json = summary?.ToJsonString(Json) ?? "null";
        if (json.Length > SummaryMaxChars)
        {
            summary = Trim(payload, 0, ref trimmed, collapseDepth: 2);
            json = summary?.ToJsonString(Json) ?? "null";
            trimmed = true;
        }
        if (json.Length > SummaryMaxChars)
        {
            json = json[..SummaryMaxChars];
            return TextResult(json + "\n[summary: cut; call again with detail=full]", false);
        }

        if (!trimmed)
            return result;

        var note = " [summary: trimmed; use detail=full for the complete result]";
        if (summary is JsonObject obj)
        {
            obj["_summary"] = "trimmed; use detail=full for the complete result";
            using var doc = JsonDocument.Parse(obj.ToJsonString(Json));
            return new CallToolResult
            {
                IsError = false,
                StructuredContent = doc.RootElement.Clone(),
                Content = [new TextContentBlock { Text = obj.ToJsonString(Json) }]
            };
        }

        return TextResult(json + note, false);
    }

    private static JsonNode? Trim(JsonNode? node, int depth, ref bool trimmed, int collapseDepth = int.MaxValue)
    {
        switch (node)
        {
            case JsonArray array:
            {
                var output = new JsonArray();
                var take = Math.Min(array.Count, SummaryListItems);
                for (var i = 0; i < take; i++)
                    output.Add(Trim(array[i]?.DeepClone(), depth + 1, ref trimmed, collapseDepth));
                if (array.Count > SummaryListItems)
                {
                    trimmed = true;
                    output.Add(new JsonObject { ["_more"] = array.Count - SummaryListItems, ["_total"] = array.Count });
                }
                return output;
            }
            case JsonObject obj:
            {
                if (depth > collapseDepth)
                {
                    trimmed = true;
                    return new JsonObject { ["_fields"] = string.Join(",", obj.Select(kv => kv.Key)) };
                }
                var output = new JsonObject();
                foreach (var (key, value) in obj)
                    output[key] = Trim(value?.DeepClone(), depth + 1, ref trimmed, collapseDepth);
                return output;
            }
            case JsonValue value when value.TryGetValue<string>(out var s) && s.Length > SummaryMaxStringChars:
                trimmed = true;
                return JsonValue.Create(s[..SummaryMaxStringChars] + $"...[{s.Length} chars]");
            default:
                return node?.DeepClone();
        }
    }

    // ---------- helpers ----------

    private static bool LooksJson(string text)
    {
        var t = text.TrimStart();
        return t.StartsWith('{') || t.StartsWith('[');
    }

    public static CallToolResult JsonResult(JsonObject obj)
    {
        using var doc = JsonDocument.Parse(obj.ToJsonString(Json));
        return new CallToolResult
        {
            IsError = false,
            StructuredContent = doc.RootElement.Clone(),
            Content = [new TextContentBlock { Text = obj.ToJsonString(Json) }]
        };
    }

    private static CallToolResult TextResult(string text, bool error) => new()
    {
        IsError = error,
        Content = [new TextContentBlock { Text = text }]
    };

    private static bool TryGet(IDictionary<string, JsonElement> args, string name, out JsonElement value)
    {
        if (args.TryGetValue(name, out value)) return true;
        foreach (var kv in args)
        {
            if (string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = kv.Value;
                return true;
            }
        }
        value = default;
        return false;
    }

    private static string? ArgString(IDictionary<string, JsonElement>? args, string name)
    {
        if (args is null || !TryGet(args, name, out var value)) return null;
        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? null : value.GetRawText();
    }
}
