using HotelDruid.Shared.Configuration;

namespace HotelDruid.Shared;

/// <summary>Result of generating a country-specific structured e-invoice file.</summary>
public record EInvoiceDocumentResult(
    string FormatId,
    string FileName,
    string ContentType,
    string Xml);

/// <summary>Result of a transmission attempt (dry-run when live transmission is parked).</summary>
public record EInvoiceTransmissionResult(
    bool Transmitted,
    bool DryRun,
    string Status,
    string? TransmissionId,
    string? Message);

/// <summary>
/// Extension point for country-specific e-invoice add-ons (e.g. Italian FatturaPA).
/// Core billing builds and runs without any add-on installed; an add-on stays inactive
/// until enabled in configuration with its required fiscal registration numbers.
/// </summary>
public interface IEInvoiceFormat
{
    string FormatId { get; }
    string DisplayName { get; }
    bool IsActive(SystemConfiguration config);
    string? ValidateConfiguration(SystemConfiguration config);
    EInvoiceDocumentResult Generate(BillingDocumentDto document, SystemConfiguration config, string? progressiveId = null);
}

/// <summary>Extension point for e-invoice transmission channels (e.g. Italian SDI).</summary>
public interface IEInvoiceTransmissionService
{
    string FormatId { get; }
    bool IsLiveTransmissionEnabled(SystemConfiguration config);
    Task<EInvoiceTransmissionResult> TransmitAsync(EInvoiceDocumentResult document, SystemConfiguration config, CancellationToken cancellationToken = default);
}

/// <summary>Configuration for the optional Italian FatturaPA e-invoicing add-on. Disabled by default.</summary>
public record FatturaPaSettingsDto(
    bool Enabled = false,
    string? PartitaIva = null,
    string? SdiRegistrationId = null,
    string? RegimeFiscale = "RF01",
    string? CodiceFiscale = null,
    bool DryRunOnly = true);
