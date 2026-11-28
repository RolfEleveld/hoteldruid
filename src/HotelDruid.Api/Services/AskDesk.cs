using System.Text.Json;
using System.Text.Json.Nodes;
using HotelDruid.Mcp;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// One question from the bar. The model may read the hotel, then record a payment or a deposit the clerk asked for.
/// A sentence with no hotel record is not shown. Refunds, cancellations, and the night close stay outside the bar.
/// </summary>
public sealed class AskDesk(AskClient client, HotelClient hotel)
{
    private static readonly HashSet<string> Allowed = new(StringComparer.Ordinal)
    {
        "read_desk",
        "search_hotel",
        "find_availability",
        "read_booking",
        "read_booking_account",
        "take_payment",
        "read_guest",
        "read_ledger",
        "read_night",
        "read_report",
        "read_registration"
    };

    public async Task<AskQueryResult> AnswerAsync(AskFile settings, string text, IReadOnlyList<AskMemoryTurn>? history, CancellationToken cancellationToken)
    {
        var today = await hotel.TodayAsync(cancellationToken);
        var asked = AskedDay(text, today);
        var order = ReadMoneyOrder(text);
        var acted = await PerformClerkAsync(order, text, today, cancellationToken);
        if (acted is not null)
            return acted;
        var named = await OneStayAsync(text, cancellationToken);
        if (named is not null)
            return named;
        var messages = client.Open(today, history, text);
        var sections = new List<AskResultSection>();
        string? hotelLine = null;
        string? moneyReply = null;
        var moneyDone = false;
        var refusedChange = false;
        for (var round = 0; round < 3; round++)
        {
            var plan = await client.StepAsync(settings, messages, cancellationToken);
            if (string.IsNullOrWhiteSpace(plan.Tool))
                plan = NarratedTool(plan, text);
            if (round == 0 && order is null && ListQuestion(text) && plan.Tool is not "read_desk")
                plan = new AskPlan(null, "read_desk", null, plan.CallId);
            if (string.IsNullOrWhiteSpace(plan.Tool))
                break;
            if (!Allowed.Contains(plan.Tool))
            {
                refusedChange = true;
                AskClient.PushTool(messages, plan, "The question bar does not change the hotel. Nothing was recorded.");
                continue;
            }

            var arguments = ArgumentsFor(plan.Tool, plan.Arguments, text);
            if (order is not null && plan.Tool == "take_payment")
            {
                var attempt = await RecordMoneyAsync(order.Value, Text(arguments, "bookingId"), text, plan, messages, cancellationToken);
                moneyReply = attempt.Reply;
                if (attempt.Done)
                {
                    sections.Clear();
                    sections.AddRange(attempt.Sections);
                    moneyDone = true;
                    break;
                }

                if (attempt.Stop)
                    break;
                continue;
            }

            if (plan.Tool == "read_desk" && asked is not null && asked.Value != today)
            {
                var dated = await DatedDeskAsync(asked.Value, DeskList(text) ?? DeskList(Text(arguments, "list")), cancellationToken);
                sections.AddRange(dated.Sections);
                hotelLine = dated.Reply ?? hotelLine;
                AskClient.PushTool(messages, plan, dated.Sections.Count == 0 ? "Nothing is on that list." : string.Join("\n", dated.Sections.SelectMany(section => section.Rows.Select(row => section.Title + " " + row.Label + " " + row.Detail))));
                break;
            }

            if (plan.Tool == "read_desk" && Text(arguments, "date") is null)
            {
                var day = await ClerkDayAsync(text, null, cancellationToken);
                sections.AddRange(day.Sections);
                hotelLine = day.Reply ?? hotelLine;
                AskClient.PushTool(messages, plan, day.Sections.Count == 0 ? "Nothing is on that list." : string.Join("\n", day.Sections.SelectMany(section => section.Rows.Select(row => section.Title + " " + row.Label + " " + row.Detail))));
                break;
            }

            var reply = await RunAsync(plan.Tool, arguments, cancellationToken);
            var shown = Present(plan.Tool, reply);
            sections.AddRange(shown.Sections);
            if (shown.Sections.Count == 0 && !string.IsNullOrWhiteSpace(shown.Reply))
                hotelLine = shown.Reply;
            var recorded = reply.Summary;
            if (reply.Data is not null)
            {
                var raw = reply.Data.ToJsonString();
                if (raw.Length > 800)
                    raw = raw[..800];
                recorded = reply.Summary + "\n" + raw;
            }
            AskClient.PushTool(messages, plan, string.IsNullOrWhiteSpace(recorded) ? "No record." : recorded);
        }

        if (order is not null && !moneyDone)
            return new AskQueryResult { Reply = moneyReply ?? "Nothing was recorded." };
        if (moneyDone)
            return new AskQueryResult { Reply = moneyReply, Sections = sections.Take(4).ToList() };
        if (sections.Count > 0)
            return new AskQueryResult { Sections = sections.Take(4).ToList() };
        if (!string.IsNullOrWhiteSpace(hotelLine))
            return new AskQueryResult { Reply = hotelLine };
        if (refusedChange)
            return new AskQueryResult { Reply = "The bar does not change the hotel. Nothing was recorded." };
        return new AskQueryResult { Reply = "The hotel has no record for that." };
    }

    /// <summary>
    /// The same arrivals, stays, and departures the home page shows, each opened by the stay address.
    /// </summary>
    private async Task<AskQueryResult> ClerkDayAsync(string text, string? list, CancellationToken cancellationToken)
    {
        var names = await BookingView.RoomNamesAsync(hotel, cancellationToken);
        var arrivals = await StaySection("Arrivals", "/bookings?view=arrivals&lookAheadDays=0", "api/bookings/arrivals?lookAheadDays=0", names, cancellationToken);
        var stays = await StaySection("Stays", "/bookings?view=stays", "api/bookings/stays", names, cancellationToken);
        var departures = await StaySection("Departures", "/bookings?view=departures", "api/bookings/departures", names, cancellationToken);
        var focus = DeskList(list) ?? DeskList(text);
        AskResultSection[] chosen = focus switch
        {
            "arrivals" => [arrivals],
            "stays" => [stays],
            "departures" => [departures],
            _ => [arrivals, stays, departures]
        };
        var sections = chosen.Where(section => section.Rows.Count > 0).ToList();
        return new AskQueryResult
        {
            Reply = sections.Count == 0 ? "Nothing is on that list." : null,
            Sections = sections
        };
    }

    /// <summary>
    /// A booking id plus a money question is the stay account. The model is not asked,
    /// because a sentence that names a tool is not a tool call.
    /// </summary>
    private async Task<AskQueryResult?> AccountIfNamedAsync(string text, IReadOnlyList<AskMemoryTurn>? history, CancellationToken cancellationToken)
    {
        if (!AsksAboutMoney(text))
            return null;
        var id = BookingId(text) ?? RememberedIds(text, history).LastOrDefault() ?? LatestStayId(text, history);
        if (id is null)
            return null;
        var reply = await new FinanceTools(hotel).Account(id, cancellationToken);
        return PresentAccount(id, reply);
    }

