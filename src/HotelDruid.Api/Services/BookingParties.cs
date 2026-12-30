using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>Reads the booking party map. A missing map means the main guest holds every known role.</summary>
public static class BookingParties
{
    public static BookingPartiesDto Resolve(BookingStorageModel booking)
    {
        if (booking.BillingParties is { Count: > 0 })
        {
            return new BookingPartiesDto(
                booking.BillingParties
                    .Where(party => !string.IsNullOrWhiteSpace(party.Role))
                    .Select(party => new BookingPartyDto(party.Role, party.ClientId, party.PayerId))
                    .ToList(),
                Derived: false);
        }

        var guest = string.IsNullOrWhiteSpace(booking.ClientId) ? null : booking.ClientId;
        return new BookingPartiesDto(
            BookingPartyRole.Known.Select(role => new BookingPartyDto(role, guest, null)).ToList(),
            Derived: true);
    }

    public static BookingPartyDto? Find(BookingPartiesDto parties, string role)
        => parties.Parties?.FirstOrDefault(party => string.Equals(party.Role, role, StringComparison.OrdinalIgnoreCase));

    public static List<BookingPartyStorage> Normalize(IEnumerable<BookingPartyDto>? parties)
    {
        var rows = new List<BookingPartyStorage>();
        foreach (var party in parties ?? [])
        {
            if (string.IsNullOrWhiteSpace(party.Role))
                throw new BillingException("Each booking party needs a role.");
            var clientId = string.IsNullOrWhiteSpace(party.ClientId) ? null : party.ClientId.Trim();
            var payerId = string.IsNullOrWhiteSpace(party.PayerId) ? null : party.PayerId.Trim();
            if (clientId is null && payerId is null)
                throw new BillingException("Each booking party needs a client or a payer.");
            if (clientId is not null && payerId is not null)
                throw new BillingException("A booking party points at a client or a payer, not both.");
            rows.RemoveAll(row => string.Equals(row.Role, party.Role, StringComparison.OrdinalIgnoreCase));
            rows.Add(new BookingPartyStorage { Role = party.Role.Trim(), ClientId = clientId, PayerId = payerId });
        }

        return rows;
    }
}
