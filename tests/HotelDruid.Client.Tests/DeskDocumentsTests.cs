using System.Globalization;
using HotelDruid.Client.Services;
using Xunit;

namespace HotelDruid.Client.Tests;

public class DeskDocumentsTests
{
    [Theory]
    [InlineData("de", "rechnung", "quittung")]
    [InlineData("it", "fattura", "ricevuta")]
    [InlineData("es", "factura", "recibo")]
    [InlineData("en", "invoice", "receipt")]
    public void The_language_chooses_the_invoice_and_the_receipt(string language, string invoice, string receipt)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Assert.Equal(invoice, DeskDocuments.Invoice());
            Assert.Equal(receipt, DeskDocuments.Receipt());
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
        }
    }
}
