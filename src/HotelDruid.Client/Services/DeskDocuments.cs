using System.Globalization;

namespace HotelDruid.Client.Services;

/// <summary>
/// The invoice and the receipt are one document each. The language of the desk chooses the wording.
/// </summary>
public static class DeskDocuments
{
    public static string Invoice()
        => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "de" => "rechnung",
            "it" => "fattura",
            "es" => "factura",
            _ => "invoice"
        };

    public static string Receipt()
        => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "de" => "quittung",
            "it" => "ricevuta",
            "es" => "recibo",
            _ => "receipt"
        };
}
