using System.Text;
using HotelDruid.Api.Services.SecurePath;
using Xunit;

namespace HotelDruid.Api.Tests.Services;

public class SecurePathCipherTests
{
    [Fact]
    public void Envelope_round_trips_and_plain_text_stays_readable()
    {
        var cipher = new SecurePathCipher(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var plain = "{\"guest\":\"Rossi\"}";
        cipher.EncryptWrites = true;
        var stored = cipher.WriteStoredText(plain);
        Assert.True(SecurePathCipher.IsEnvelope(Convert.FromBase64String(stored)));
        Assert.NotEqual(plain, stored);
        Assert.Equal(plain, cipher.ReadStoredText(stored));
        Assert.Equal(plain, cipher.ReadStoredText(plain));
    }

    [Fact]
    public void Export_bytes_use_the_same_envelope()
    {
        var cipher = new SecurePathCipher(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray());
        var zip = Encoding.UTF8.GetBytes("PK-demo");
        var packed = cipher.Protect(zip);
        Assert.True(SecurePathCipher.IsEnvelope(packed));
        Assert.Equal(zip, cipher.Unprotect(packed));
    }
}
