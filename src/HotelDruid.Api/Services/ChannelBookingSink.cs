using HotelDruid.Api.Models;
using HotelDruid.Channels;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// Writes an incoming channel reservation through <see cref="BookingService"/>.
/// A repeat of the same channel and booking reference returns the stay already stored.
/// A modification updates that stay. A cancellation archives it and frees the room.
/// </summary>
public sealed class ChannelBookingSink(
    IKeyValueStore store,
    BookingService bookings,
    ITariffResolutionService tariffs,
    IEndpointQueryCache queryCache,
    IListPayloadCache payloads,
    ILedgerRepository ledger) : IChannelBookingSink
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

    public async Task<ChannelBookingAcceptResult> UpdateAsync(ChannelBookingAcceptRequest request)
    {
        var existing = await FindExistingAsync(request.ChannelId, request.BookingReference);
        var bookingId = request.BookingId ?? existing?.BookingId;
        if (string.IsNullOrWhiteSpace(bookingId))
            return await AcceptAsync(request);

        var booking = await store.GetAsync<BookingStorageModel>("bookings", bookingId);
        if (booking is null || booking.DeletedAt.HasValue || BookingService.Closed(booking.Status))
            return await AcceptAsync(request);

        var originalRoom = booking.RoomId;
        var originalArrival = booking.ArrivalDate;
        var originalDeparture = booking.DepartureDate;
        var originalGuests = booking.ActualGuestCount;
        var originalExpected = booking.ExpectedGuestCount;
        var originalNotes = booking.Notes;
        var originalTariff = booking.TariffId;
        var originalPrice = booking.TariffTotalPrice;
        var originalYear = booking.Year;
        var originalStatus = booking.Status;

        booking.Year = request.Arrival.Year;
        booking.ArrivalDate = request.Arrival;
        booking.DepartureDate = request.Departure;
        booking.RoomId = string.IsNullOrWhiteSpace(request.RoomId) ? null : request.RoomId;
        booking.ExpectedGuestCount = request.Guests < 1 ? 1 : request.Guests;
        booking.ActualGuestCount = request.Guests < 1 ? 1 : request.Guests;
        if (!string.IsNullOrWhiteSpace(request.Note))
            booking.Notes = request.Note.Trim();
        if (!string.IsNullOrWhiteSpace(request.TariffId))
            booking.TariffId = request.TariffId;
        await ResolveTariffAsync(booking);

        try
        {
            await bookings.SaveAsync(bookingId, booking, refuseOverlap: !string.IsNullOrWhiteSpace(booking.RoomId));
        }
        catch (BookingOverlapException)
        {
            booking.Year = originalYear;
            booking.RoomId = originalRoom;
            booking.ArrivalDate = originalArrival;
            booking.DepartureDate = originalDeparture;
            booking.ActualGuestCount = originalGuests;
            booking.ExpectedGuestCount = originalExpected;
            booking.Notes = originalNotes;
            booking.TariffId = originalTariff;
            booking.TariffTotalPrice = originalPrice;
            booking.Status = originalStatus;
            InvalidateBookings();
            return ToResult(bookingId, booking, duplicate: false, ChannelLimits.StatusConflict);
        }

        await UpdateClientAsync(booking.ClientId, request);

        if (request.Confirm && BookingService.IsIncoming(booking.Status) && !string.IsNullOrWhiteSpace(booking.RoomId))
        {
            var (confirmed, error, _) = await bookings.ConfirmAsync(bookingId);
            if (confirmed is not null && error is null)
            {
                await ResolveTariffAsync(confirmed);
                await bookings.SaveAsync(bookingId, confirmed, refuseOverlap: false);
                booking = confirmed;
            }
        }

        InvalidateBookings();
        var incoming = BookingService.IsIncoming(booking.Status);
        var status = string.IsNullOrWhiteSpace(booking.RoomId)
            ? ChannelLimits.StatusConflict
            : incoming ? ChannelLimits.StatusWaiting : ChannelLimits.StatusConfirmed;
        return ToResult(bookingId, booking, duplicate: false, status);
    }

    public async Task<ChannelBookingAcceptResult> CancelAsync(string channelId, string bookingReference, string? note)
    {
        foreach (var id in (await store.GetIndexAsync("bookings")).Values.Distinct(StringComparer.Ordinal))
        {
            var booking = await store.GetAsync<BookingStorageModel>("bookings", id);
            if (booking is null)
                continue;
            if (!string.Equals(booking.Source, channelId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(booking.ExternalReference, bookingReference, StringComparison.OrdinalIgnoreCase))
                continue;
            if (booking.DeletedAt.HasValue || BookingService.Closed(booking.Status))
            {
                return new ChannelBookingAcceptResult
                {
                    BookingId = id,
                    ConfirmationCode = ConfirmationCode.Format(booking.ConfirmationNumber),
                    RoomId = booking.RoomId,
                    Status = ChannelLimits.StatusCancelled,
                    Note = note ?? booking.Notes
                };
            }

            var year = booking.Year;
            var cancelled = new CancelledBookingStorageModel
            {
                Year = year,
                ClientId = booking.ClientId,
                RoomId = booking.RoomId,
                ArrivalDate = booking.ArrivalDate,
                DepartureDate = booking.DepartureDate,
                Status = booking.Status,
                CancelledAt = DateTime.UtcNow,
                Notes = string.IsNullOrWhiteSpace(note) ? booking.Notes : note.Trim(),
                BookingId = id
            };
            await store.CreateAsync("cancelled_bookings", $"{year}_{Guid.NewGuid():N}", cancelled);
            var cited = await ledger.AnyMatchingAsync(line => string.Equals(line.BookingId, id, StringComparison.OrdinalIgnoreCase));
            if (cited)
            {
                booking.Status = "Cancelled";
                booking.DeletedAt = DateTime.UtcNow;
                if (!string.IsNullOrWhiteSpace(note))
                    booking.Notes = note.Trim();
                await bookings.SaveAsync(id, booking, refuseOverlap: false);
            }
            else
            {
                await bookings.DeleteAsync(id);
            }

            InvalidateBookings();
            queryCache.InvalidateTag("cancelled_bookings");
            payloads.InvalidateTag("cancelled_bookings");
            return new ChannelBookingAcceptResult
            {
                BookingId = id,
                ConfirmationCode = ConfirmationCode.Format(booking.ConfirmationNumber),
                RoomId = booking.RoomId,
                Status = ChannelLimits.StatusCancelled,
                Note = cancelled.Notes
            };
        }

        return new ChannelBookingAcceptResult
        {
            Status = ChannelLimits.StatusCancelled,
            Note = note
        };
    }

    private async Task UpdateClientAsync(string? clientId, ChannelBookingAcceptRequest request)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return;
        var client = await store.GetAsync<ClientStorageModel>("clients", clientId);
        if (client is null)
            return;
        if (!string.IsNullOrWhiteSpace(request.LastName))
            client.LastName = request.LastName.Trim();
        if (request.FirstName is not null)
            client.FirstName = string.IsNullOrWhiteSpace(request.FirstName) ? client.FirstName : request.FirstName.Trim();
        if (request.Email is not null)
            client.Email = string.IsNullOrWhiteSpace(request.Email) ? client.Email : request.Email.Trim();
        await store.UpdateAsync("clients", clientId, client);
        queryCache.InvalidateTag("clients");
        payloads.InvalidateTag("clients");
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
