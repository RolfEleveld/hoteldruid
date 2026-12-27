using QRCoder;

namespace HotelDruid.Api.Services;

internal static class QrPng
{
    public static string DataUrl(string payload)
        => "data:image/png;base64," + Convert.ToBase64String(Png(payload));

    public static byte[] Png(string payload)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        return new PngByteQRCode(data).GetGraphic(4);
    }
}
