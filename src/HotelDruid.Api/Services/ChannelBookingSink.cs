using HotelDruid.Api.Models;
using HotelDruid.Channels;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// Writes an incoming channel reservation through <see cref="BookingService"/>.
/// A repeat of the same channel and booking reference returns the stay already stored.
/// </summary>
public sealed class ChannelBookingSink(
    IKeyValueStore store,
    BookingService bookings,
    ITariffResolutionService tariffs,
    IEndpointQueryCache queryCache,
    IListPayloadCache payloads) : IChannelBookingSink
{
    public async Task<ChannelBookingAcceptResult?> FindExistingAsync(string channelId, string bookingReference)
    {
        if (string.IsNullOrWhiteSpace(channelId) || string.IsNullOrWhiteSpace(bookingReference))
            return null;

        foreach (var id in (await store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal))
        {
            var booking = await store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null || booking.DeletedAt.HasValue)
                continue;
            if (!string.Equals(booking.Source, channelId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(booking.ExternalReference, bookingReference, StringComparison.OrdinalIgnoreCase))
                continue;
            return ToResult(id, booking, duplicate: true);
        }

        return null;
    }

    public async Task<ChannelBookingAcceptResult> AcceptAsync(ChannelBookingAcceptRequest request)
    {
        var existing = await FindExistingAsync(request.ChannelId, request.BookingReference);
        if (existing is not null)
            return existing;

        var lastName = string.IsNullOrWhiteSpace(request.LastName) ? "Guest" : request.LastName.Trim();
        var client = new ClientStorageModel
        {
            LastName = lastName,
            FirstName = request.FirstName?.Trim(),
            Email = request.Email,
            CreatedAt = DateTime.UtcNow
        };
        var clientId = await store.CreateAsync("clients", $"{client.LastName}_{Guid.NewGuid():N}", client);
        queryCache.InvalidateTag("clients");
        payloads.InvalidateTag("clients");

        var year = request.Arrival.Year;
        var booking = new BookingStorageModel
        {
            Year = year,
            ClientId = clientId,
            RoomId = string.IsNullOrWhiteSpace(request.RoomId) ? null : request.RoomId,
            ArrivalDate = request.Arrival,
            DepartureDate = request.Departure,
            Status = "Incoming",
            ExpectedGuestCount = request.Guests < 1 ? 1 : request.Guests,
            ActualGuestCount = request.Guests < 1 ? 1 : request.Guests,
            Source = request.ChannelId,
            ExternalReference = request.BookingReference,
            Notes = string.IsNullOrWhiteSpace(request.Note)
                ? "Channel reservation waiting on Received."
                : request.Note.Trim(),
            EntryTime = DateTime.UtcNow,
            TariffId = request.TariffId
        };
        await ResolveTariffAsync(booking);

        string bookingId;
        try
        {
            (bookingId, booking) = await bookings.CreateAsync(
                $"{year}_{Guid.NewGuid():N}",
                booking,
                refuseOverlap: !string.IsNullOrWhiteSpace(booking.RoomId));
        }
        catch (BookingOverlapException)
        {
            booking.RoomId = null;
            booking.Notes = ((booking.Notes ?? "") + " Conflict: the room is not free for those nights.").Trim();
            (bookingId, booking) = await bookings.CreateAsync(
                $"{year}_{Guid.NewGuid():N}",
                booking,
                refuseOverlap: false);
            InvalidateBookings();
            return ToResult(bookingId, booking, duplicate: false, ChannelLimits.StatusConflict);
        }

        if (request.Confirm && !string.IsNullOrWhiteSpace(booking.RoomId))
        {
            var (confirmed, error, _) = await bookings.ConfirmAsync(bookingId);
            if (confirmed is not null && error is null)
            {
                await ResolveTariffAsync(confirmed);
                await bookings.SaveAsync(bookingId, confirmed, refuseOverlap: false);
                booking = confirmed;
                InvalidateBookings();
                return ToResult(bookingId, booking, duplicate: false, ChannelLimits.StatusConfirmed);
            }

            booking.Notes = ((booking.Notes ?? "") + " Conflict: the stay could not be confirmed.").Trim();
            await bookings.SaveAsync(bookingId, booking, refuseOverlap: false);
            InvalidateBookings();
            return ToResult(bookingId, booking, duplicate: false, ChannelLimits.StatusConflict);
        }

        InvalidateBookings();
        var status = string.IsNullOrWhiteSpace(booking.RoomId)
            ? ChannelLimits.StatusConflict
            : ChannelLimits.StatusWaiting;
        return ToResult(bookingId, booking, duplicate: false, status);
    }

    private void InvalidateBookings()
    {
        queryCache.InvalidateTag("bookings");
        payloads.InvalidateTag("bookings");
    }

    private async Task ResolveTariffAsync(BookingStorageModel booking)
    {
        if (string.IsNullOrWhiteSpace(booking.RoomId) || booking.ArrivalDate is null || booking.DepartureDate is null)
            return;
        var guests = booking.ActualGuestCount ?? booking.ExpectedGuestCount ?? 1;
        var result = await tariffs.ResolveAsync(booking.RoomId, booking.ArrivalDate.Value, booking.DepartureDate.Value, guests);
        if (result is null)
            return;
        booking.TariffId = result.TariffId;
        booking.TariffTotalPrice = result.TotalPrice;
    }

    private static ChannelBookingAcceptResult ToResult(
        string id,
        BookingStorageModel booking,
        bool duplicate,
        string? status = null)
    {
        var incoming = BookingService.IsIncoming(booking.Status);
        return new ChannelBookingAcceptResult
        {
            BookingId = id,
            ConfirmationCode = ConfirmationCode.Format(booking.ConfirmationNumber),
            RoomId = booking.RoomId,
            Status = status ?? (duplicate
                ? ChannelLimits.StatusDuplicate
                : incoming ? ChannelLimits.StatusWaiting : ChannelLimits.StatusConfirmed),
            Duplicate = duplicate,
            Note = booking.Notes
        };
    }
}
