using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HotelDruid.Performance;

static class ApiMeasure
{
    static readonly (string Entity, string Path)[] Entities =
    [
        ("Rooms", "/api/rooms"),
        ("Assets", "/api/assets"),
        ("Warehouses", "/api/warehouses"),
        ("Inventory", "/api/inventory"),
        ("Tariffs", "/api/tariffs"),
        ("Tariff assignments", "/api/tariff-assignments"),
        ("Tariff seasons", "/api/tariff-seasons"),
        ("Cash registers", "/api/cash-registers"),
        ("User groups", "/api/user-groups"),
        ("Users", "/api/users"),
        ("Settings", "/api/settings"),
        ("Guests", "/api/clients"),
        ("Years", "/api/years"),
        ("Periods", "/api/periods"),
        ("Extra costs", "/api/extra-costs"),
        ("Assignment rules", "/api/assignment-rules"),
        ("Stays", "/api/bookings"),
        ("Stay groups", "/api/stay-groups"),
        ("Stay charges", "/api/booking-costs"),
        ("Stay guests", "/api/booking-guests"),
        ("Cancelled stays", "/api/cancelled-bookings"),
        ("Expenses", "/api/expenses"),
        ("Point of sale", "/api/pos-sales"),
        ("Money history", "/api/money-history"),
        ("Messages", "/api/messages"),
        ("Contract templates", "/api/contract-templates"),
        ("Ledger accounts", "/api/ledger/accounts"),
        ("Ledger lines", "/api/ledger/lines?from=2016-01-01&to=2036-12-31"),
    ];

    public static async Task<List<LookupReport>> LookupAllAsync(HttpClient http, string baseUrl)
    {
        var results = new List<LookupReport>();
        foreach (var (entity, path) in Entities)
        {
            var result = await TimedGetAsync(http, baseUrl, entity, path);
            Console.WriteLine($"  {entity}: {result.Milliseconds} ms, {result.Count} records, HTTP {result.Status}");
            results.Add(result);
        }
        return results;
    }

    public static async Task<ChangeReport> ChangeRoomAsync(HttpClient http, string baseUrl, string? preferredHouse)
    {
        var list = await ReadArrayAsync(http, baseUrl + "/api/rooms");
        JsonObject? room = null;
        foreach (var item in list)
        {
            if (item is not JsonObject candidate)
                continue;
            var house = Text(candidate, "HouseNumber");
            if (preferredHouse is null || string.Equals(house, preferredHouse, StringComparison.OrdinalIgnoreCase))
            {
                room = candidate;
                break;
            }
        }
        room ??= list.OfType<JsonObject>().FirstOrDefault();
        if (room is null)
            return Failed("Room", "The desk returned no rooms.");
        return await PutAndReadAsync(http, baseUrl, "Room", room, "Comments", $"/api/rooms/{Uri.EscapeDataString(Text(room, "Id") ?? "")}", Text(room, "HouseNumber"));
    }

    public static async Task<ChangeReport> ChangeGuestAsync(HttpClient http, string baseUrl)
    {
        var today = DateTime.Today.ToString("yyyy-MM-dd");
        var list = await ReadArrayAsync(http, $"{baseUrl}/api/clients?from={today}&to={today}");
        if (list.Count == 0)
            list = await ReadArrayAsync(http, baseUrl + "/api/clients");
        var guest = list.OfType<JsonObject>().FirstOrDefault();
        if (guest is null)
            return Failed("Guest", "The desk returned no guests.");
        var id = Text(guest, "Id") ?? "";
        var full = await ReadObjectAsync(http, $"{baseUrl}/api/clients/{Uri.EscapeDataString(id)}");
        return await PutAndReadAsync(http, baseUrl, "Guest", full, "Notes", $"/api/clients/{Uri.EscapeDataString(id)}", null);
    }

