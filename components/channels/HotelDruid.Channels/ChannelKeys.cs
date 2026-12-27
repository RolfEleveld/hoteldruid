using System.Security.Cryptography;

namespace HotelDruid.Channels;

public static class ChannelKeys
{
    public static ChannelHotelKey Create()
    {
        using var rsa = RSA.Create(2048);
        return new ChannelHotelKey
        {
            Id = ChannelLimits.HotelKeyId,
            PublicKeyPem = rsa.ExportSubjectPublicKeyInfoPem(),
            PrivateKeyPem = rsa.ExportPkcs8PrivateKeyPem(),
            CreatedAt = DateTimeOffset.UtcNow
        };
    }

    public static ChannelPublicKey ToPublic(ChannelHotelKey key) => new()
    {
        PublicKeyPem = key.PublicKeyPem,
        CreatedAt = key.CreatedAt
    };
}
