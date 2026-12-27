using System.Security.Cryptography;
using HotelDruid.Channels;

namespace HotelDruid.Channels.Host;

public static class HostTokenSecret
{
    public static string Create(string role)
    {
        var prefix = role switch
        {
            ChannelHostRoles.Hotel => "hdhotel_",
            ChannelHostRoles.Ota => "hdota_",
            ChannelHostRoles.WebForm => "hdweb_",
            _ => "hdhost_"
        };
        var bytes = RandomNumberGenerator.GetBytes(32);
        return prefix + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static string Hash(string token) => ChannelHostCrypto.HashToken(token);
}
