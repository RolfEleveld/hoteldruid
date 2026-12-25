using HotelDruid.Shared;

namespace HotelDruid.Api.Tests.Services;

public class ConfirmationCodeTests
{
    [Fact]
    public void Alphabet_is_bitcoin_base58()
    {
        Assert.Equal("123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz", ConfirmationCode.Alphabet);
        Assert.Equal(58, ConfirmationCode.Alphabet.Length);
        Assert.DoesNotContain('0', ConfirmationCode.Alphabet);
        Assert.DoesNotContain('O', ConfirmationCode.Alphabet);
        Assert.DoesNotContain('I', ConfirmationCode.Alphabet);
        Assert.DoesNotContain('l', ConfirmationCode.Alphabet);
        Assert.Equal(38_068_692_544, ConfirmationCode.Capacity);
    }

    [Theory]
    [InlineData(1, "111-112")]
    [InlineData(2, "111-113")]
    [InlineData(57, "111-11z")]
    [InlineData(58, "111-121")]
    public void Format_pads_to_six_base58_digits_and_prints_xxx_xxx(long number, string expected)
    {
        Assert.Equal(expected, ConfirmationCode.Format(number));
        Assert.Equal(expected, ConfirmationCode.Format((long?)number));
    }

    [Fact]
    public void Format_and_decode_round_trip_and_stay_reversible()
    {
        foreach (var number in new long[] { 1, 2, 57, 58, 59, 3364, 1_000_000, ConfirmationCode.Capacity - 1 })
        {
            var printed = ConfirmationCode.Format(number);
            Assert.Matches("^[1-9A-HJ-NP-Za-km-z]{3}-[1-9A-HJ-NP-Za-km-z]{3}$", printed);
            Assert.True(ConfirmationCode.TryDecode(printed, out var decoded));
            Assert.Equal(number, decoded);
        }
    }

    [Theory]
    [InlineData("111-112")]
    [InlineData("111112")]
    [InlineData("111 112")]
    [InlineData(" 111-112 ")]
    [InlineData("11 1-112")]
    public void Typed_spaces_and_the_dash_are_ignored(string typed)
    {
        Assert.True(ConfirmationCode.TryDecode(typed, out var number));
        Assert.Equal(1, number);
        Assert.True(ConfirmationCode.Matches(typed, 1));
    }

    [Fact]
    public void Comparison_is_case_sensitive()
    {
        var printed = ConfirmationCode.Format(100);
        Assert.True(ConfirmationCode.TryDecode(printed, out var number));
        Assert.Equal(100, number);

        var flipped = new string(printed.Select(c => char.IsLetter(c) ? (char.IsUpper(c) ? char.ToLowerInvariant(c) : char.ToUpperInvariant(c)) : c).ToArray());
        if (!string.Equals(flipped, printed, StringComparison.Ordinal))
        {
            Assert.False(ConfirmationCode.Matches(flipped, 100));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("111-11")]
    [InlineData("111-1122")]
    [InlineData("111-110")]
    [InlineData("111-11O")]
    [InlineData("111-11I")]
    [InlineData("111-11l")]
    [InlineData("111-11!")]
    public void Invalid_codes_are_rejected(string? typed)
    {
        Assert.False(ConfirmationCode.TryDecode(typed, out _));
    }

    [Fact]
    public void Zero_and_overflow_are_not_formatted()
    {
        Assert.Null(ConfirmationCode.Format((long?)0));
        Assert.Null(ConfirmationCode.Format((long?)ConfirmationCode.Capacity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConfirmationCode.Format(0L));
        Assert.Throws<ArgumentOutOfRangeException>(() => ConfirmationCode.Format(ConfirmationCode.Capacity));
    }

    [Fact]
    public void Distinct_numbers_get_distinct_codes()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var number = 1; number <= 500; number++)
            Assert.True(seen.Add(ConfirmationCode.Format(number)));
    }
}