    public static async Task<ChangeReport> ChangeStayAsync(HttpClient http, string baseUrl, string? preferredHouse, string? roomId)
    {
        var today = DateTime.Today;
        var from = today.AddDays(-7).ToString("yyyy-MM-dd");
        var to = today.AddDays(7).ToString("yyyy-MM-dd");
        var list = await ReadArrayAsync(http, $"{baseUrl}/api/bookings?from={from}&to={to}");
        JsonObject? stay = null;
        foreach (var item in list)
        {
            if (item is not JsonObject candidate)
                continue;
            if (roomId is not null && !string.Equals(Text(candidate, "RoomId"), roomId, StringComparison.Ordinal))
                continue;
            stay = candidate;
            break;
        }
        stay ??= list.OfType<JsonObject>().FirstOrDefault();
        if (stay is null)
            return Failed("Stay", "The desk returned no stays in the surrounding two weeks.");
        var id = Text(stay, "Id") ?? "";
        var year = stay["Year"]?.GetValue<int>() ?? 0;
        var full = await ReadObjectAsync(http, $"{baseUrl}/api/bookings/{year}/{Uri.EscapeDataString(id)}");
        var stayRoom = Text(full, "RoomId");
        var house = roomId is not null && string.Equals(stayRoom, roomId, StringComparison.Ordinal) ? preferredHouse : null;
        var changed = await PutAndReadAsync(http, baseUrl, "Stay", full, "Notes", $"/api/bookings/{year}/{Uri.EscapeDataString(id)}", house);
        changed.RoomId = Text(full, "RoomId");
        return changed;
    }

