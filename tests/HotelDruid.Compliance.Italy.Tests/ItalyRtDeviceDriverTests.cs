using HotelDruid.Shared;
using System.Text;
using HotelDruid.Compliance.Italy;
using HotelDruid.Compliance.Italy.Rt;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Compliance.Italy.Tests;

public sealed class ItalyRtDeviceDriverTests
{
    private static ComplianceTaxRateTable BuildItVatTable() => new()
    {
        CountryCode = "IT",
        MunicipalityKey = "it-vat",
        MunicipalityName = "Italy VAT",
        Status = "verify",
        Periods =
        [
            new ComplianceTaxRatePeriod
            {
                EffectiveFrom = new DateOnly(2020, 1, 1),
                Rates =
                [
                    new ComplianceTaxRateRule { CategoryCode = "accommodation", Label = "IVA 10%", RateType = "percentage", Amount = 10m },
                    new ComplianceTaxRateRule { CategoryCode = "standard", Label = "IVA 22%", RateType = "percentage", Amount = 22m }
                ]
            }
        ]
    };

    private static ItalyRtSettingsDto BuildHttpSettings(string brand, string transport = "direct-http", string? authUser = null) => new()
    {
        Enabled = true,
        Brand = brand,
        Model = brand switch { "epson" => "FP-81 II RT", "custom" => "K3 F RT", "rch" => "Print!F", _ => "Test" },
        Transport = transport,
        Host = "192.168.1.50",
        Port = 80,
        DeviceMatricola = "99RT1234567",
        OperatorCode = "1",
        DryRunOnly = true,
        AuthUsername = authUser,
        DepartmentMappings =
        [
            new ItalyRtDepartmentMappingDto { VatCategoryCode = "accommodation", DepartmentNumber = 1, Description = "Alloggio 10%" },
            new ItalyRtDepartmentMappingDto { VatCategoryCode = "standard", DepartmentNumber = 2, Description = "Extra 22%" }
        ],
        PaymentMappings =
        [
            new ItalyRtPaymentMappingDto { PaymentMethod = "cash", TenderCategory = "cash", DevicePaymentType = brand == "rch" ? "1" : "0", DevicePaymentIndex = "0", Label = "CONTANTI" },
            new ItalyRtPaymentMappingDto { PaymentMethod = "card", TenderCategory = "electronic", DevicePaymentType = brand == "rch" ? "4" : "2", DevicePaymentIndex = "1", Label = "CARTA" }
        ]
    };

    private static SystemConfiguration WrapConfig(ItalyRtSettingsDto rt, bool italyEnabled = true) => new()
    {
        CountryCode = "IT",
        Compliance = new CountryComplianceSettingsDto
        {
            Italy = new ItalyComplianceSettingsDto
            {
                Enabled = italyEnabled,
                Rt = rt
            }
        }
    };

