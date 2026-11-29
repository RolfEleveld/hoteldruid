using HotelDruid.Api.Models;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;
using Moq;

namespace HotelDruid.Api.Tests.Services;

public class FilingAndInvoiceTests
{
    [Fact]
    public void Germany_keeps_the_card_for_one_year_and_Austria_for_seven()
    {
        var departure = new DateOnly(2026, 12, 9);
        var today = new DateOnly(2026, 11, 29);

        Assert.Equal(1, FilingRetention.Years(GuestRegistration.GermanyId));
        Assert.Equal(7, FilingRetention.Years(GuestRegistration.AustriaId));
        Assert.Null(FilingRetention.Years(GuestRegistration.SpainId));

        var german = FilingRetention.Note(GuestRegistration.GermanyId, departure, today, "de");
        var austrian = FilingRetention.Note(GuestRegistration.AustriaId, departure, today, "de");
        Assert.Contains("2027-12-09", german);
        Assert.Contains("2033-12-09", austrian);
        Assert.Equal("", FilingRetention.Note(GuestRegistration.ItalyId, departure, today, "it"));
    }

    [Fact]
    public void Receipt_numbers_are_a_separate_series()
    {
        Assert.Equal("2026-00042", InvoiceSeries.Format(2026, 42, receipt: false));
        Assert.Equal("2026-R-00001", InvoiceSeries.Format(2026, 1, receipt: true));
        Assert.True(InvoiceSeries.IsReceipt("quittung"));
        Assert.True(InvoiceSeries.IsInvoice("rechnung"));
        Assert.False(InvoiceSeries.IsInvoice("quittung"));
        Assert.False(InvoiceSeries.IsInvoice("registration-de"));
        Assert.False(new SystemConfiguration().NumberReceipts);
        Assert.False(new SystemConfiguration().BusinessEInvoice);
    }

    [Fact]
    public async Task A_receipt_takes_a_number_only_when_the_house_asks_for_one()
    {
        var config = new SystemConfiguration();
        var configs = new Mock<ISystemConfigurationStore>();
        configs.Setup(store => store.GetAsync()).ReturnsAsync(config);
        configs.Setup(store => store.SaveAsync(It.IsAny<SystemConfiguration>())).Returns(Task.CompletedTask);
        var store = new Mock<IKeyValueStore>();
        store.Setup(item => item.UpdateAsync("bookings", "b", It.IsAny<BookingStorageModel>())).Returns(Task.CompletedTask);
        var booking = new BookingStorageModel { Year = 2026 };

        var receipt = await InvoiceSeries.EnsureIssuedAsync(store.Object, configs.Object, "b", booking, "quittung");
        Assert.Equal("", receipt);

        var card = await InvoiceSeries.EnsureIssuedAsync(store.Object, configs.Object, "b", booking, "registration-de");
        Assert.Equal("", card);

        var invoice = await InvoiceSeries.EnsureIssuedAsync(store.Object, configs.Object, "b", booking, "invoice");
        Assert.Equal("2026-00001", invoice);

        config.NumberReceipts = true;
        var numbered = await InvoiceSeries.EnsureIssuedAsync(store.Object, configs.Object, "b", booking, "receipt");
        Assert.Equal("2026-R-00001", numbered);
        Assert.Equal(1, config.InvoiceSequence!["2026"]);
        Assert.Equal(1, config.InvoiceSequence["receipt-2026"]);
    }

    [Fact]
    public void The_booker_receives_the_invoice_and_the_guest_keeps_the_registration_card()
    {
        Assert.Equal("guest", BookingBill.RecipientId(null, "guest", "invoice"));
        Assert.Equal("company", BookingBill.RecipientId("company", "guest", "rechnung"));
        Assert.Equal("guest", BookingBill.RecipientId("company", "guest", "registration-de"));
    }

    [Fact]
    public void The_invoice_mail_keeps_the_html_and_attaches_the_e_invoice()
    {
        var ctx = new DocumentContext
        {
            BookingId = "stay",
            DocumentTemplateType = "invoice",
            InvoiceNumber = "2026-00042",
            DocumentToday = "2026-11-29",
            ClientFullName = "Hofmann GmbH",
            ClientEmail = "office@hofmann.example",
            ClientVatNumber = "ATU87654321",
            HotelName = "Hotel Belvedere",
            HotelEmail = "desk@belvedere.example",
            InvoiceCurrency = "EUR",
            InvoiceTotalAmount = "10.00",
            InvoiceTotalDue = "10.00",
            BusinessEInvoice = true
        };

        var mail = DeskMail.Build("<p>Rechnung</p>", ctx);
        Assert.Contains("text/html", mail);
        Assert.Contains("Content-Disposition: attachment", mail);
        Assert.Contains("invoice-2026-00042.xml", mail);
        Assert.Contains("To: Hofmann GmbH <office@hofmann.example>", mail);

        ctx = new DocumentContext
        {
            BookingId = "stay",
            DocumentTemplateType = "invoice",
            ClientFullName = "Klara Hofmann",
            ClientEmail = "klara@example",
            BusinessEInvoice = true
        };
        var privateGuest = DeskMail.Build("<p>Invoice</p>", ctx);
        Assert.DoesNotContain("Content-Disposition: attachment", privateGuest);

        ctx = new DocumentContext
        {
            BookingId = "stay",
            DocumentTemplateType = "registration-de",
            ClientFullName = "Hofmann GmbH",
            ClientVatNumber = "ATU87654321",
            BusinessEInvoice = true
        };
        var card = DeskMail.Build("<p>Meldeschein</p>", ctx);
        Assert.DoesNotContain("Content-Disposition: attachment", card);
    }

    [Fact]
    public void A_business_invoice_carries_the_EN_16931_name_and_the_buyer_vat()
    {
        var xml = En16931Invoice.Write(new DocumentContext
        {
            InvoiceNumber = "2026-00042",
            DocumentToday = "2026-11-29",
            BookingDepartureDate = "2026-12-09",
            HotelName = "Hotel Belvedere",
            HotelCity = "Lienz",
            HotelVatNumber = "ATU12345678",
            ClientFullName = "Hofmann GmbH",
            ClientCity = "Wien",
            ClientVatNumber = "ATU87654321",
            InvoiceCurrency = "EUR",
            InvoiceTotalAmount = "107.00",
            InvoiceTotalDue = "107.00",
            Costs = [new CostContextRow { Description = "Room", Amount = "100.00" }],
            Taxes = [new TaxContextRow { Rate = "7", Net = "100.00", Tax = "7.00", Gross = "107.00" }]
        });

        Assert.Contains("CrossIndustryInvoice", xml);
        Assert.Contains("urn:cen.eu:en16931:2017", xml);
        Assert.Contains("2026-00042", xml);
        Assert.Contains("ATU87654321", xml);
        Assert.Contains("Hofmann GmbH", xml);
    }
}
