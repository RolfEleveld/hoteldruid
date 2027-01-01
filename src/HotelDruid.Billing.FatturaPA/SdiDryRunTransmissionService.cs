using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Billing.FatturaPA;

/// <summary>
/// Dry-run SDI transmission implementation. Live SDI transmission is disabled by default
/// and parked until a live hotel onboards an accredited SDI intermediary (same as OTA certification).
/// </summary>
public sealed class SdiDryRunTransmissionService : IEInvoiceTransmissionService
{
    public string FormatId => FatturaPaFormat.Id;

    public bool IsLiveTransmissionEnabled(SystemConfiguration config) => false;

    public Task<EInvoiceTransmissionResult> TransmitAsync(
        EInvoiceDocumentResult document,
        SystemConfiguration config,
        CancellationToken cancellationToken = default)
    {
        var error = FatturaPaValidator.ValidateSettings(config?.FatturaPa);
        if (error is not null)
            throw new InvalidOperationException(error);

        var id = "SDI-DRYRUN-" + Path.GetFileNameWithoutExtension(document.FileName);
        return Task.FromResult(new EInvoiceTransmissionResult(
            Transmitted: false,
            DryRun: true,
            Status: "DryRun",
            TransmissionId: id,
            Message: "SDI transmission is disabled (dry-run only). Live SDI submission is parked pending an accredited intermediary."));
    }
}

public static class FatturaPaServiceCollectionExtensions
{
    /// <summary>Registers the FatturaPA add-on behind core billing extension interfaces.</summary>
    public static IServiceCollection AddFatturaPaBillingAddOn(this IServiceCollection services)
    {
        services.AddSingleton<IEInvoiceFormat, FatturaPaFormat>();
        services.AddSingleton<IEInvoiceTransmissionService, SdiDryRunTransmissionService>();
        services.AddSingleton<IMcpToolContributor, FatturaPaMcpToolContributor>();
        return services;
    }
}
