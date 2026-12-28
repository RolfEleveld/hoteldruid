using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// One call to the configured model. Used when a person asks or when Setup tests the address.
/// </summary>
public sealed class AskClient
{
    public async Task<string> SayAsync(AskFile settings, string userText, CancellationToken cancellationToken)
    {
        if (!settings.Enabled)
            throw new InvalidOperationException("The question bar is off.");
        if (string.IsNullOrWhiteSpace(settings.BaseUrl) || string.IsNullOrWhiteSpace(settings.Model))
            throw new InvalidOperationException("The language model has no address or model name.");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (!string.IsNullOrEmpty(settings.ApiKey))
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);

        var system = "You are the front desk of this hotel. Reply in the same language as the question, in one sentence. You were not given the hotel's books on this call. Say the question was received and name what you would look up. Do not invent guest names, room numbers, or amounts.";
        var plan = await CompleteAsync(http, settings, Messages(system, userText), tools: false, cancellationToken);
        return plan.Reply ?? "";
    }

    /// <summary>
    /// One short call that may name a single read-only desk tool. Thinking stays off.
    /// </summary>
    public Task<AskPlan> PlanAsync(AskFile settings, string userText, DateOnly hotelToday, IReadOnlyList<AskMemoryTurn>? history, CancellationToken cancellationToken)
        => StepAsync(settings, Open(hotelToday, history, userText, null), cancellationToken);

    /// <summary>
    /// The chat so far. Hints name the open screen and the stay that was already read.
    /// A larger model uses the same hints and the same tools, and answers from what they return.
    /// </summary>
    public List<object> Open(DateOnly hotelToday, IReadOnlyList<AskMemoryTurn>? history, string userText, string? hints, string? language = null)
    {
        var yesterday = hotelToday.AddDays(-1).ToString("yyyy-MM-dd");
        var tomorrow = hotelToday.AddDays(1).ToString("yyyy-MM-dd");
        var clerkLanguage = AskLanguage.DisplayName(AskLanguage.Resolve(language, userText));
        var system = $"Today at this hotel is {hotelToday:yyyy-MM-dd}. Yesterday is {yesterday}. Tomorrow is {tomorrow}. "
            + "You stand beside the clerk. You choose the steps and call the tools. Read before you answer. "
            + "A question does not change the hotel. When the clerk tells you to do a step, call the tool. "
            + "The rows a tool returns are the hotel object. Reply in the clerk's language, in one or two sentences, and name the screen those rows open, so the clerk can correct the object or do the step there. "
            + "The clerk's language is " + clerkLanguage + ". "
            + "Use only a guest, a room, a date, or an amount that a tool returned or that the clerk typed. "
            + "Total due is the whole stay, room and extras, minus payments and the deposit already taken against the rate. It is 0 when those cover the stay. That deposit is not collected again. "
            + "What to attend to is today's arrivals, who is in house, and who leaves: call read_desk and do not change those stays. "
            + "When no stay is open and more than one guest matches, name each stay and ask which one. "
            + "After a check-in, the arrival form is the clerk's screen. If the guests on that form are not the number expected, say the stay is checked in and the form still needs those guests. The clerk fills the form. "
            + "A stay with no price is saved and is not a finished reservation. Do not take money on it. "
            + (string.IsNullOrWhiteSpace(hints) ? "" : hints.Trim());
        return Transcript(system, history, userText).ToList();
    }

    public async Task<AskPlan> StepAsync(AskFile settings, IList<object> messages, CancellationToken cancellationToken)
    {
        if (!settings.Enabled)
            throw new InvalidOperationException("The question bar is off.");
        if (string.IsNullOrWhiteSpace(settings.BaseUrl) || string.IsNullOrWhiteSpace(settings.Model))
            throw new InvalidOperationException("The language model has no address or model name.");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (!string.IsNullOrEmpty(settings.ApiKey))
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", settings.ApiKey);
        return await CompleteAsync(http, settings, messages.ToArray(), tools: true, cancellationToken);
    }

    public static void PushTool(List<object> messages, AskPlan plan, string result)
    {
        var id = string.IsNullOrWhiteSpace(plan.CallId) ? "call" : plan.CallId;
        var spoken = result.Length <= 1500 ? result : result[..1500];
        messages.Add(new Dictionary<string, object?>
        {
            ["role"] = "assistant",
            ["content"] = string.IsNullOrWhiteSpace(plan.Reply) ? "" : plan.Reply,
            ["tool_calls"] = new object[]
            {
                new Dictionary<string, object?>
                {
                    ["id"] = id,
                    ["type"] = "function",
                    ["function"] = new Dictionary<string, object?>
                    {
                        ["name"] = plan.Tool,
                        ["arguments"] = string.IsNullOrWhiteSpace(plan.Arguments) ? "{}" : plan.Arguments
                    }
                }
            }
        });
        messages.Add(new Dictionary<string, string>
        {
            ["role"] = "tool",
            ["tool_call_id"] = id,
            ["content"] = spoken
        });
    }

    public async Task ProbeAsync(AskFile settings, CancellationToken cancellationToken)
    {
        var probe = new AskFile
        {
            Enabled = true,
            Where = settings.Where,
            Interface = settings.Interface,
            BaseUrl = settings.BaseUrl,
            Model = settings.Model,
            ApiKey = settings.ApiKey
        };
        var reply = await SayAsync(probe, "Reply with the single word ready.", cancellationToken);
        if (string.IsNullOrWhiteSpace(reply))
            throw new InvalidOperationException("The model returned an empty reply.");
    }

    private static async Task<AskPlan> CompleteAsync(HttpClient http, AskFile settings, object[] messages, bool tools, CancellationToken cancellationToken)
    {
        if (string.Equals(settings.Interface, AskInterface.Ollama, StringComparison.Ordinal))
            return await OllamaAsync(http, settings, messages, tools, cancellationToken);
        return await OpenAiAsync(http, settings, messages, tools, cancellationToken);
    }

    private static async Task<AskPlan> OpenAiAsync(HttpClient http, AskFile settings, object[] messages, bool tools, CancellationToken cancellationToken)
    {
        var url = settings.BaseUrl.TrimEnd('/');
        if (!url.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase))
            url += url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? "/chat/completions" : "/v1/chat/completions";

        var withFlag = Payload(settings.Model, messages, thinkingOff: true, tools);
        using var response = await http.PostAsync(url, Json(withFlag), cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest && RejectsThinkingFlag(body))
        {
            using var plain = await http.PostAsync(url, Json(Payload(settings.Model, messages, thinkingOff: false, tools)), cancellationToken);
            body = await plain.Content.ReadAsStringAsync(cancellationToken);
            if (!plain.IsSuccessStatusCode)
                throw new InvalidOperationException(Trim(body, (int)plain.StatusCode));
        }
        else if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(Trim(body, (int)response.StatusCode));
        }

        using var document = JsonDocument.Parse(body);
        return ReadMessage(document.RootElement.GetProperty("choices")[0].GetProperty("message"));
    }

    private static async Task<AskPlan> OllamaAsync(HttpClient http, AskFile settings, object[] messages, bool tools, CancellationToken cancellationToken)
    {
        var url = settings.BaseUrl.TrimEnd('/') + "/api/chat";
        var payload = new Dictionary<string, object?>
        {
            ["model"] = settings.Model,
            ["stream"] = false,
            ["think"] = false,
            ["messages"] = messages
        };
        if (tools)
            payload["tools"] = ToolList();
        using var response = await http.PostAsync(url, Json(payload), cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(Trim(body, (int)response.StatusCode));
        using var document = JsonDocument.Parse(body);
        return ReadMessage(document.RootElement.GetProperty("message"));
    }

    private static AskPlan ReadMessage(JsonElement message)
    {
        var reply = message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String
            ? content.GetString()?.Trim()
            : null;
        if (string.IsNullOrWhiteSpace(reply))
            reply = null;
        if (!message.TryGetProperty("tool_calls", out var calls) || calls.ValueKind != JsonValueKind.Array || calls.GetArrayLength() == 0)
            return new AskPlan(reply, null, null, null);

        var call = calls[0];
        var callId = call.TryGetProperty("id", out var id) ? id.GetString() : null;
        var function = call.TryGetProperty("function", out var fn) ? fn : call;
        var name = function.TryGetProperty("name", out var toolName) ? toolName.GetString() : null;
        string? arguments = null;
        if (function.TryGetProperty("arguments", out var args))
        {
            arguments = args.ValueKind == JsonValueKind.String ? args.GetString() : args.GetRawText();
        }
        return new AskPlan(reply, string.IsNullOrWhiteSpace(name) ? null : name, arguments, callId);
    }

    private static object[] Messages(string system, string userText) =>
        Transcript(system, null, userText);

    /// <summary>
    /// Earlier turns stay in the chat, so a later question can name a guest the hotel already showed.
    /// </summary>
    private static object[] Transcript(string system, IReadOnlyList<AskMemoryTurn>? history, string userText)
    {
        var messages = new List<object>
        {
            new Dictionary<string, string> { ["role"] = "system", ["content"] = system }
        };
        if (history is not null)
        {
            foreach (var turn in history.TakeLast(6))
            {
                if (string.IsNullOrWhiteSpace(turn.Question))
                    continue;
                messages.Add(new Dictionary<string, string> { ["role"] = "user", ["content"] = turn.Question.Trim() });
                var spoken = Spoken(turn);
                if (!string.IsNullOrWhiteSpace(spoken))
                    messages.Add(new Dictionary<string, string> { ["role"] = "assistant", ["content"] = spoken });
            }
        }

        messages.Add(new Dictionary<string, string> { ["role"] = "user", ["content"] = userText });
        return messages.ToArray();
    }

    private static string Spoken(AskMemoryTurn turn)
    {
        var reply = turn.Reply?.Trim();
        if (reply is { Length: > 240 })
            reply = reply[..240];
        var lines = (turn.Lines ?? []).Where(line => !string.IsNullOrWhiteSpace(line)).Take(8).ToList();
        if (lines.Count == 0)
            return reply ?? "";
        var body = string.Join("\n", lines);
        return string.IsNullOrWhiteSpace(reply) ? body : reply + "\n" + body;
    }

    /// <summary>
    /// Thinking is off. A fixed hotel tool list needs a tool name and its fields,
    /// and a thinking trace comes back outside the answer field.
    /// </summary>
    private static Dictionary<string, object?> Payload(string model, object[] messages, bool thinkingOff, bool tools)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["temperature"] = 0,
            ["stream"] = false,
            ["messages"] = messages
        };
        if (tools)
        {
            payload["tools"] = ToolList();
            payload["max_tokens"] = 180;
        }
        if (thinkingOff)
        {
            payload["think"] = false;
            payload["chat_template_kwargs"] = new Dictionary<string, object> { ["enable_thinking"] = false };
        }
        return payload;
    }

    private static object[] ToolList() =>
    [
        Tool("read_desk", "Read arrivals, who is in house, or departures. Omit the date for today.",
            Field("date", "yyyy-MM-dd. Omit for today."),
            Field("list", "arrivals, stays, or departures.")),
        Tool("search_hotel", "Find a guest, a room, or a booking by surname or room name.",
            Field("query", "Surname, room name, or booking number.")),
        Tool("find_availability", "List rooms free from arrival to departure.",
            Field("arrival", "Arrival yyyy-MM-dd."),
            Field("departure", "Departure yyyy-MM-dd."),
            Field("room", "Optional room name.")),
        Tool("read_booking", "Read one stay: dates, room, guest, and price.",
            Field("bookingId", "Booking id from an earlier row.")),
        Tool("read_booking_account", "Read charges, payments, deposits, and the amount due for one stay.",
            Field("bookingId", "Booking id from an earlier row.")),
        Tool("take_payment", "Record a payment or a deposit the clerk told you to record. A question about whether money covers a stay is read_booking_account, not this tool.",
            Field("bookingId", "Booking id from the open stay or from a row you read."),
            Field("amount", "The amount the clerk typed, without the currency symbol."),
            Field("kind", "payment or deposit."),
            Field("method", "How it was taken, such as cash or AMEX."),
            Field("reference", "Confirmation code the clerk typed. Required for a card or a transfer.")),
        Tool("check_in", "Check in the stay the clerk told you to check in. The guest count is the number expected on the stay unless the clerk names a different number.",
            Field("bookingId", "Booking id from the open stay or from a row you read."),
            Field("arrival", "Actual arrival yyyy-MM-dd from the stay."),
            Field("guestCount", "People who arrived. Omit this to use the number expected on the stay.")),
        Tool("check_out", "Check out the stay the clerk told you to check out.",
            Field("bookingId", "Booking id from the open stay or from a row you read."),
            Field("departure", "Actual departure yyyy-MM-dd from the stay.")),
        Tool("issue_document", "Issue the invoice, receipt, or confirmation the clerk asked for. This does not send it.",
            Field("bookingId", "Booking id from the open stay or from a row you read."),
            Field("documentType", "invoice, receipt, or confirmation.")),
        Tool("read_guest", "Read one guest record.",
            Field("guestId", "Guest id.")),
        Tool("read_ledger", "Read ledger lines between two dates, or for one booking.",
            Field("from", "From yyyy-MM-dd."),
            Field("to", "To yyyy-MM-dd."),
            Field("bookingId", "Optional booking id.")),
        Tool("read_night", "Read whether a business day is signed, and its figures. Does not sign the day.",
            Field("date", "yyyy-MM-dd.")),
        Tool("read_report", "Read a desk report: arrivals, in-house, departures, cashier, or balances.",
            Field("key", "arrivals, in-house, departures, cashier, or balances."),
            Field("date", "yyyy-MM-dd. Omit for today.")),
        Tool("read_registration", "Read guest-file gaps for a date.",
            Field("date", "yyyy-MM-dd. Omit for today."))
    ];

    private static Dictionary<string, object> Field(string name, string description) => new()
    {
        ["name"] = name,
        ["type"] = "string",
        ["description"] = description
    };

    private static Dictionary<string, object> Tool(string name, string description, params Dictionary<string, object>[] fields)
    {
        var properties = new Dictionary<string, object>();
        foreach (var field in fields)
            properties[(string)field["name"]] = new Dictionary<string, string>
            {
                ["type"] = "string",
                ["description"] = (string)field["description"]
            };
        return new Dictionary<string, object>
        {
            ["type"] = "function",
            ["function"] = new Dictionary<string, object>
            {
                ["name"] = name,
                ["description"] = description,
                ["parameters"] = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = properties
                }
            }
        };
    }

    private static JsonContent Json(Dictionary<string, object?> payload) =>
        JsonContent.Create(payload, options: new JsonSerializerOptions { PropertyNamingPolicy = null });

    private static bool RejectsThinkingFlag(string body)
    {
        var text = body.ToLowerInvariant();
        return text.Contains("think") || text.Contains("chat_template_kwargs") || text.Contains("enable_thinking") || text.Contains("unknown");
    }

    private static string Trim(string body, int status)
    {
        var text = string.IsNullOrWhiteSpace(body) ? $"The model returned {status}." : body.Trim();
        return text.Length <= 400 ? text : text[..400];
    }
}

public sealed record AskPlan(string? Reply, string? Tool, string? Arguments, string? CallId);
