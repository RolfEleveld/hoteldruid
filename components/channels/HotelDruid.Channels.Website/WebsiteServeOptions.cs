namespace HotelDruid.Channels.Host;

/// <summary>
/// Settings for the hotel website widget process. The widget posts quotes and
/// stay requests to the hosted agent. It does not keep partner credentials.
/// </summary>
public sealed class WebsiteServeOptions
{
    public string HostedUrl { get; set; } = "";
    public string Token { get; set; } = "";
    public string Urls { get; set; } = "http://127.0.0.1:5088";
    public HttpMessageHandler? Handler { get; set; }
}
