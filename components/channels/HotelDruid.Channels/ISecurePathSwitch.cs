namespace HotelDruid.Channels;

/// <summary>
/// Known OTA connectors need assure secure path and storage.
/// The hotel API supplies the switch. Channel unit tests can omit it.
/// </summary>
public interface ISecurePathSwitch
{
    Task<(bool Ok, string? Error)> AllowsKnownConnectorAsync();
}