    [Fact]
    public void Epson_golden_sale_void_zreport_and_status_commands_match_fpmate_spec()
    {
        var pack = new ItalyCompliancePack();
        var config = WrapConfig(BuildHttpSettings("epson", "browser-relay"));
        var vat = BuildItVatTable();

        var saleCmd = pack.BuildRtSaleCommand(config, vat, new RtSaleRequest(
            PaymentJournalId: "pay-1",
            BookingId: "bk-1",
            FolioId: "fol-1",
            InvoiceId: null,
            PaymentMethod: "card",
            GrossAmount: 250m,
            ReceiptDate: new DateOnly(2027, 4, 10),
            Lines: [new RtSaleLineItem("Camera Doppia", 2m, 125m, "accommodation")]), authPassword: null);

        Assert.Equal("http://192.168.1.50/cgi-bin/fpmate.cgi", saleCmd.TargetUrl);
        Assert.Equal("text/xml; charset=utf-8", saleCmd.ContentType);
        Assert.True(saleCmd.BrowserRelaySupported);
        Assert.Contains("http://schemas.xmlsoap.org/soap/envelope/", saleCmd.Body);
        Assert.Contains("<beginFiscalReceipt operator=\"1\" />", saleCmd.Body);
        Assert.Contains("<printRecItem operator=\"1\" description=\"Camera Doppia\" quantity=\"2\" unitPrice=\"125.00\" department=\"1\" justification=\"1\" />", saleCmd.Body);
        Assert.Contains("<printRecTotal operator=\"1\" description=\"CARTA\" payment=\"250.00\" paymentType=\"2\" index=\"1\" justification=\"1\" />", saleCmd.Body);
        Assert.Contains("<endFiscalReceipt operator=\"1\" />", saleCmd.Body);

        var voidCmd = pack.BuildRtAnnulmentCommand(config, vat, new RtAnnulmentRequest(
            RefundPaymentJournalId: "ref-1",
            OriginalPaymentJournalId: "pay-1",
            OriginalDocumentNumber: "0042",
            OriginalZReportNumber: "0015",
            OriginalReceiptDate: new DateOnly(2027, 4, 10),
            OriginalDeviceMatricola: "99RT1234567",
            Kind: "annulment",
            BookingId: "bk-1",
            PaymentMethod: "card",
            GrossAmount: 250m,
            Lines: [new RtSaleLineItem("Camera Doppia", 2m, 125m, "accommodation")]), authPassword: null);

        Assert.Contains("messageType=\"4\"", voidCmd.Body);
        Assert.Contains("message=\"VOID 0015 0042 10-04-2027 99RT1234567\"", voidCmd.Body);

        var zCmd = pack.BuildRtZReportCommand(config, new RtZReportRequest(new DateOnly(2027, 4, 10)), null);
        Assert.Contains("<printZReport operator=\"1\" timeout=\"10000\" />", zCmd.Body);

        var statusCmd = pack.BuildRtStatusCommand(config, null);
        Assert.Contains("<queryPrinterStatus operator=\"1\" />", statusCmd.Body);
    }

    [Fact]
    public void Epson_response_parsing_extracts_fiscalReceiptNumber_and_zRepNumber_and_rejects_errors()
    {
        var pack = new ItalyCompliancePack();
        var config = WrapConfig(BuildHttpSettings("epson"));
        var rawOk = """
            <?xml version="1.0" encoding="utf-8"?>
            <soapenv:Envelope xmlns:soapenv="http://schemas.xmlsoap.org/soap/envelope/">
              <soapenv:Body>
                <response success="true" code="" status="0">
                  <addInfo>
                    <fiscalReceiptNumber>0042</fiscalReceiptNumber>
                    <zRepNumber>0015</zRepNumber>
                    <fiscalReceiptDate>10/04/2027</fiscalReceiptDate>
                  </addInfo>
                </response>
              </soapenv:Body>
            </soapenv:Envelope>
            """;

        var rec = pack.ParseRtSaleResponse(config, new RtSaleRequest("pay-1", "bk-1", null, null, "cash", 100m), "cash", rawOk, DateTime.UtcNow);
        Assert.Equal("0042", rec.DocumentNumber);
        Assert.Equal("0015", rec.ZReportNumber);
        Assert.Equal(new DateOnly(2027, 4, 10), rec.ReceiptDate);
        Assert.False(rec.IsSimulated);

        var rawErr = """<response success="false" code="FP_PAPER_END" status="2" />""";
        Assert.Throws<InvalidOperationException>(() =>
            pack.ParseRtSaleResponse(config, new RtSaleRequest("pay-1", "bk-1", null, null, "cash", 100m), "cash", rawErr, DateTime.UtcNow));
    }

