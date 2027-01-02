using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy.Rt;

/// <summary>
/// Interface-only stub for Ditron RT devices.
/// Open-source drivers document only the XON/XOFF serial/TCP stream (K, "&lt;desc&gt;"&lt;cents&gt;H&lt;dept&gt;R, &lt;tender&gt;T, z1Fc).
/// Ditron's official HTTP XML protocol and RT annulment/refund specification are dealer-only.
/// Not browser-capable.
/// </summary>
public sealed class DitronRtDriver : IRtDeviceDriver
{
    public const string StubMessage =
        "Ditron RT is an interface-only stub: the XON/XOFF stream is not browser-capable and Ditron's official HTTP XML / RT annulment specification is dealer-only. Obtain the dealer specification before enabling live Ditron transmission.";

    public ItalyRtBrandDescriptor Descriptor { get; } = new(
        BrandId: RtDriverRegistry.DitronBrand,
        DisplayName: "Ditron RT (interface-only stub — XON/XOFF / dealer-only spec)",
        SupportedModels: ["Ditron RT (dealer spec required)"],
        Transport: "xon-xoff-stream",
        BrowserRelaySupported: false,
        SpecVerified: false,
        SpecStatus: "stub-dealer-only",
        SupportsRefundsAndAnnulments: false,
        IsSimulated: false,
        SupportsBasicAuth: false,
        OfficialSpecUrl: "https://www.ditronetwork.com/",
        Notes: "XON/XOFF stream known only from open-source drivers; HTTP XML and annulment specs are dealer-only. Not browser-capable.");

    public ComplianceValidationResult ValidateConfiguration(ItalyRtSettingsDto settings, ComplianceTaxRateTable? vatRateTable)
        => new(false, [RtDriverHelpers.Missing("Ditron RT driver", "Compliance.Italy.Rt.Brand", StubMessage)]);

    public RtDeviceCommand BuildSaleCommand(ItalyRtSettingsDto settings, RtSaleRequest request, IReadOnlyList<RtResolvedLine> lines, RtResolvedPayment payment, string? authPassword)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "sale", StubMessage);

    public RtDeviceCommand BuildAnnulmentCommand(ItalyRtSettingsDto settings, RtAnnulmentRequest request, IReadOnlyList<RtResolvedLine> lines, RtResolvedPayment payment, string? authPassword)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "annulment", StubMessage);

    public RtDeviceCommand BuildZReportCommand(ItalyRtSettingsDto settings, RtZReportRequest request, string? authPassword)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "z-report", StubMessage);

    public RtDeviceCommand BuildStatusCommand(ItalyRtSettingsDto settings, string? authPassword)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "status", StubMessage);

    public RtDeviceCommand BuildTestPrintCommand(ItalyRtSettingsDto settings, string? authPassword)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "test-print", StubMessage);

    public RtReceiptRecord ParseSaleResponse(ItalyRtSettingsDto settings, RtSaleRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "sale", StubMessage);

    public RtReceiptRecord ParseAnnulmentResponse(ItalyRtSettingsDto settings, RtAnnulmentRequest request, string tenderCategory, string rawResponse, DateTime utcNow)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "annulment", StubMessage);

    public RtZReportRecord ParseZReportResponse(ItalyRtSettingsDto settings, RtZReportRequest request, string rawResponse, DateTime utcNow)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "z-report", StubMessage);

    public RtDeviceStatusResult ParseStatusResponse(ItalyRtSettingsDto settings, string rawResponse, DateTime utcNow)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, "status", StubMessage);

    public Task<string> ExecuteDirectAsync(ItalyRtSettingsDto settings, RtDeviceCommand command, HttpClient httpClient, CancellationToken cancellationToken = default)
        => throw new RtOperationNotSupportedException(Descriptor.BrandId, command.Operation, StubMessage);
}
