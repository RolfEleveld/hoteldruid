namespace HotelDruid.Shared;

/// <summary>
/// Base58 confirmation code for a booking. The stored running number is encoded as
/// six characters and shown as XXX-XXX. Spaces and the dash are ignored when typed.
/// Comparison is case-sensitive and uses the Bitcoin Base58 alphabet.
/// </summary>
public static class ConfirmationCode
{
    public const string Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
    public const int DigitCount = 6;
    public const long Capacity = 38_068_692_544; // 58^6

    public static string? Format(long? number)
        => number is > 0 && number.Value < Capacity ? Format(number.Value) : null;

    public static string Format(long number)
    {
        if (number < 1 || number >= Capacity)
            throw new ArgumentOutOfRangeException(nameof(number), "A confirmation number must fit in six Base58 characters.");

        Span<char> digits = stackalloc char[DigitCount];
        var remaining = number;
        for (var i = DigitCount - 1; i >= 0; i--)
        {
            digits[i] = Alphabet[(int)(remaining % 58)];
            remaining /= 58;
        }

        return string.Concat(digits[..3], "-", digits[3..]);
    }

    public static string Normalize(string? typed)
    {
        if (string.IsNullOrEmpty(typed))
            return string.Empty;

        Span<char> buffer = stackalloc char[typed.Length];
        var length = 0;
        foreach (var c in typed)
        {
            if (c == '-' || char.IsWhiteSpace(c))
                continue;
            buffer[length++] = c;
        }

        return new string(buffer[..length]);
    }

    public static bool TryDecode(string? typed, out long number)
    {
        number = 0;
        var raw = Normalize(typed);
        if (raw.Length != DigitCount)
            return false;

        long value = 0;
        foreach (var c in raw)
        {
            var digit = Alphabet.IndexOf(c);
            if (digit < 0)
                return false;
            value = (value * 58) + digit;
        }

        if (value < 1 || value >= Capacity)
            return false;

        number = value;
        return true;
    }

    public static bool Matches(string? typed, long? stored)
        => stored is > 0 && TryDecode(typed, out var number) && number == stored.Value;

    public static bool LooksLike(string? typed)
        => TryDecode(typed, out _);
}
