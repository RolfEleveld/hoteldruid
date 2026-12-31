namespace HotelDruid.Api.Services;

public static class LedgerPostingKey
{
    public const string Collection = "ledger_posting_keys";

    public static string For(string? sourceType, string? sourceId, string? entryType, string? bookingId, string? description = null, decimal amount = 0)
        => string.Join("|",
            string.IsNullOrWhiteSpace(sourceType) ? "-" : sourceType.Trim(),
            string.IsNullOrWhiteSpace(sourceId) ? "-" : sourceId.Trim(),
            string.IsNullOrWhiteSpace(entryType) ? "-" : entryType.Trim(),
            string.IsNullOrWhiteSpace(bookingId) ? "-" : bookingId.Trim(),
            string.IsNullOrWhiteSpace(description) ? "-" : description.Trim(),
            amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));

    public static string StoreId(string key)
    {
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key.ToLowerInvariant())));
        return "k" + hash[..25].ToLowerInvariant().Replace('0', 'a').Replace('1', 'b').Replace('8', 'c').Replace('9', 'd');
    }
}

public sealed class LedgerPostingKeyStorage
{
    public string? Key { get; set; }
    public string? JournalId { get; set; }
    public DateTime PostedUtc { get; set; }
}
