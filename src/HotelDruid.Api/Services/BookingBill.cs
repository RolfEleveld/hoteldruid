namespace HotelDruid.Api.Services;

/// <summary>
/// The PHP reservation kept the booker on the stay and the people in the room apart.
/// The booker receives the invoice. An empty booker means the guest on the stay.
/// The registration card stays with the guest.
/// </summary>
public static class BookingBill
{
    public static string? RecipientId(string? bookerId, string? clientId, string? templateType)
    {
        if (IsRegistration(templateType) || string.IsNullOrWhiteSpace(bookerId))
            return clientId;
        return bookerId;
    }

    public static bool IsRegistration(string? templateType)
        => (templateType ?? "").StartsWith("registration", StringComparison.OrdinalIgnoreCase);
}