    /// <summary>
    /// "This stay" is the booking the desk showed most recently.
    /// </summary>
    private static string? LatestStayId(string text, IReadOnlyList<AskMemoryTurn>? history)
    {
        if (history is null)
            return null;
        var pointed = text.Contains("this", StringComparison.OrdinalIgnoreCase)
            || text.Contains("that", StringComparison.OrdinalIgnoreCase)
            || text.Contains("the stay", StringComparison.OrdinalIgnoreCase)
            || text.Contains("esta", StringComparison.OrdinalIgnoreCase)
            || text.Contains("questa", StringComparison.OrdinalIgnoreCase);
        foreach (var turn in history.Reverse())
        {
            var ids = (turn.Lines ?? []).Select(IdInLine).Where(id => id is not null).Distinct(StringComparer.Ordinal).ToList();
            if (ids.Count == 0)
                continue;
            if (ids.Count == 1 || pointed)
                return ids[^1];
            return null;
        }
        return null;
    }

    private static bool AsksAboutMoney(string text)
    {
        var value = text.ToLowerInvariant();
        return value.Contains("due") || value.Contains("payment") || value.Contains("balance")
            || value.Contains("paid") || value.Contains("refund") || value.Contains("eur")
            || value.Contains('€') || value.Contains("account") || value.Contains("charge")
            || value.Contains("financ") || value.Contains("ledger") || value.Contains("invoice")
            || value.Contains("debe") || value.Contains("pago") || value.Contains("saldo");
    }