    public static async Task<PropagationReport> WaitForFieldAsync(HttpClient http, string baseUrl, string entity, string origin, string destination, string path, string field, string marker, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        string? error = null;
        while (clock.Elapsed < timeout)
        {
            try
            {
                using var response = await http.GetAsync(baseUrl + path);
                if (response.IsSuccessStatusCode)
                {
                    var node = JsonNode.Parse(await response.Content.ReadAsStringAsync()) as JsonObject;
                    if (string.Equals(Text(node, field), marker, StringComparison.Ordinal))
                    {
                        return new PropagationReport
                        {
                            Entity = entity,
                            Origin = origin,
                            Destination = destination,
                            Milliseconds = clock.ElapsedMilliseconds,
                            Validated = true
                        };
                    }
                }
                else
                {
                    error = "HTTP " + (int)response.StatusCode;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            await Task.Delay(TimeSpan.FromSeconds(1));
        }

        return new PropagationReport
        {
            Entity = entity,
            Origin = origin,
            Destination = destination,
            Milliseconds = clock.ElapsedMilliseconds,
            Validated = false,
            Error = error ?? "The change was not visible before the wait ended."
        };
    }

    public static async Task<int> GetStatusAsync(HttpClient http, string url)
    {
        using var response = await http.GetAsync(url);
        return (int)response.StatusCode;
    }

    public static async Task<(string Role, long Head, long Cursor, List<string> Houses)> LinkAsync(HttpClient http, string baseUrl)
    {
        var status = await ReadObjectAsync(http, baseUrl + "/api/link/status");
        var settings = await ReadObjectAsync(http, baseUrl + "/api/link/settings");
        var houses = new List<string>();
        if (settings["Houses"] is JsonArray array)
        {
            foreach (var house in array)
            {
                var name = house?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(name))
                    houses.Add(name);
            }
        }
        return (Text(status, "Role") ?? "off", Long(status, "Head"), Long(status, "Cursor"), houses);
    }

    public static async Task<List<JsonObject>> RoomsAsync(HttpClient http, string baseUrl)
    {
        var list = await ReadArrayAsync(http, baseUrl + "/api/rooms");
        return list.OfType<JsonObject>().ToList();
    }

    static async Task<ChangeReport> PutAndReadAsync(HttpClient http, string baseUrl, string entity, JsonObject document, string field, string path, string? house)
    {
        var id = Text(document, "Id") ?? "";
        var marker = "perf-" + Guid.NewGuid().ToString("N")[..12];
        document[field] = marker;
        var clock = Stopwatch.StartNew();
        using var response = await http.PutAsync(baseUrl + path, JsonContent(document));
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
        {
            clock.Stop();
        return new ChangeReport
        {
            Entity = entity,
            Id = id,
            Marker = marker,
            House = house,
            Milliseconds = clock.ElapsedMilliseconds,
            Error = "HTTP " + (int)response.StatusCode + " " + Trim(body)
        };
    }

        var again = await ReadObjectAsync(http, baseUrl + path);
        clock.Stop();
        var matched = string.Equals(Text(again, field), marker, StringComparison.Ordinal);
        return new ChangeReport
        {
            Entity = entity,
            Id = id,
            Marker = marker,
            House = house ?? Text(again, "HouseNumber"),
            Milliseconds = clock.ElapsedMilliseconds,
            Validated = matched,
            Error = matched ? null : "The following read did not return the saved value."
        };
    }

    static async Task<LookupReport> TimedGetAsync(HttpClient http, string baseUrl, string entity, string path)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            using var response = await http.GetAsync(baseUrl + path, HttpCompletionOption.ResponseHeadersRead);
            var count = 0;
            if (response.Content is not null)
            {
                await using var stream = await response.Content.ReadAsStreamAsync();
                count = await CountJsonAsync(stream);
            }
            clock.Stop();
            var status = (int)response.StatusCode;
            return new LookupReport
            {
                Entity = entity,
                Path = path,
                Status = status,
                Milliseconds = clock.ElapsedMilliseconds,
                Count = count,
                Error = response.IsSuccessStatusCode ? null : "HTTP " + status
            };
        }
        catch (Exception ex)
        {
            clock.Stop();
            return new LookupReport
            {
                Entity = entity,
                Path = path,
                Milliseconds = clock.ElapsedMilliseconds,
                Error = ex.Message
            };
        }
    }

    static async Task<int> CountJsonAsync(Stream stream)
    {
        var buffer = new byte[1024 * 1024];
        var readerState = new JsonReaderState(new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip });
        var started = false;
        var inArray = false;
        var depth = 0;
        var count = 0;
        var dataLength = 0;
        var isFinal = false;
        while (!isFinal)
        {
            if (dataLength == buffer.Length)
                Array.Resize(ref buffer, buffer.Length * 2);
            var read = await stream.ReadAsync(buffer.AsMemory(dataLength));
            if (read == 0)
                isFinal = true;
            dataLength += read;
            if (dataLength == 0)
                break;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, dataLength), isFinal, readerState);
            while (reader.Read())
            {
                var token = reader.TokenType;
                if (!started)
                {
                    started = true;
                    if (token == JsonTokenType.StartArray)
                    {
                        inArray = true;
                        continue;
                    }
                    return 1;
                }
                if (!inArray)
                    continue;
                if (token is JsonTokenType.StartObject or JsonTokenType.StartArray)
                {
                    if (depth == 0)
                        count++;
                    depth++;
                }
                else if (token is JsonTokenType.EndObject or JsonTokenType.EndArray)
                {
                    if (depth > 0)
                        depth--;
                }
                else if (depth == 0)
                {
                    count++;
                }
            }
            readerState = reader.CurrentState;
            var consumed = (int)reader.BytesConsumed;
            dataLength -= consumed;
            if (consumed > 0 && dataLength > 0)
                Buffer.BlockCopy(buffer, consumed, buffer, 0, dataLength);
        }
        return count;
    }

    static async Task<JsonArray> ReadArrayAsync(HttpClient http, string url)
    {
        using var response = await http.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GET {url} returned HTTP {(int)response.StatusCode}: {Trim(body)}");
        return JsonNode.Parse(body) as JsonArray ?? [];
    }

    static async Task<JsonObject> ReadObjectAsync(HttpClient http, string url)
    {
        using var response = await http.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"GET {url} returned HTTP {(int)response.StatusCode}: {Trim(body)}");
        return JsonNode.Parse(body) as JsonObject ?? [];
    }

    static StringContent JsonContent(JsonObject document)
        => new(document.ToJsonString(), Encoding.UTF8, "application/json");

    static string? Text(JsonObject? node, string name)
    {
        var value = node?[name];
        if (value is null)
            return null;
        try
        {
            return value.GetValue<string>();
        }
        catch (InvalidOperationException)
        {
            return value.ToJsonString();
        }
    }

    static long Long(JsonObject node, string name)
    {
        try
        {
            return node[name]?.GetValue<long>() ?? 0;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    static ChangeReport Failed(string entity, string error)
        => new() { Entity = entity, Error = error };

    static string Trim(string body)
        => body.Length <= 240 ? body : body[..240];
}
