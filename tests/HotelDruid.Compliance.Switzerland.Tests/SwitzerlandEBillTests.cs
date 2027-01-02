using HotelDruid.Compliance.Switzerland;

namespace HotelDruid.Compliance.Switzerland.Tests;

public sealed class SwitzerlandEBillTests
{
    [Fact]
    public void SwissEBill_stub_reports_network_partner_requirement_and_validates_biller_id()
    {
        ISwissEBillProvider stub = new DryRunSwissEBillStubProvider();
        Assert.True(stub.IsSimulated);

        Assert.Throws<ArgumentException>(() => stub.SubmitInvoice(new SwissEBillInvoiceRequest(
            "", "INV-1", new DateOnly(2027, 4, 10), new DateOnly(2027, 5, 10), "CHF", 250m, "guest@example.ch")));

        var result = stub.SubmitInvoice(new SwissEBillInvoiceRequest(
            "41101000000123456", "INV-2027-01", new DateOnly(2027, 4, 10), new DateOnly(2027, 5, 10), "CHF", 250m, "guest@example.ch"));
        Assert.True(result.IsSimulated);
        Assert.Equal("stub-not-transmitted", result.Status);
        Assert.Contains("Network Partner", result.Note);
    }
}