    private static string? BookingId(string text)
    {
        foreach (var token in text.Split([' ', '?', ',', '.', ':', ';', '"', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            var value = token.Trim();
            if (value.Length is >= 20 and <= 32 && value.All(char.IsLetterOrDigit))
                return value;
        }
        return null;
    }

    /// <summary>A reply that only promises a tool call is turned into that call.</summary>
    private static AskPlan NarratedTool(AskPlan plan, string text)
    {
        var reply = plan.Reply ?? "";
        var named = Allowed.FirstOrDefault(tool => reply.Contains(tool, StringComparison.OrdinalIgnoreCase));
        if (named is null)
            return plan;
        var id = BookingId(text);
        var arguments = named == "read_booking_account" && id is not null
            ? "{\"bookingId\":\"" + id + "\"}"
            : named == "search_hotel"
                ? "{\"query\":\"" + (id ?? "") + "\"}"
                : null;
        return new AskPlan(null, named, arguments, null);
    }

    private static AskQueryResult PresentAccount(string bookingId, HotelReply reply)
    {
        if (!reply.Ok || reply.Data?["account"] is not JsonObject account)
            return new AskQueryResult { Reply = reply.Summary };

        var currency = account["Currency"]?.ToString();
        if (string.IsNullOrWhiteSpace(currency))
            currency = "EUR";
        string Figure(string name) => currency + " " + (account[name]?.ToString() ?? "0");
        decimal Read(string name) => account[name] is not null && decimal.TryParse(account[name]!.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amount) ? amount : 0;
        var href = "/booking-finance?selectedId=" + Uri.EscapeDataString(bookingId) + "&year=" + (account["Year"]?.ToString() ?? "");
        var balance = new AskResultSection
        {
            Title = "Balance",
            Href = href,
            Rows =
            [
                new AskResultRow { Label = "Room", Detail = Figure("StayTotal"), Href = href },
                new AskResultRow { Label = "Extras", Detail = Figure("ExtraTotal"), Href = href },
                new AskResultRow { Label = "Charges", Detail = Figure("ChargesTotal"), Href = href },
                new AskResultRow { Label = "Payments", Detail = Figure("PaymentsTotal"), Href = href },
                new AskResultRow { Label = "Refunds", Detail = Figure("RefundsTotal"), Href = href },
                new AskResultRow { Label = "Deposits held", Detail = Figure("DepositsHeld"), Href = href },
                new AskResultRow { Label = "Amount due", Detail = Figure("TotalDue"), Href = href }
            ]
        };
        var payments = new AskResultSection { Title = "History", Href = href };
        if (reply.Data["movements"] is JsonArray movements)
        {
            foreach (var movement in movements)
            {
                var type = movement?["Type"]?.ToString() ?? "";
                var when = movement?["Timestamp"]?.ToString();
                if (DateTime.TryParse(when, out var parsed))
                    when = parsed.ToString("yyyy-MM-dd HH:mm");
                var description = movement?["Description"]?.ToString();
                var who = movement?["CreatedBy"]?.ToString();
                payments.Rows.Add(new AskResultRow
                {
                    Label = string.IsNullOrWhiteSpace(description) ? MovementName(type) : description,
                    Detail = string.Join(" · ", new[] { when, MovementName(type), currency + " " + movement?["Amount"], movement?["Method"]?.ToString(), movement?["Reference"]?.ToString(), who }.Where(part => !string.IsNullOrWhiteSpace(part))),
                    Href = href
                });
            }
        }

        var still = Math.Max(0, Read("TotalDue") - Read("DepositsHeld"));
        var sections = payments.Rows.Count == 0 ? new List<AskResultSection> { balance } : new List<AskResultSection> { balance, payments };
        return new AskQueryResult
        {
            Reply = $"Still to collect is {currency} {still.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}. The guest ledger is {Figure("TotalDue")}. Payments of {Figure("PaymentsTotal")} reduce it and refunds of {Figure("RefundsTotal")} increase it. Deposits held of {Figure("DepositsHeld")} are not collected again. Room revenue is {Figure("StayTotal")} and extras are {Figure("ExtraTotal")}.",
            Sections = sections
        };
    }

    /// <summary>
    /// A later question that names someone from the browser cache opens that stay.
    /// </summary>
    private async Task<AskQueryResult?> RememberedGuestAsync(string text, IReadOnlyList<AskMemoryTurn>? history, CancellationToken cancellationToken)
    {
        var ids = RememberedIds(text, history);
        if (ids.Count == 0)
            return null;
        var names = await BookingView.RoomNamesAsync(hotel, cancellationToken);
        var section = new AskResultSection { Title = "Stay" };
        foreach (var id in ids.Take(4))
        {
            var booking = await hotel.GetAsync("api/bookings/by-id/" + Uri.EscapeDataString(id), cancellationToken);
            if (booking is null)
                continue;
            var arrival = HotelClient.JsonText(booking.Value, "ArrivalDate");
            var departure = HotelClient.JsonText(booking.Value, "DepartureDate");
            var roomId = HotelClient.JsonText(booking.Value, "RoomId");
            var room = roomId is not null && names.TryGetValue(roomId, out var roomName) ? roomName : roomId;
            var guest = await ClerkNameAsync(HotelClient.JsonText(booking.Value, "ClientId"), cancellationToken);
            section.Rows.Add(new AskResultRow
            {
                Label = guest,
                Detail = string.Join(" · ", new[]
                {
                    string.IsNullOrWhiteSpace(arrival) ? null : "arrives " + arrival,
                    string.IsNullOrWhiteSpace(departure) ? null : "leaves " + departure,
                    room
                }.Where(part => !string.IsNullOrWhiteSpace(part))),
                Href = "/bookings?selectedId=" + Uri.EscapeDataString(id) + "&edit=true"
            });
        }
        return section.Rows.Count == 0 ? null : new AskQueryResult { Sections = [section] };
    }

    private static readonly HashSet<string> RememberedStop = new(StringComparer.OrdinalIgnoreCase)
    {
        "when", "will", "what", "where", "which", "check", "today", "guest", "room", "stay",
        "booking", "there", "this", "that", "from", "with", "have", "does", "about", "their",
        "arrive", "arriving", "leave", "leaves", "depart", "departure"
    };

    private static List<string> RememberedIds(string text, IReadOnlyList<AskMemoryTurn>? history)
    {
        if (history is null || history.Count == 0)
            return [];
        var words = text.Split([' ', '?', ',', '.', ':', ';', '"', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
            .Where(word => word.Length >= 4 && !RememberedStop.Contains(word))
            .Select(word => word.ToLowerInvariant())
            .ToHashSet();
        if (words.Count == 0)
            return [];
        var ids = new List<string>();
        foreach (var turn in history.TakeLast(6))
        {
            foreach (var line in turn.Lines ?? [])
            {
                var id = IdInLine(line);
                if (id is null || ids.Contains(id, StringComparer.Ordinal))
                    continue;
                var marker = line.LastIndexOf("booking ", StringComparison.OrdinalIgnoreCase);
                var name = marker > 0 ? line[..marker] : line;
                var named = name.Split([' ', ',', '·', '.'], StringSplitOptions.RemoveEmptyEntries)
                    .Any(word => word.Length >= 4 && words.Contains(word.ToLowerInvariant()));
                if (named)
                    ids.Add(id);
            }
        }
        return ids;
    }

    private static string? IdInLine(string line)
    {
        const string marker = "booking ";
        var start = line.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
            return null;
        var value = line[(start + marker.Length)..].Trim();
        var cut = value.IndexOf(' ');
        if (cut >= 0)
            value = value[..cut];
        return value.Length is >= 20 and <= 32 && value.All(char.IsLetterOrDigit) ? value : null;
    }

    private static string MovementName(string type) => type switch
    {
        "payment" => "Payment",
        "deposit" => "Deposit",
        "refund" => "Refund",
        "extra_charge" => "Extra charge",
        _ => string.IsNullOrWhiteSpace(type) ? "Entry" : type.Replace('_', ' ')
    };

    private static string? DeskList(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var value = text.ToLowerInvariant();
        if (value.Contains("arriv") || value.Contains("lleg") || value.Contains("arriva"))
            return "arrivals";
        if (value.Contains("stay") || value.Contains("in house") || value.Contains("in-house") || value.Contains("alojad") || value.Contains("in casa") || value.Contains("soggiorn"))
            return "stays";
        if (value.Contains("depart") || value.Contains("leav") || value.Contains("salida") || value.Contains("sale") || value.Contains("partenz") || value.Contains("parte") || value.Contains("check out") || value.Contains("checkout"))
            return "departures";
        return null;
    }

    private async Task<AskResultSection> StaySection(string title, string href, string path, IReadOnlyDictionary<string, string> roomNames, CancellationToken cancellationToken)
    {
        var section = new AskResultSection { Title = title, Href = href };
        foreach (var stay in await hotel.ArrayAsync(path, cancellationToken))
        {
            if (section.Rows.Count >= 8)
                break;
            var id = HotelClient.JsonText(stay, "Id");
            if (string.IsNullOrWhiteSpace(id))
                continue;
            var roomId = HotelClient.JsonText(stay, "RoomId");
            var room = roomId is not null && roomNames.TryGetValue(roomId, out var roomName) ? roomName : roomId;
            var guest = await ClerkNameAsync(HotelClient.JsonText(stay, "ClientId"), cancellationToken);
            var arrival = HotelClient.JsonText(stay, "ArrivalDate");
            section.Rows.Add(new AskResultRow
            {
                Label = string.IsNullOrWhiteSpace(guest) ? "Guest" : guest,
                Detail = string.IsNullOrWhiteSpace(room) ? arrival : string.IsNullOrWhiteSpace(arrival) ? room : $"{arrival} · {room}",
                Href = "/bookings?selectedId=" + Uri.EscapeDataString(id) + "&edit=true"
            });
        }
        return section;
    }

    private async Task<string> ClerkNameAsync(string? guestId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(guestId))
            return "Guest";
        var guest = await hotel.GetAsync("api/clients/" + Uri.EscapeDataString(guestId), cancellationToken);
        if (guest is null)
            return "Guest";
        var last = HotelClient.JsonText(guest.Value, "LastName");
        var first = HotelClient.JsonText(guest.Value, "FirstName");
        if (!string.IsNullOrWhiteSpace(last) && !string.IsNullOrWhiteSpace(first))
            return last + ", " + first;
        return last ?? first ?? "Guest";
    }

    private async Task<HotelReply> RunAsync(string tool, JsonElement arguments, CancellationToken cancellationToken)
    {
        var tools = new DiscoveryTools(hotel);
        return tool switch
        {
            "read_desk" => await tools.ReadDesk(Text(arguments, "date"), cancellationToken),
            "search_hotel" => await tools.Search(Text(arguments, "query") ?? "", Year(arguments), cancellationToken),
            "find_availability" => await tools.FindAvailability(
                Text(arguments, "arrival") ?? "",
                Text(arguments, "departure") ?? "",
                1,
                Text(arguments, "room"),
                cancellationToken),
            "read_booking" => await new ReservationTools(hotel).Read(Text(arguments, "bookingId") ?? "", cancellationToken),
            "read_booking_account" => await new FinanceTools(hotel).Account(Text(arguments, "bookingId") ?? "", cancellationToken),
            "take_payment" => await new FinanceTools(hotel).Pay(
                Text(arguments, "bookingId") ?? "",
                Amount(arguments),
                Text(arguments, "kind"),
                Text(arguments, "description"),
                Text(arguments, "person"),
                Text(arguments, "method"),
                Text(arguments, "reference"),
                cancellationToken),
            "read_guest" => await new GuestTools(hotel).Read(Text(arguments, "guestId") ?? "", cancellationToken),
            "read_ledger" => await new FinanceTools(hotel).Ledger(Text(arguments, "from") ?? "", Text(arguments, "to") ?? "", Text(arguments, "bookingId"), cancellationToken),
            "read_night" => await new AdminTools(hotel).Night(Text(arguments, "date") ?? "", cancellationToken),
            "read_report" => await new AdminTools(hotel).Report(Text(arguments, "key") ?? "", Text(arguments, "date"), cancellationToken),
            "read_registration" => await new AdminTools(hotel).Registration(Text(arguments, "date"), cancellationToken),
            _ => new HotelReply(false, "That action is not available from the question bar.")
        };
    }

    private readonly record struct MoneyAttempt(bool Done, bool Stop, string Reply, IReadOnlyList<AskResultSection> Sections);

    private readonly record struct MoneyOrder(decimal Amount, string Kind, string? Method, string? Reference);

    private async Task<MoneyAttempt> RecordMoneyAsync(MoneyOrder order, string? bookingId, string text, AskPlan plan, List<object> messages, CancellationToken cancellationToken)
    {
        if (order.Kind == "refund")
            return new MoneyAttempt(false, true, "Nothing was recorded. A refund is not taken from the question bar.", []);
        if (order.Kind is not ("payment" or "deposit") || order.Amount <= 0)
            return new MoneyAttempt(false, true, "Nothing was recorded. Say the amount and whether it is a payment or a deposit.", []);
        if (string.IsNullOrWhiteSpace(bookingId))
        {
            AskClient.PushTool(messages, plan, "Nothing was recorded yet. Pass the booking id of the named guest.");
            return new MoneyAttempt(false, false, "Nothing was recorded. The stay was not identified.", []);
        }

        var guest = await GuestLabelAsync(bookingId, cancellationToken);
        if (guest is null)
            return new MoneyAttempt(false, true, "Nothing was recorded. That booking was not found.", []);
        if (!GuestNamed(text, guest))
        {
            var wrong = "Nothing was recorded. " + guest + " is not the guest named in the question.";
            AskClient.PushTool(messages, plan, wrong);
            return new MoneyAttempt(false, false, wrong, []);
        }

        var reply = await new FinanceTools(hotel).Pay(bookingId, order.Amount, order.Kind, order.Kind, null, order.Method, order.Reference, cancellationToken);
        if (!reply.Ok || !MovementMatches(reply, order))
        {
            var reason = reply.Ok ? "The stay account does not show that " + order.Kind + "." : reply.Summary;
            return new MoneyAttempt(false, true, "Nothing was recorded. " + reason, []);
        }

        var shown = Present("take_payment", reply);
        var recorded = "Recorded a " + order.Kind + " of EUR " + order.Amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " for " + guest
            + (order.Method is null ? "" : ", method " + order.Method)
            + (order.Reference is null ? "" : ", confirmation " + order.Reference) + ".";
        return new MoneyAttempt(true, true, recorded, shown.Sections);
    }

    private static MoneyOrder? ReadMoneyOrder(string text)
    {
        var value = text.ToLowerInvariant();
        string? kind = null;
        if (value.Contains("refund") || value.Contains("reembolso") || value.Contains("rimborso"))
            kind = "refund";
        else if (value.Contains("deposit") || value.Contains("deposito") || value.Contains("depósito") || value.Contains("anticipo") || value.Contains("acconto") || value.Contains("anzahlung"))
            kind = "deposit";
        else if (value.Contains("payment") || value.Contains("pago") || value.Contains("cobra") || value.Contains("cobr") || value.Contains("zahlung") || value.Contains("pagamento") || value.Contains("incass"))
            kind = "payment";

        decimal amount = 0;
        var matched = System.Text.RegularExpressions.Regex.Match(text, @"(\d+(?:[.,]\d{1,2})?)\s*(?:eur|euro|€)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!matched.Success)
            matched = System.Text.RegularExpressions.Regex.Match(text, @"(?:eur|euro|€)\s*(\d+(?:[.,]\d{1,2})?)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (matched.Success)
            decimal.TryParse(matched.Groups[1].Value.Replace(',', '.'), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out amount);
        if (kind is null && amount <= 0)
            return null;
        return new MoneyOrder(amount, kind ?? "", MethodOf(text), ReferenceOf(text));
    }

    private static string? MethodOf(string text)
    {
        if (text.Contains("amex", StringComparison.OrdinalIgnoreCase) || text.Contains("american express", StringComparison.OrdinalIgnoreCase))
            return "AMEX";
        if (text.Contains("efectivo", StringComparison.OrdinalIgnoreCase) || text.Contains("contanti", StringComparison.OrdinalIgnoreCase))
            return "cash";
        if (text.Contains("tarjeta", StringComparison.OrdinalIgnoreCase) || text.Contains("carta", StringComparison.OrdinalIgnoreCase))
            return "card";
        if (text.Contains("transferencia", StringComparison.OrdinalIgnoreCase) || text.Contains("bonifico", StringComparison.OrdinalIgnoreCase))
            return "transfer";
        foreach (var name in new[] { "Visa", "Mastercard", "Maestro", "cash", "card", "transfer" })
        {
            if (text.Contains(name, StringComparison.OrdinalIgnoreCase))
                return name;
        }
        return null;
    }

    private static string? ReferenceOf(string text)
    {
        foreach (var token in text.Split([' ', ',', '.', ':', ';', '?', '!', '"', '\'', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            var value = token.Trim();
            if (value.Length is < 4 or > 16)
                continue;
            if (!value.Any(char.IsLetter) || !value.Any(char.IsDigit))
                continue;
            if (value.Contains('-', StringComparison.Ordinal))
                continue;
            return value;
        }
        return null;
    }

    private static bool GuestNamed(string text, string guest)
    {
        var names = new List<string>();
        var word = new System.Text.StringBuilder();
        foreach (var ch in text + " ")
        {
            if (char.IsLetter(ch))
            {
                word.Append(ch);
                continue;
            }
            var token = word.ToString();
            word.Clear();
            if (token.Length < 4 || ClerkNoise(token))
                continue;
            names.Add(token);
        }
        return names.Count == 0 || names.All(name => guest.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    private static string Fold(string token)
    {
        var decomposed = token.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var folded = new System.Text.StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark)
                folded.Append(ch);
        }

        return folded.ToString();
    }

    private static bool StopName(string token)
    {
        token = Fold(token);
        return token is "take" or "the" or "and" or "for" or "with" or "using" or "confirmation" or "code"
            or "deposit" or "deposito" or "payment" or "pago" or "refund" or "euro" or "euros" or "stay" or "this" or "that"
            or "room" or "guest" or "hotel" or "from" or "cash" or "card" or "amex" or "visa" or "mastercard" or "maestro"
            or "transfer" or "yesterday" or "today" or "tomorrow" or "arrived" or "arriving" or "please" or "record" or "his"
            or "her" or "booking" or "onto" or "into";
    }

    private static bool MovementMatches(HotelReply reply, MoneyOrder order)
    {
        if (reply.Data?["movements"] is not JsonArray movements)
            return false;
        foreach (var movement in movements)
        {
            var type = movement?["Type"]?.ToString();
            if (!string.Equals(type, order.Kind, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!decimal.TryParse(movement?["Amount"]?.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amount) || amount != order.Amount)
                continue;
            if (order.Method is not null && !string.Equals(movement?["Method"]?.ToString(), order.Method, StringComparison.OrdinalIgnoreCase))
                continue;
            if (order.Reference is not null && !string.Equals(movement?["Reference"]?.ToString(), order.Reference, StringComparison.OrdinalIgnoreCase))
                continue;
            return true;
        }
        return false;
    }

    private async Task<string?> GuestLabelAsync(string bookingId, CancellationToken cancellationToken)
    {
        var booking = await hotel.BookingAsync(bookingId, cancellationToken);
        if (booking is null)
            return null;
        return await ClerkNameAsync(HotelClient.JsonText(booking.Value, "ClientId"), cancellationToken);
    }

    private async Task<AskQueryResult?> PerformClerkAsync(MoneyOrder? order, string text, DateOnly today, CancellationToken cancellationToken)
    {
        var value = text.ToLowerInvariant();
        if (value.Contains("attend") || value.Contains("atender") || value.Contains("overview") || value.Contains("what needs") || value.Contains("what should i") || value.Contains("occuparmi") || value.Contains("debo hacer") || value.Contains("tengo que") || value.Contains("devo fare"))
        {
            var day = await ClerkDayAsync(text, null, cancellationToken);
            var arrivals = day.Sections.FirstOrDefault(section => section.Title == "Arrivals")?.Rows.Count ?? 0;
            var stays = day.Sections.FirstOrDefault(section => section.Title == "Stays")?.Rows.Count ?? 0;
            var departures = day.Sections.FirstOrDefault(section => section.Title == "Departures")?.Rows.Count ?? 0;
            day.Reply = arrivals + " to check in, " + stays + " in house, " + departures + " leaving today.";
            return day;
        }
        if (value.Contains("amenit") || value.Contains("servici") || value.Contains("servizi") || value.Contains("dotazion"))
            return new AskQueryResult { Reply = "The hotel has no amenity list for that room." };
        if (AsksCheckIn(value))
            return await CheckInNamedAsync(text, today, cancellationToken);
        if (value.Contains("registration") || value.Contains("registrazione") || value.Contains("registro"))
            return await IssueNamedAsync(text, "registration", cancellationToken);
        if (value.Contains("invoice") || value.Contains("rechnung") || value.Contains("fattura") || value.Contains("factura") || AsksForBill(value))
            return await IssueNamedAsync(text, "invoice", cancellationToken);
        if (value.Contains("minibar") || value.Contains("sell ") || value.StartsWith("sell") || value.Contains("vende") || value.Contains("vendi"))
            return await SellNamedAsync(text, order, cancellationToken);
        if (value.StartsWith("book ") || value.Contains("book room") || value.Contains("reserva ") || value.StartsWith("reserva") || value.Contains("prenota"))
            return await BookNamedAsync(text, cancellationToken);
        if (order is not null)
            return await PayNamedAsync(text, order.Value, cancellationToken);
        return null;
    }

    private static bool AsksForBill(string text)
        => (text.Contains("bill") && (text.Contains("create") || text.Contains("print") || text.Contains("issue") || text.Contains("departure")))
            || (text.Contains("cuenta") && (text.Contains("crea") || text.Contains("imprime") || text.Contains("salida")))
            || (text.Contains("conto") && (text.Contains("crea") || text.Contains("stampa") || text.Contains("partenz")));

    private async Task<AskQueryResult> BookNamedAsync(string text, CancellationToken cancellationToken)
    {
        var room = RoomNumber(text);
        var dates = System.Text.RegularExpressions.Regex.Matches(text, @"\d{4}-\d{2}-\d{2}");
        var named = System.Text.RegularExpressions.Regex.Match(text, @"\b(?:for|para|per)\s+([A-Za-zÀ-ÿ]{2,}),\s*([A-Za-zÀ-ÿ]{2,})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        var guests = 1;
        var count = System.Text.RegularExpressions.Regex.Match(text, @"\b(\d+)\s+guests?\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (count.Success)
            guests = int.Parse(count.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        else if (text.Contains("one guest", StringComparison.OrdinalIgnoreCase) || text.Contains("un huésped", StringComparison.OrdinalIgnoreCase) || text.Contains("un huesped", StringComparison.OrdinalIgnoreCase) || text.Contains("un ospite", StringComparison.OrdinalIgnoreCase))
            guests = 1;
        if (room is null || dates.Count < 2 || !named.Success)
            return new AskQueryResult { Reply = "Nothing was booked. Say the room, the surname and given name as Surname, Given, and both dates as yyyy-MM-dd." };

        var reply = await new ReservationTools(hotel).Create(named.Groups[1].Value, named.Groups[2].Value, null, room, dates[0].Value, dates[1].Value, guests, "desk", null, null, null, null, cancellationToken);
        var booking = reply.Data?["booking"];
        var id = booking?["id"] is JsonValue idValue && idValue.TryGetValue<string>(out var parsed) ? parsed : null;
        var saved = id is null ? null : await hotel.BookingAsync(id, cancellationToken);
        if (!reply.Ok || saved is null)
            return new AskQueryResult { Reply = "Nothing was booked. " + (string.IsNullOrWhiteSpace(reply.Summary) ? "The reservation was not saved." : reply.Summary) };
        var matches = string.Equals(HotelClient.JsonText(saved.Value, "Status"), "Confirmed", StringComparison.OrdinalIgnoreCase)
            && string.Equals(HotelClient.JsonText(saved.Value, "ArrivalDate"), dates[0].Value, StringComparison.Ordinal)
            && string.Equals(HotelClient.JsonText(saved.Value, "DepartureDate"), dates[1].Value, StringComparison.Ordinal);
        if (!matches)
            return new AskQueryResult { Reply = "The hotel saved booking " + id + ", but the dates or status do not match what was asked. Check it before using it." };
        var price = HotelClient.JsonText(saved.Value, "TariffTotalPrice");
        if (string.IsNullOrWhiteSpace(price) || price == "0")
            return new AskQueryResult { Reply = reply.Summary + " Booking " + id + " is saved, but the hotel has no price for that room and those dates. It is not a finished reservation." };
        return new AskQueryResult { Reply = reply.Summary + " It is confirmed, booking " + id + ", price EUR " + price + "." };
    }

    private static bool AsksCheckIn(string text)
        => !text.Contains("who ") && !text.StartsWith("who")
            && (text.Contains("check in") || text.Contains("check-in") || text.Contains("checkin") || text.Contains("mark arrived") || text.Contains("marca la llegada") || text.Contains("segna l'arrivo") || text.Contains("segna l’arrivo") || text.Contains("segna arrivo"));

    private async Task<AskQueryResult> CheckInNamedAsync(string text, DateOnly today, CancellationToken cancellationToken)
    {
        var id = await StayByNameAsync(text, cancellationToken, allTokens: true);
        if (id is null)
            return new AskQueryResult { Reply = "Nothing was changed. Name one guest who is arriving." };
        var before = await hotel.BookingAsync(id, cancellationToken);
        if (before is null)
            return new AskQueryResult { Reply = "Nothing was changed. That booking was not found." };
        var status = HotelClient.JsonText(before.Value, "Status");
        var guest = await GuestLabelAsync(id, cancellationToken) ?? "The guest";
        if (string.Equals(status, "CheckedIn", StringComparison.OrdinalIgnoreCase))
            return new AskQueryResult { Reply = guest + " is already in house. Nothing further was changed." };
        var count = HotelClient.JsonInt(before.Value, "ExpectedGuestCount");
        if (count < 1)
            count = 1;
        var day = today.ToString("yyyy-MM-dd");
        var reply = await new ReservationTools(hotel).CheckIn(id, day, count, cancellationToken);
        var after = await hotel.BookingAsync(id, cancellationToken);
        var arrived = after is not null
            && string.Equals(HotelClient.JsonText(after.Value, "Status"), "CheckedIn", StringComparison.OrdinalIgnoreCase)
            && string.Equals(HotelClient.JsonText(after.Value, "ActualArrivalDate"), day, StringComparison.Ordinal);
        if (!reply.Ok || !arrived)
            return new AskQueryResult { Reply = "Nothing was changed. " + (string.IsNullOrWhiteSpace(reply.Summary) ? "Check-in did not complete." : reply.Summary) };
        var roomId = HotelClient.JsonText(after!.Value, "RoomId");
        var names = await BookingView.RoomNamesAsync(hotel, cancellationToken);
        var room = roomId is not null && names.TryGetValue(roomId, out var roomName) ? roomName : roomId;
        return new AskQueryResult { Reply = "Checked in " + guest + (room is null ? "" : " in room " + room) + ", " + count + " guest(s), arrival " + day + "." };
    }

    private async Task<AskQueryResult> IssueNamedAsync(string text, string documentType, CancellationToken cancellationToken)
    {
        var id = await StayByNameAsync(text, cancellationToken, allTokens: true);
        if (id is null)
            return new AskQueryResult { Reply = "Nothing was issued. Name one guest." };
        var guest = await GuestLabelAsync(id, cancellationToken) ?? "The guest";
        var before = await hotel.BookingAsync(id, cancellationToken);
        var previousNumber = before is null ? null : HotelClient.JsonText(before.Value, "IssuedInvoiceNumber");
        if (string.Equals(documentType, "invoice", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(previousNumber))
            return new AskQueryResult { Reply = "Invoice " + previousNumber + " is already on " + guest + ". Nothing further was issued." };
        var reply = await new FinanceTools(hotel).Issue(id, documentType, 1, cancellationToken);
        if (!reply.Ok)
            return new AskQueryResult { Reply = "Nothing was issued. " + reply.Summary };
        if (!string.Equals(documentType, "invoice", StringComparison.OrdinalIgnoreCase))
        {
            var queued = reply.Data?["message"] is not null;
            return new AskQueryResult { Reply = queued ? "Queued the " + documentType + " for " + guest + ". The hotel did not send it." : "Nothing was issued. The " + documentType + " did not queue." };
        }

        var after = await hotel.BookingAsync(id, cancellationToken);
        var number = after is null ? null : HotelClient.JsonText(after.Value, "IssuedInvoiceNumber");
        if (string.IsNullOrWhiteSpace(number) || string.Equals(number, previousNumber, StringComparison.Ordinal))
            return new AskQueryResult { Reply = "Nothing was issued. No new invoice number is on " + guest + "." };
        var account = Present("read_booking_account", await new FinanceTools(hotel).Account(id, cancellationToken));
        account.Reply = "Invoice " + number + " queued for " + guest + ". The hotel did not send it.";
        return account;
    }

    private async Task<AskQueryResult> SellNamedAsync(string text, MoneyOrder? order, CancellationToken cancellationToken)
    {
        var id = await StayByNameAsync(text, cancellationToken, allTokens: true);
        if (id is null)
            return new AskQueryResult { Reply = "Nothing was sold. Name one guest who is in house." };
        var amount = order?.Amount ?? 0;
        if (amount <= 0)
            return new AskQueryResult { Reply = "Nothing was sold. Say the price." };
        var booking = await hotel.BookingAsync(id, cancellationToken);
        var guest = await GuestLabelAsync(id, cancellationToken) ?? "The guest";
        if (booking is null || !string.Equals(HotelClient.JsonText(booking.Value, "Status"), "CheckedIn", StringComparison.OrdinalIgnoreCase))
            return new AskQueryResult { Reply = "Nothing was sold. " + guest + " is not in house yet." };
        var before = await new FinanceTools(hotel).Account(id, cancellationToken);
        var beforeExtra = MoneyField(before, "ExtraTotal");
        var description = text.Contains("minibar", StringComparison.OrdinalIgnoreCase) ? "Minibar" : "Desk sale";
        var reply = await new FinanceTools(hotel).Sell(description, amount, id, null, cancellationToken);
        var after = await new FinanceTools(hotel).Account(id, cancellationToken);
        var afterExtra = MoneyField(after, "ExtraTotal");
        if (!reply.Ok || afterExtra != beforeExtra + amount)
            return new AskQueryResult { Reply = "Nothing was sold. " + (reply.Ok ? "The extras on the stay did not increase by EUR " + amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "." : reply.Summary) };
        var shown = Present("read_booking_account", after);
        shown.Reply = "Charged " + description + " EUR " + amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " to " + guest + ". Extras are now EUR " + afterExtra.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ".";
        return shown;
    }

    private async Task<AskQueryResult> PayNamedAsync(string text, MoneyOrder order, CancellationToken cancellationToken)
    {
        if (order.Kind == "refund")
            return new AskQueryResult { Reply = "Nothing was recorded. A refund is not taken from the question bar." };
        if (order.Kind is not ("payment" or "deposit"))
            return new AskQueryResult { Reply = "Nothing was recorded. Say whether it is a payment or a deposit." };
        var amount = order.Amount;
        var id = await StayByNameAsync(text, cancellationToken, allTokens: true);
        if (id is null)
            return new AskQueryResult { Reply = "Nothing was recorded. Name one guest." };
        var heldAside = 0m;
        if (amount <= 0 && AsksAmountDue(text))
        {
            var quote = await new FinanceTools(hotel).Account(id, cancellationToken);
            var due = MoneyField(quote, "TotalDue");
            heldAside = MoneyField(quote, "DepositsHeld");
            amount = Math.Max(0, due - heldAside);
        }
        if (amount <= 0)
            return new AskQueryResult { Reply = "Nothing was recorded. Say the amount and whether it is a payment or a deposit." };
        if (order.Method is not null && !order.Method.Equals("cash", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(order.Reference))
            return new AskQueryResult { Reply = "Nothing was recorded. A card or transfer needs the confirmation code." };
        var priced = new MoneyOrder(amount, order.Kind, order.Method, order.Reference);
        var attempt = await RecordMoneyAsync(priced, id, text, new AskPlan(null, "take_payment", null, null), [], cancellationToken);
        if (!attempt.Done)
            return new AskQueryResult { Reply = attempt.Reply };
        var reply = attempt.Reply;
        if (heldAside > 0)
            reply += " The deposit already held, EUR " + heldAside.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ", was not collected again.";
        return new AskQueryResult { Reply = reply, Sections = attempt.Sections.ToList() };
    }

    private static decimal MoneyField(HotelReply reply, string name)
    {
        var node = reply.Data?["account"]?[name];
        return node is not null && decimal.TryParse(node.ToString(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var amount) ? amount : 0;
    }

    private static bool ListQuestion(string text)
        => DeskList(text) is not null && RoomNumber(text) is null && !AsksMoney(text);

    private static bool AsksAmountDue(string text)
    {
        var value = text.ToLowerInvariant();
        return value.Contains("amount due") || value.Contains("importe pendiente") || value.Contains("importe debido") || value.Contains("importo dovuto") || value.Contains("quanto dovuto");
    }

    private static bool AsksMoney(string text)
    {
        var value = text.ToLowerInvariant();
        return value.Contains("due") || value.Contains("financ") || value.Contains("balance")
            || value.Contains("bill") || value.Contains("charge") || value.Contains("paid")
            || value.Contains("account");
    }

    private static string? RoomNumber(string text)
    {
        var match = System.Text.RegularExpressions.Regex.Match(text, @"\b(?:room|habitacion|habitación|camera|zimmer)\s*#?\s*(\d{2,4})\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>
    /// A room number or a surname the clerk typed is that stay. The whole in-house list is not added beside it.
    /// </summary>
    private async Task<AskQueryResult?> OneStayAsync(string text, CancellationToken cancellationToken)
    {
        var room = RoomNumber(text);
        string? id = null;
        if (room is not null)
            id = await StayInRoomAsync(room, cancellationToken);
        else if (AsksMoney(text))
            id = await StayByNameAsync(text, cancellationToken);
        if (id is null)
            return null;
        if (AsksMoney(text))
        {
            var reply = await new FinanceTools(hotel).Account(id, cancellationToken);
            var shown = Present("read_booking_account", reply);
            var guest = await GuestLabelAsync(id, cancellationToken);
            if (!string.IsNullOrWhiteSpace(guest))
                shown.Reply = guest + (room is null ? ". " : " in room " + room + ". ") + shown.Reply;
            return shown;
        }

        var stay = await new ReservationTools(hotel).Read(id, cancellationToken);
        return Present("read_booking", stay);
    }

    private async Task<string?> StayInRoomAsync(string roomName, CancellationToken cancellationToken)
    {
        var names = await BookingView.RoomNamesAsync(hotel, cancellationToken);
        foreach (var path in new[] { "api/bookings/stays", "api/bookings/arrivals?lookAheadDays=0" })
        {
            foreach (var stay in await hotel.ArrayAsync(path, cancellationToken))
            {
                var roomId = HotelClient.JsonText(stay, "RoomId");
                var name = roomId is not null && names.TryGetValue(roomId, out var room) ? room : null;
                if (!string.Equals(name, roomName, StringComparison.OrdinalIgnoreCase))
                    continue;
                var id = HotelClient.JsonText(stay, "Id");
                if (!string.IsNullOrWhiteSpace(id))
                    return id;
            }
        }

        return null;
    }

    private async Task<string?> StayByNameAsync(string text, CancellationToken cancellationToken, bool allTokens = false)
    {
        string? found = null;
        foreach (var path in new[] { "api/bookings/stays", "api/bookings/arrivals?lookAheadDays=0" })
        {
            foreach (var stay in await hotel.ArrayAsync(path, cancellationToken))
            {
                var guest = await ClerkNameAsync(HotelClient.JsonText(stay, "ClientId"), cancellationToken);
                if (!(allTokens ? GuestMatchesAll(text, guest) : GuestClose(text, guest)))
                    continue;
                var id = HotelClient.JsonText(stay, "Id");
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                if (found is not null && !string.Equals(found, id, StringComparison.Ordinal))
                    return null;
                found = id;
            }
        }

        return found;
    }

    private static bool GuestMatchesAll(string text, string guest)
    {
        var tokens = NameTokens(text);
        if (tokens.Count == 0)
            return false;
        foreach (var token in tokens)
        {
            var stem = token.EndsWith('s') && token.Length > 4 ? token[..^1] : token;
            var close = false;
            foreach (var part in guest.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length >= 3 && EditDistance(stem, part) <= 1)
                    close = true;
            }

            if (!close)
                return false;
        }

        return true;
    }

    private static List<string> NameTokens(string text)
    {
        var pair = System.Text.RegularExpressions.Regex.Match(text, @"\b([A-Za-zÀ-ÿ]{2,}),\s*([A-Za-zÀ-ÿ]{2,})", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (pair.Success && !StopName(pair.Groups[2].Value) && !ActionWord(pair.Groups[2].Value))
            return [pair.Groups[1].Value, pair.Groups[2].Value];

        var tokens = new List<string>();
        var previous = "";
        var word = new System.Text.StringBuilder();
        foreach (var ch in text + " ")
        {
            if (char.IsLetter(ch))
            {
                word.Append(ch);
                continue;
            }

            var token = word.ToString();
            word.Clear();
            if (token.Length == 0)
                continue;
            if (previous is "for" or "on" or "to" or "in" or "para" or "per" or "de" or "di" or "a" or "da"
                && token.Length >= 3 && !ClerkNoise(token))
                tokens.Add(token);
            previous = token.ToLowerInvariant();
        }

        return tokens;
    }

    private static bool ActionWord(string token)
        => Fold(token) is "check" or "mark" or "arrived" or "print" or "create" or "registration" or "invoice" or "sell" or "minibar" or "amount" or "extras" or "extra" or "issue" or "document" or "letter" or "please" or "show" or "que" or "queued";

    private static bool ClerkNoise(string token)
        => StopName(token) || ActionWord(token) || Fold(token) is "para" or "toma" or "cobra" or "cobrar" or "importe" or "pendiente" or "tarjeta" or "confirmacion" or "efectivo" or "prendi" or "incassa" or "incassare" or "importo" or "dovuto" or "carta" or "conferma" or "contanti" or "acconto" or "habitacion" or "camera" or "ficha" or "scheda" or "registro" or "registrazione" or "factura" or "fattura" or "vende" or "vendi" or "imprime" or "stampa" or "crea" or "salida" or "partenza" or "cuenta" or "conto" or "servicios" or "servizi" or "huesped" or "ospite";

    private static bool GuestClose(string text, string guest)
    {
        var word = new System.Text.StringBuilder();
        var matched = false;
        foreach (var ch in text + " ")
        {
            if (char.IsLetter(ch))
            {
                word.Append(ch);
                continue;
            }

            var token = word.ToString();
            word.Clear();
            if (token.Length < 5 || StopName(token))
                continue;
            var stem = token.EndsWith('s') ? token[..^1] : token;
            foreach (var part in guest.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries))
            {
                if (part.Length < 4)
                    continue;
                if (EditDistance(stem, part) <= 1)
                    matched = true;
            }
        }

        return matched;
    }

    private static int EditDistance(string left, string right)
    {
        var a = left.ToLowerInvariant();
        var b = right.ToLowerInvariant();
        var row = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
            row[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var previous = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var current = row[j];
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), previous + cost);
                previous = current;
            }
        }

        return row[b.Length];
    }

    /// <summary>
    /// Yesterday and tomorrow are the hotel's neighbouring days. A date the person did not name is dropped.
    /// </summary>
    private static DateOnly? AskedDay(string text, DateOnly today)
    {
        var word = new System.Text.StringBuilder();
        foreach (var ch in text.ToLowerInvariant() + " ")
        {
            if (char.IsLetter(ch))
            {
                word.Append(ch);
                continue;
            }

            var token = word.ToString();
            word.Clear();
            if (token is "yesterday" or "ayer" or "ieri" or "gestern")
                return today.AddDays(-1);
            if (token is "tomorrow" or "manana" or "mañana" or "domani" or "morgen")
                return today.AddDays(1);
        }

        return null;
    }

    private async Task<AskQueryResult> DatedDeskAsync(DateOnly day, string? focus, CancellationToken cancellationToken)
    {
        var reply = await new DiscoveryTools(hotel).ReadDesk(day.ToString("yyyy-MM-dd"), cancellationToken);
        if (!reply.Ok || reply.Data is null)
            return new AskQueryResult { Reply = string.IsNullOrWhiteSpace(reply.Summary) ? "Nothing is on that list." : reply.Summary };

        var date = day.ToString("yyyy-MM-dd");
        var section = new AskResultSection
        {
            Title = focus switch
            {
                "stays" => "Stays",
                "departures" => "Departures",
                "arrivals" => "Arrivals",
                _ => "Desk"
            }
        };
        if (focus is null or "arrivals")
            AddDated(section, reply.Data["arrivals"], date);
        if (focus is null or "stays")
            AddDated(section, reply.Data["inHouse"], date);
        if (focus is null or "departures")
            AddDated(section, reply.Data["departures"], date);
        if (section.Rows.Count == 0)
            return new AskQueryResult { Reply = "Nothing is on that list." };
        return new AskQueryResult { Sections = [section] };
    }

    private static void AddDated(AskResultSection section, JsonNode? node, string date)
    {
        if (node is not JsonArray rows)
            return;
        foreach (var row in rows)
        {
            if (section.Rows.Count >= 8)
                return;
            var id = row?["id"]?.ToString();
            var guest = row?["guest"]?.ToString();
            var room = row?["room"]?.ToString();
            var arrival = row?["arrival"]?.ToString();
            var departure = row?["departure"]?.ToString();
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(guest))
                continue;
            section.Rows.Add(new AskResultRow
            {
                Label = string.IsNullOrWhiteSpace(guest) ? "Guest" : guest,
                Detail = string.Join(" · ", new[] { arrival ?? date, departure, room }.Where(part => !string.IsNullOrWhiteSpace(part))),
                Href = string.IsNullOrWhiteSpace(id) ? null : "/bookings?selectedId=" + Uri.EscapeDataString(id) + "&edit=true"
            });
        }
    }

    /// <summary>
    /// A date the person did not type is dropped, so "today" stays the hotel's today.
    /// </summary>
    private static JsonElement ArgumentsFor(string tool, string? arguments, string text)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            return default;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (tool != "read_desk" || !document.RootElement.TryGetProperty("date", out var date))
                return document.RootElement.Clone();
            var value = date.GetString();
            if (string.IsNullOrWhiteSpace(value) || text.Contains(value, StringComparison.Ordinal))
                return document.RootElement.Clone();
            return default;
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static AskQueryResult Present(string tool, HotelReply reply)
    {
        if (!reply.Ok || reply.Data is null)
            return new AskQueryResult { Reply = reply.Summary };
        if (tool is "read_booking_account" or "take_payment")
            return PresentAccount(reply.Data?["account"]?["BookingId"]?.ToString() ?? "", reply);
        if (tool == "read_booking" && reply.Data?["booking"] is JsonObject booking)
            return PresentBooking(booking);
        var section = tool switch
        {
            "read_desk" => SectionFromStays(reply),
            "search_hotel" => SectionFromSearch(reply),
            "find_availability" => SectionFromRooms(reply),
            _ => null
        };
        if (section is null || section.Rows.Count == 0)
            return new AskQueryResult { Reply = reply.Summary };
        return new AskQueryResult { Sections = [section] };
    }

    private static AskQueryResult PresentBooking(JsonObject booking)
    {
        var id = booking["id"]?.ToString() ?? "";
        var guest = booking["guest"]?.ToString();
        var href = string.IsNullOrWhiteSpace(id) ? "/bookings" : "/bookings?selectedId=" + Uri.EscapeDataString(id) + "&edit=true";
        var detail = string.Join(" · ", new[] { booking["arrival"]?.ToString(), booking["departure"]?.ToString(), booking["room"]?.ToString(), booking["status"]?.ToString() }.Where(part => !string.IsNullOrWhiteSpace(part)));
        return new AskQueryResult
        {
            Sections =
            [
                new AskResultSection
                {
                    Title = "Stay",
                    Href = href,
                    Rows = [new AskResultRow { Label = string.IsNullOrWhiteSpace(guest) ? id : guest, Detail = detail, Href = href }]
                }
            ]
        };
    }

    private static AskResultSection SectionFromStays(HotelReply reply)
    {
        var section = new AskResultSection { Title = "Desk", Href = "/bookings?view=arrivals&lookAheadDays=0" };
        AddStays(section, "Arriving", reply.Data?["arrivals"]);
        AddStays(section, "In house", reply.Data?["inHouse"]);
        AddStays(section, "Leaving", reply.Data?["departures"]);
        return section;
    }

    private static void AddStays(AskResultSection section, string kind, JsonNode? node)
    {
        if (node is not JsonArray rows)
            return;
        foreach (var row in rows)
        {
            if (section.Rows.Count >= 8)
                return;
            var id = row?["id"]?.ToString();
            var guest = row?["guest"]?.ToString();
            var room = row?["room"]?.ToString();
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(guest))
                continue;
            section.Rows.Add(new AskResultRow
            {
                Label = string.IsNullOrWhiteSpace(guest) ? kind : guest,
                Detail = string.IsNullOrWhiteSpace(room) ? kind : $"{kind} · {room}",
                Href = string.IsNullOrWhiteSpace(id) ? null : "/bookings?selectedId=" + Uri.EscapeDataString(id) + "&edit=true"
            });
        }
    }

    private static AskResultSection SectionFromSearch(HotelReply reply)
    {
        var section = new AskResultSection { Title = "Matches" };
        if (reply.Data?["matches"] is not JsonArray matches)
            return section;
        foreach (var match in matches)
        {
            if (section.Rows.Count >= 8)
                break;
            var kind = match?["kind"]?.ToString();
            var id = match?["id"]?.ToString() ?? match?["item"]?["id"]?.ToString();
            var guestId = match?["item"]?["guestId"]?.ToString();
            var roomId = match?["item"]?["roomId"]?.ToString() ?? (kind == "room" ? id : null);
            var name = match?["name"]?.ToString() ?? match?["item"]?["guest"]?.ToString();
            var room = match?["item"]?["room"]?.ToString();
            string? href = kind switch
            {
                "guest" when !string.IsNullOrWhiteSpace(id) => "/clients?selectedId=" + Uri.EscapeDataString(id),
                "room" when !string.IsNullOrWhiteSpace(id) => "/rooms?selectedId=" + Uri.EscapeDataString(id),
                "booking" when !string.IsNullOrWhiteSpace(id) => "/bookings?selectedId=" + Uri.EscapeDataString(id) + "&edit=true",
                _ => null
            };
            if (href is null && !string.IsNullOrWhiteSpace(guestId))
                href = "/clients?selectedId=" + Uri.EscapeDataString(guestId);
            if (href is null && !string.IsNullOrWhiteSpace(roomId))
                href = "/rooms?selectedId=" + Uri.EscapeDataString(roomId);
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(room))
                continue;
            section.Rows.Add(new AskResultRow
            {
                Label = string.IsNullOrWhiteSpace(name) ? $"Room {room}" : name,
                Detail = kind == "room" ? "Room" : room,
                Href = href
            });
        }
        return section;
    }

    private static AskResultSection SectionFromRooms(HotelReply reply)
    {
        var section = new AskResultSection { Title = "Free rooms", Href = "/rooms" };
        if (reply.Data?["free"] is not JsonArray rooms)
            return section;
        foreach (var room in rooms)
        {
            if (section.Rows.Count >= 8)
                break;
            var id = room?["id"]?.ToString();
            var name = room?["name"]?.ToString();
            if (string.IsNullOrWhiteSpace(name))
                continue;
            section.Rows.Add(new AskResultRow
            {
                Label = name,
                Detail = room?["floor"]?.ToString() is { Length: > 0 } floor ? $"Floor {floor}" : "Free",
                Href = string.IsNullOrWhiteSpace(id) ? "/rooms" : "/rooms?selectedId=" + Uri.EscapeDataString(id)
            });
        }
        return section;
    }

    private static decimal Amount(JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty("amount", out var value))
            return 0;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number))
            return number;
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        return decimal.TryParse(text, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var parsed) ? parsed : 0;
    }

    private static string? Text(JsonElement arguments, string name)
    {
        if (arguments.ValueKind != JsonValueKind.Object || !arguments.TryGetProperty(name, out var value))
            return null;
        var text = value.GetString();
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static int? Year(JsonElement arguments)
    {
        var text = Text(arguments, "year");
        return int.TryParse(text, out var year) ? year : null;
    }
}
