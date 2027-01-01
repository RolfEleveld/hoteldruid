using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Contributes FatturaPA integration event types only when FatturaPA is enabled with a valid registration.
/// </summary>
public sealed class FatturaPaEventTypeContributor(ISystemConfigurationStore configStore) : IEventTypeContributor
{
    public const string XmlGenerated = "fatturapa.xml_generated";
    public const string SdiDryRunPrepared = "fatturapa.sdi_dry_run_prepared";

    public string AddOnId => "fatturapa";

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        var config = await configStore.GetAsync();
        return FatturaPaRegistration.IsEnabledWithValidRegistration(config?.FatturaPa);
    }

    public Task<IReadOnlyList<EventTypeDescriptor>> GetEventTypesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<EventTypeDescriptor> list =
        [
            new(XmlGenerated, "fatturapa", "Emitted when a FatturaPA XML document is generated.", AddOnId),
            new(SdiDryRunPrepared, "fatturapa", "Emitted when an SDI dry-run transmission envelope is prepared.", AddOnId)
        ];
        return Task.FromResult(list);
    }
}

/// <summary>
/// Contributes channel management integration event types only when Channel Management is enabled.
/// </summary>
public sealed class ChannelEventTypeContributor(ISystemConfigurationStore configStore) : IEventTypeContributor
{
    public const string BookingReceived = "channel.booking_received";
    public const string SyncCompleted = "channel.sync_completed";

    public string AddOnId => "channels";

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        var config = await configStore.GetAsync();
        return config?.ChannelManagementAllowed == true;
    }

    public Task<IReadOnlyList<EventTypeDescriptor>> GetEventTypesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<EventTypeDescriptor> list =
        [
            new(BookingReceived, "channels", "Emitted when an OTA channel booking is received.", AddOnId),
            new(SyncCompleted, "channels", "Emitted when a channel availability/rate sync completes.", AddOnId)
        ];
        return Task.FromResult(list);
    }
}
