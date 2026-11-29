using System.Globalization;
using HotelDruid.Api.Models;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Guest-facing invoice numbers are one series per year, printed as 2026-00042.
/// An imported number stays on the ledger lines. A print made here takes the next number.
/// </summary>
public static class InvoiceSeries
{
    public static async Task<string> EnsureIssuedAsync(
        IKeyValueStore store,
        ISystemConfigurationStore configStore,
        string bookingId,
        BookingStorageModel booking,
        string templateType)
    {
        var config = await configStore.GetAsync() ?? new SystemConfiguration();
        if (IsReceipt(templateType))
        {
            if (!config.NumberReceipts)
                return "";
            if (!string.IsNullOrWhiteSpace(booking.IssuedReceiptNumber))
                return booking.IssuedReceiptNumber;

            var receiptNumber = await NextAsync(configStore, config, booking, receipt: true);
            booking.IssuedReceiptNumber = receiptNumber;
            await store.UpdateAsync("bookings", bookingId, booking);
            return receiptNumber;
        }

        if (!IsInvoice(templateType))
            return booking.IssuedInvoiceNumber ?? booking.PrintedInvoiceNumber ?? "";

        if (!string.IsNullOrWhiteSpace(booking.IssuedInvoiceNumber))
            return booking.IssuedInvoiceNumber;

        var number = await NextAsync(configStore, config, booking, receipt: false);
        booking.IssuedInvoiceNumber = number;
        await store.UpdateAsync("bookings", bookingId, booking);
        return number;
    }

    public static string Format(int year, int sequence, bool receipt)
        => receipt
            ? $"{year}-R-{sequence:00000}"
            : $"{year}-{sequence:00000}";

    private static async Task<string> NextAsync(
        ISystemConfigurationStore configStore,
        SystemConfiguration config,
        BookingStorageModel booking,
        bool receipt)
    {
        config.InvoiceSequence ??= new Dictionary<string, int>();
        var year = booking.Year > 0 ? booking.Year : DateTime.UtcNow.Year;
        var key = receipt ? $"receipt-{year}" : year.ToString(CultureInfo.InvariantCulture);
        config.InvoiceSequence.TryGetValue(key, out var last);
        last++;
        config.InvoiceSequence[key] = last;
        config.UpdatedUtc = DateTime.UtcNow;
        await configStore.SaveAsync(config);
        return Format(year, last, receipt);
    }

    public static bool IsInvoice(string? templateType)
    {
        var type = templateType?.Trim().ToLowerInvariant();
        return type is "invoice" or "rechnung" or "fattura" or "factura";
    }

    public static bool IsReceipt(string? templateType)
    {
        var type = templateType?.Trim().ToLowerInvariant();
        return type is "receipt" or "quittung" or "ricevuta" or "recibo";
    }
}
