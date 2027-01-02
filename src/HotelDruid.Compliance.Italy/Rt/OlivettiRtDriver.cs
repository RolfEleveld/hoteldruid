using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy.Rt;

/// <summary>
/// Interface-only stub for Olivetti RT devices (Form 100, Form 200, Nettun@).
/// Uses the ELA protocol over RS-232/LAN; no public HTTP API exists and the RT annulment specification is dealer-only.
/// Not browser-capable.
/// </summary>
public sealed class OlivettiRtDriver : IRtDeviceDriver
{
    public const string StubMessage =
        "Olivetti RT (Form 100/200, Nettun@) is an interface-only stub: ELA over RS-232/LAN has no public HTTP API, is not browser-capable, and the RT annulment specification is dealer-only. Obtain the dealer specification before enabling live Olivetti transmission.";

    public ItalyRtBrandDescriptor Descriptor { get; } = new(
        BrandId: RtDriverRegistry.OlivettiBrand,
        DisplayName: "Olivetti Form 100/200 / Nettun@ (interface-only stub — ELA / dealer-only spec)",
        SupportedModels: ["Form 100", "Form 200", "Nettun@"],
        Transport: "ela-rs232-lan",
        BrowserRelaySupported: false,
        SpecVerified: false,
        SpecStatus: "stub-dealer-only",
        SupportsRefundsAndAnnulments: false,
        IsSimulated: false,
        SupportsBasicAuth: false,
        OfficialSpecUrl: "https://www.olivetti.com/en/retail",
        Notes: "ELA over RS-232/LAN. No public HTTP API and RT annulment spec is dealer-only. Not browser-capable.");

    public ComplianceValidationResult ValidateConfiguration(ItalyRtSettingsDto settings, ComplianceTaxRateTable? vatRateTable)
        => new(false, [RtDriverHelpers.Missing("Olivetti RT driver", "Compliance.Italy.Rt.Brand", StubMessage)]);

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
