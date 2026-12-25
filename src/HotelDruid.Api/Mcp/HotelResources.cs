using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Server;

namespace HotelDruid.Mcp;

[McpServerResourceType]
public sealed class HotelResources(HotelClient hotel)
{
    public const string Guide = """
        HotelDruid is the system of record. This server is the desk beside the clerk.
        The desk tells you the open page and the selected stay, guest, or room. Suggest the one unfinished step for that selection, as a question. Yes, yes please, sí, or sì does that step.
        A sentence that is not agreement is the clerk's own question or instruction. Answer a read from the hotel. Do a write they asked for. "This guest", "her", and "this room" mean the selection. After a write, read the stay back, then ask the next unfinished step for that same selection.
        On home with nothing selected, read_desk and suggest the first waiting request, otherwise the first arrival not in house, otherwise today's first departure. Empty departures are said. Do not walk away from a selection to work on someone else.
        After that door work, look for a reservation taken today or yesterday that is not yet due. Taken means the entry time, in the hotel's zone. No entry time means it is not recent. Skip a no-show, a cancellation, a stay with no price, and anyone already due today. Nothing prepaid means deposits held are 0 and payments are 0. Ask, for the newest such guest only, whether to take a deposit. Do not invent the amount. A deposit already held is not collected again.
        Skip a step that is already done. Do not invent a sale, a move, or a refund. Two people who share a surname: ask which stay, and change nothing.

        One arrival, in order:
        If the stay has no price, say it is saved and is not a finished reservation. Do not take money.
        Ask for any missing document field, then save_guest with the words the clerk read. Do not store a scan.
        An extra person is attach_guest. Then ask to check the guest in.
        Read the account. Still to collect is the guest ledger minus deposits held, and not below zero.
        Ask to take that amount. A deposit already held is not collected again. Card and transfer need a confirmation code with a letter and a digit. Cash needs no code. Without the code, record nothing.
        Ask to queue the invoice once. A second ask reuses the same number and issues nothing new. The hotel does not send it.
        A registration card is printed from the desk letters. You can record the fields and a card state of printed, checked, or filed. You cannot print the card.

        One departure, in order:
        Take what is still to collect. Queue the invoice if it has no number yet. Ask to check the guest out. Checkout applies the deposit held. Then read the account and say what is still to collect.

        A new reservation starts with find_availability. Offer one free room as the question. A taken room books nothing. After create_reservation, read the price. An empty price is not a finished reservation.
        Source is who sent the stay: desk, phone, email, homepage, Booking.com, or another hotel. External reference is their number.
        An outside request is submit_channel_request, then confirm_channel_request. Confirming writes the message id onto the stay. Their own number is a later change_reservation.
        Received is list_inbox. Confirm one Incoming stay with confirm_inbox_booking. Decline only when the clerk asked. A confirmation code is found with find_booking_by_confirmation and both dates.
        When channel management is on, list_channels, read_channel, and list_channel_bookings read the channels. When it is off, those tools say so.
        take_payment is guest money. sell_at_desk is a sale to an in-house stay, or walk-up cash when no stay is named. record_expense is a purchase. record_drawer is petty cash that is neither.
        Rooms are spoken by name, such as 101. The year of a booking is the arrival year.
        sign_night means the day was seen. It does not mean the guests have paid. Do not sign a future date.
        Refunds, cancellations, no-shows, and the inbox-automation switch are asked only when the clerk raised that stay. The question names the loss.
        There is no amenity list, no send, and no scan. Say that in one sentence, then ask the next real step.
        """;

    [McpServerResource(UriTemplate = "hotel://guide", Name = "guide", Title = "How to run the hotel", MimeType = "text/plain")]
    [Description("The operating rules for this hotel server.")]
    public static string OperatingGuide() => Guide;

    [McpServerResource(UriTemplate = "hotel://desk/today", Name = "today", Title = "Today on the desk", MimeType = "application/json")]
    [Description("Arrivals, in-house guests, departures, waiting outside requests, and registration gaps for today.")]
    public async Task<string> Today(CancellationToken cancellationToken)
    {
        var reply = await new DiscoveryTools(hotel).ReadDesk(null, cancellationToken);
        return JsonSerializer.Serialize(reply);
    }

    [McpServerResource(UriTemplate = "hotel://rooms", Name = "rooms", Title = "Rooms", MimeType = "application/json")]
    [Description("Every room: name, id, capacity, floor, and condition.")]
    public async Task<string> Rooms(CancellationToken cancellationToken)
    {
        var rooms = await hotel.ArrayAsync("api/rooms", cancellationToken);
        return JsonSerializer.Serialize(rooms.Select(room => new
        {
            id = HotelClient.JsonText(room, "Id"),
            name = HotelClient.JsonText(room, "Name"),
            capacity = HotelClient.JsonInt(room, "Capacity"),
            floor = HotelClient.JsonText(room, "FloorNumber"),
            condition = HotelClient.JsonText(room, "Condition")
        }));
    }

    [McpServerResource(UriTemplate = "hotel://accounts", Name = "accounts", Title = "Chart of accounts", MimeType = "application/json")]
    [Description("The hotel chart: code, name, and the role each account plays.")]
    public async Task<string> Accounts(CancellationToken cancellationToken)
    {
        var accounts = await hotel.ArrayAsync("api/ledger/accounts", cancellationToken);
        return JsonSerializer.Serialize(accounts.Select(account => new
        {
            code = HotelClient.JsonText(account, "Code"),
            name = HotelClient.JsonText(account, "Name"),
            role = HotelClient.JsonText(account, "Role")
        }));
    }

    [McpServerResource(UriTemplate = "hotel://booking/{id}", Name = "booking", Title = "One booking", MimeType = "application/json")]
    [Description("One stay, its account, and the people attached to it.")]
    public async Task<string> Booking(string id, CancellationToken cancellationToken)
    {
        var reply = await new ReservationTools(hotel).Read(id, cancellationToken);
        return JsonSerializer.Serialize(reply);
    }

    [McpServerResource(UriTemplate = "hotel://guest/{id}", Name = "guest", Title = "One guest", MimeType = "application/json")]
    [Description("One guest record.")]
    public async Task<string> Guest(string id, CancellationToken cancellationToken)
    {
        var reply = await new GuestTools(hotel).Read(id, cancellationToken);
        return JsonSerializer.Serialize(reply);
    }
}