    [Fact]
    public void Custom_golden_commands_basic_auth_and_response_parsing_match_spec()
    {
        var pack = new ItalyCompliancePack();
        var config = WrapConfig(BuildHttpSettings("custom", "browser-relay", authUser: "admin"));
        var vat = BuildItVatTable();

        var saleCmd = pack.BuildRtSaleCommand(config, vat, new RtSaleRequest(
            "pay-2", "bk-2", null, null, "cash", 90m, new DateOnly(2027, 4, 11),
            [new RtSaleLineItem("Singola", 1m, 90m, "accommodation")]), authPassword: "secret-rt-pass");

        Assert.Equal("http://192.168.1.50/xml/printer.htm", saleCmd.TargetUrl);
        Assert.True(saleCmd.BrowserRelaySupported);
        Assert.True(saleCmd.Headers.TryGetValue("Authorization", out var authHeader));
        Assert.Equal("Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("admin:secret-rt-pass")), authHeader);
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>", saleCmd.Body);
        Assert.DoesNotContain("soap/envelope", saleCmd.Body);
        Assert.Contains("<printRecTotal operator=\"1\" description=\"CONTANTI\" payment=\"90.00\" paymentType=\"0\" index=\"0\" justification=\"1\" />", saleCmd.Body);

        var annulCmd = pack.BuildRtAnnulmentCommand(config, vat, new RtAnnulmentRequest(
            "ref-2", "pay-2", "0007", "0021", new DateOnly(2027, 4, 11), "99RT1234567",
            "refund", "bk-2", "cash", 90m, [new RtSaleLineItem("Singola", 1m, 90m, "accommodation")]), authPassword: null);
        Assert.Contains("<beginRtDocAnnulment operator=\"1\" type=\"2\" zRepNum=\"0021\" docNum=\"0007\" date=\"11042027\" fiscalId=\"99RT1234567\" />", annulCmd.Body);

        var rawOk = """
            <response success="true" code="0" status="OK">
              <addInfo>
                <fiscalDoc>0007</fiscalDoc>
                <nClose>0021</nClose>
                <date>11042027</date>
              </addInfo>
            </response>
            """;
        var rec = pack.ParseRtSaleResponse(config, new RtSaleRequest("pay-2", "bk-2", null, null, "cash", 90m), "cash", rawOk, DateTime.UtcNow);
        Assert.Equal("0007", rec.DocumentNumber);
        Assert.Equal("0021", rec.ZReportNumber);
        Assert.Equal(new DateOnly(2027, 4, 11), rec.ReceiptDate);
    }

    [Fact]
    public void Rch_golden_sale_zreport_status_work_and_annulment_fails_with_clear_unverified_error()
    {
        var pack = new ItalyCompliancePack();
        var config = WrapConfig(BuildHttpSettings("rch", "direct-http"));
        var vat = BuildItVatTable();

        var saleCmd = pack.BuildRtSaleCommand(config, vat, new RtSaleRequest(
            "pay-3", "bk-3", null, null, "card", 250m, new DateOnly(2027, 4, 12),
            [new RtSaleLineItem("Camera Doppia", 2m, 125m, "accommodation")]), null);

        Assert.Equal("http://192.168.1.50/service.cgi", saleCmd.TargetUrl);
        Assert.False(saleCmd.BrowserRelaySupported);
        Assert.Contains("<Service><cmd>=K</cmd><cmd>=R1/$12500/*2/(Camera Doppia)</cmd><cmd>=T4/$25000</cmd></Service>", saleCmd.Body);

        var zCmd = pack.BuildRtZReportCommand(config, new RtZReportRequest(new DateOnly(2027, 4, 12)), null);
        Assert.Contains("<Service><cmd>=C3</cmd><cmd>=C10</cmd></Service>", zCmd.Body);

        var statusCmd = pack.BuildRtStatusCommand(config, null);
        Assert.Contains("<Service><cmd>=s</cmd></Service>", statusCmd.Body);

        var ex = Assert.Throws<RtOperationNotSupportedException>(() =>
            pack.BuildRtAnnulmentCommand(config, vat, new RtAnnulmentRequest(
                "ref-3", "pay-3", "0001", "0001", new DateOnly(2027, 4, 12), "99RT1234567",
                "annulment", "bk-3", "card", 250m), null));
        Assert.Contains("not supported until spec verified", ex.Message, StringComparison.OrdinalIgnoreCase);

        var rec = pack.ParseRtSaleResponse(config, new RtSaleRequest("pay-3", "bk-3", null, null, "card", 250m), "electronic", "<Service><res>OK</res><err>0</err></Service>", DateTime.UtcNow);
        Assert.Null(rec.DocumentNumber);
        Assert.Contains("unverified", rec.Note!, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<InvalidOperationException>(() =>
            pack.ParseRtSaleResponse(config, new RtSaleRequest("pay-3", "bk-3", null, null, "card", 250m), "electronic", "<Service><err>12</err></Service>", DateTime.UtcNow));
    }

    [Theory]
    [InlineData("ditron")]
    [InlineData("olivetti")]
    public void Ditron_and_Olivetti_are_documented_interface_only_stubs(string brand)
    {
        var pack = new ItalyCompliancePack();
        var desc = pack.GetRtBrand(brand);
        Assert.NotNull(desc);
        Assert.False(desc!.BrowserRelaySupported);
        Assert.False(desc.SpecVerified);
        Assert.False(desc.SupportsRefundsAndAnnulments);

        var config = WrapConfig(BuildHttpSettings(brand, "direct-http"));
        var validation = pack.ValidateRtConfiguration(config, BuildItVatTable());
        Assert.False(validation.IsValid);
        Assert.Contains(validation.MissingItems, m => m.Message.Contains("stub", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Validation_enforces_empty_is_empty_and_rejects_browser_relay_for_non_browser_brands()
    {
        var pack = new ItalyCompliancePack();
        var emptyEpson = WrapConfig(new ItalyRtSettingsDto { Enabled = true, Brand = "epson", Transport = "direct-http" });
        var result = pack.ValidateRtConfiguration(emptyEpson, BuildItVatTable());
        Assert.False(result.IsValid);
        Assert.Contains(result.MissingItems, m => m.FieldKey == "Compliance.Italy.Rt.Host");
        Assert.Contains(result.MissingItems, m => m.FieldKey == "Compliance.Italy.Rt.Port");
        Assert.Contains(result.MissingItems, m => m.FieldKey == "Compliance.Italy.Rt.DeviceMatricola");
        Assert.Contains(result.MissingItems, m => m.FieldKey == "Compliance.Italy.Rt.DepartmentMappings");
        Assert.Contains(result.MissingItems, m => m.FieldKey == "Compliance.Italy.Rt.PaymentMappings");

        var rchRelay = WrapConfig(BuildHttpSettings("rch", "browser-relay"));
        var rchRes = pack.ValidateRtConfiguration(rchRelay, BuildItVatTable());
        Assert.False(rchRes.IsValid);
        Assert.Contains(rchRes.MissingItems, m => m.FieldKey == "Compliance.Italy.Rt.Transport" && m.Message.Contains("browser-relay", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Mcp_tools_event_types_and_retention_are_gated_by_both_Italy_pack_and_RT_enabled()
    {
        var pack = new ItalyCompliancePack();
        var rtDisabled = WrapConfig(new ItalyRtSettingsDto { Enabled = false }, italyEnabled: true);
        Assert.DoesNotContain(pack.GetMcpTools(rtDisabled), t => t.Name.StartsWith("compliance_it_rt_"));
        Assert.DoesNotContain(pack.GetEventTypes(rtDisabled), e => e.EventType.StartsWith("compliance.it.rt."));

        var rtEnabled = WrapConfig(new ItalyRtSettingsDto { Enabled = true, Brand = "simulator" }, italyEnabled: true);
        Assert.Contains(pack.GetMcpTools(rtEnabled), t => t.Name == "compliance_it_rt_issue_receipt");
        Assert.Contains(pack.GetMcpTools(rtEnabled), t => t.Name == "compliance_it_rt_z_report");
        Assert.Contains(pack.GetEventTypes(rtEnabled), e => e.EventType == ItalyCompliancePack.EventRtReceiptIssued);
        Assert.Contains(pack.GetEventTypes(rtEnabled), e => e.EventType == ItalyCompliancePack.EventRtZReportCompleted);

        var holds = pack.EvaluateRetention(new PrivacyRetentionContext(PrivacyRecordCategory.Invoice, "rt-1", new DateOnly(2027, 4, 10), Configuration: rtEnabled), new DateOnly(2027, 4, 10));
        Assert.Contains(holds, h => h.RuleId == "compliance-it:rt-10y" && h.RetentionYears == 10);
    }
}
