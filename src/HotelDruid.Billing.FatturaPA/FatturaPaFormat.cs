using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Billing.FatturaPA;

/// <summary>
/// Generates Italian FatturaPA XML conforming to Agenzia delle Entrate schema v1.2.4 (FPR12).
/// Supports TD01 (invoice / final invoice), TD02 (prepayment / acconto), TD04 (credit note),
/// Natura codes (N1 for imposta di soggiorno, N2.2 outside scope, N4 exempt, N6.9 reverse charge),
/// and automatic virtual stamp duty (DatiBollo) when exempt/non-subject lines exceed EUR 77.47.
/// </summary>
public sealed class FatturaPaFormat : IEInvoiceFormat
{
    public const string Id = "fatturapa";
    private static readonly XNamespace FatturaNs = "http://ivaservizi.agenziaentrate.gov.it/docs/xsd/fatture/v1.2";
    private static readonly XNamespace DsNs = "http://www.w3.org/2000/09/xmldsig#";
    private static readonly XNamespace XsiNs = "http://www.w3.org/2001/XMLSchema-instance";

    private static readonly HashSet<string> BolloNaturaCodes = new(StringComparer.Ordinal)
    {
        "N1", "N2.1", "N2.2", "N3.5", "N3.6", "N4"
    };

    public string FormatId => Id;
    public string DisplayName => "FatturaPA (Italy v1.2.4 / FPR12)";

    public bool IsActive(SystemConfiguration config)
        => ValidateConfiguration(config) is null;

    public string? ValidateConfiguration(SystemConfiguration config)
        => FatturaPaValidator.ValidateSettings(config?.FatturaPa);

    public EInvoiceDocumentResult Generate(BillingDocumentDto document, SystemConfiguration config, string? progressiveId = null)
    {
        var error = ValidateConfiguration(config);
        if (error is not null)
            throw new InvalidOperationException(error);

        var settings = config.FatturaPa!;
        var sellerPiva = FatturaPaValidator.StripCountryPrefix(settings.PartitaIva);
        var progressive = FatturaPaValidator.FormatProgressive(progressiveId ?? DeriveProgressive(document));
        var fileName = $"IT{sellerPiva}_{progressive}.xml";
        var regime = string.IsNullOrWhiteSpace(settings.RegimeFiscale) ? "RF01" : settings.RegimeFiscale.Trim().ToUpperInvariant();

        var buyerCountry = NormalizeCountry(document.Payer?.Country);
        var isForeignBuyer = !string.Equals(buyerCountry, "IT", StringComparison.OrdinalIgnoreCase);

        string codiceDestinatario;
        string? pecDestinatario = null;
        if (isForeignBuyer)
        {
            codiceDestinatario = "XXXXXXX";
        }
        else if (FatturaPaValidator.IsValidCodiceDestinatario(document.Payer?.SdiCode))
        {
            codiceDestinatario = document.Payer!.SdiCode!.Trim().ToUpperInvariant();
        }
        else
        {
            codiceDestinatario = "0000000";
            if (!string.IsNullOrWhiteSpace(document.Payer?.Pec))
                pecDestinatario = document.Payer.Pec.Trim();
        }

        var seller = document.Seller;
        var sellerName = FirstNonEmpty(seller?.Name, config.Settings?.GetValueOrDefault("HotelName"), "Hotel");
        var sellerStreet = FirstNonEmpty(seller?.Street, config.Settings?.GetValueOrDefault("HotelAddress"), "Via Roma 1");
        var sellerCap = NormalizeItalianCap(FirstNonEmpty(seller?.PostalCode, config.Settings?.GetValueOrDefault("HotelPostalCode"), "00100"));
        var sellerCity = FirstNonEmpty(seller?.City, config.Settings?.GetValueOrDefault("HotelCity"), "Roma");

        var buyer = document.Payer;
        var buyerName = FirstNonEmpty(buyer?.Name, "Cliente");
        var buyerStreet = FirstNonEmpty(CombineStreet(buyer?.Street, buyer?.StreetNumber), "N/D");
        var buyerCap = isForeignBuyer ? "00000" : NormalizeItalianCap(buyer?.PostalCode);
        var buyerCity = FirstNonEmpty(buyer?.City, "Roma");

        var tipoDocumento = MapTipoDocumento(document.Type);
        var issueDate = (document.IssuedUtc ?? document.CreatedUtc ?? DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var docNumber = FirstNonEmpty(document.Number, document.Id, "1");
        var currency = FirstNonEmpty(document.Currency, "EUR").ToUpperInvariant();

        var lines = (document.Lines is { Count: > 0 }
            ? document.Lines
            : [new BillingLineDto("Stay", 1, document.NetTotal, document.NetTotal, document.TaxTotal, document.GrossTotal, BillingTaxCategory.Standard, 0)])
            .ToList();

        // Map each line to FatturaPA rate + Natura
        var mappedLines = lines.Select((line, idx) =>
        {
            var rate = line.CityTax ? 0m : Math.Max(0m, line.TaxRate);
            var natura = rate == 0m ? MapNatura(line) : null;
            var qty = line.Quantity <= 0 ? 1m : line.Quantity;
            var total = line.Net;
            var unit = qty == 1m ? total : decimal.Round(total / qty, 2, MidpointRounding.AwayFromZero);
            return new MappedLine(
                idx + 1,
                Truncate(FirstNonEmpty(line.Description, "Servizio alberghiero"), 1000),
                qty,
                unit,
                total,
                rate,
                line.CityTax ? 0m : line.Tax,
                natura,
                MapReferenceNorm(line, natura));
        }).ToList();

        // Bollo virtuale: EUR 2.00 when sum of exempt/non-subject lines (N1, N2.1, N2.2, N3.5, N3.6, N4) > 77.47
        var bolloBase = mappedLines
            .Where(l => l.Natura is not null && BolloNaturaCodes.Contains(l.Natura))
            .Sum(l => l.Total);
        var requiresBollo = bolloBase > 77.47m;

        // Build Header
        var datiTrasmissione = new XElement("DatiTrasmissione",
            new XElement("IdTrasmittente",
                new XElement("IdPaese", "IT"),
                new XElement("IdCodice", sellerPiva)),
            new XElement("ProgressivoInvio", progressive),
            new XElement("FormatoTrasmissione", "FPR12"),
            new XElement("CodiceDestinatario", codiceDestinatario));
        if (!string.IsNullOrWhiteSpace(pecDestinatario) && codiceDestinatario == "0000000")
            datiTrasmissione.Add(new XElement("PECDestinatario", pecDestinatario));

        var cedenteAnag = new XElement("DatiAnagrafici",
            new XElement("IdFiscaleIVA",
                new XElement("IdPaese", "IT"),
                new XElement("IdCodice", sellerPiva)));
        if (!string.IsNullOrWhiteSpace(settings.CodiceFiscale))
            cedenteAnag.Add(new XElement("CodiceFiscale", settings.CodiceFiscale.Trim().ToUpperInvariant()));
        cedenteAnag.Add(
            new XElement("Anagrafica", new XElement("Denominazione", Truncate(sellerName, 80))),
            new XElement("RegimeFiscale", regime));

        var cedente = new XElement("CedentePrestatore",
            cedenteAnag,
            new XElement("Sede",
                new XElement("Indirizzo", Truncate(sellerStreet, 60)),
                new XElement("CAP", sellerCap),
                new XElement("Comune", Truncate(sellerCity, 60)),
                new XElement("Nazione", "IT")));

        var cessionarioAnag = new XElement("DatiAnagrafici");
        var buyerVat = ExtractVatCode(buyer?.VatNumber, buyerCountry);
        if (!string.IsNullOrWhiteSpace(buyerVat))
        {
            cessionarioAnag.Add(new XElement("IdFiscaleIVA",
                new XElement("IdPaese", buyerCountry),
                new XElement("IdCodice", buyerVat)));
        }
        var buyerCf = !string.IsNullOrWhiteSpace(buyer?.CodiceFiscale) ? buyer.CodiceFiscale.Trim().ToUpperInvariant() : null;
        if (!string.IsNullOrWhiteSpace(buyerCf))
        {
            cessionarioAnag.Add(new XElement("CodiceFiscale", buyerCf));
        }
        else if (string.IsNullOrWhiteSpace(buyerVat) && isForeignBuyer)
        {
            // Foreign private guest without VAT/CF: FatturaPA allows IdFiscaleIVA with country + "99999999999" or "0000000"
            cessionarioAnag.Add(new XElement("IdFiscaleIVA",
                new XElement("IdPaese", buyerCountry),
                new XElement("IdCodice", "99999999999")));
        }
        cessionarioAnag.Add(new XElement("Anagrafica", new XElement("Denominazione", Truncate(buyerName, 80))));

        var cessionario = new XElement("CessionarioCommittente",
            cessionarioAnag,
            new XElement("Sede",
                new XElement("Indirizzo", Truncate(buyerStreet, 60)),
                new XElement("CAP", buyerCap),
                new XElement("Comune", Truncate(buyerCity, 60)),
                new XElement("Nazione", buyerCountry)));

        var header = new XElement("FatturaElettronicaHeader", datiTrasmissione, cedente, cessionario);

        // Build Body
        var datiGenDoc = new XElement("DatiGeneraliDocumento",
            new XElement("TipoDocumento", tipoDocumento),
            new XElement("Divisa", currency),
            new XElement("Data", issueDate),
            new XElement("Numero", Truncate(docNumber, 20)));
        if (requiresBollo)
        {
            datiGenDoc.Add(new XElement("DatiBollo",
                new XElement("BolloVirtuale", "SI"),
                new XElement("ImportoBollo", "2.00")));
        }
        datiGenDoc.Add(new XElement("ImportoTotaleDocumento", Amt(document.GrossTotal)));

        var datiGenerali = new XElement("DatiGenerali", datiGenDoc);

        // Linked invoices: CreditNote -> RelatedNumber; FinalInvoice -> settled prepayment numbers
        if (!string.IsNullOrWhiteSpace(document.RelatedNumber))
        {
            datiGenerali.Add(new XElement("DatiFattureCollegate",
                new XElement("IdDocumento", Truncate(document.RelatedNumber, 20))));
        }
        if (document.PrepaymentDeductions is { Count: > 0 })
        {
            foreach (var prepayNum in document.PrepaymentDeductions
                .Select(d => d.PrepaymentNumber)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                datiGenerali.Add(new XElement("DatiFattureCollegate",
                    new XElement("IdDocumento", Truncate(prepayNum!, 20))));
            }
        }

        var datiBeniServizi = new XElement("DatiBeniServizi");
        foreach (var line in mappedLines)
        {
            var det = new XElement("DettaglioLinee",
                new XElement("NumeroLinea", line.Number),
                new XElement("Descrizione", line.Description),
                new XElement("Quantita", Amt(line.Quantity)),
                new XElement("PrezzoUnitario", Amt(line.UnitPrice)),
                new XElement("PrezzoTotale", Amt(line.Total)),
                new XElement("AliquotaIVA", Amt(line.VatRate)));
            if (line.Natura is not null)
                det.Add(new XElement("Natura", line.Natura));
            datiBeniServizi.Add(det);
        }

        foreach (var grp in mappedLines.GroupBy(l => (l.VatRate, l.Natura)))
        {
            var imponibile = grp.Sum(l => l.Total);
            var imposta = grp.Sum(l => l.Tax);
            var riep = new XElement("DatiRiepilogo",
                new XElement("AliquotaIVA", Amt(grp.Key.VatRate)));
            if (grp.Key.Natura is not null)
                riep.Add(new XElement("Natura", grp.Key.Natura));
            riep.Add(
                new XElement("ImponibileImporto", Amt(imponibile)),
                new XElement("Imposta", Amt(imposta)));
            if (grp.Key.VatRate > 0)
            {
                riep.Add(new XElement("EsigibilitaIVA", "I"));
            }
            else
            {
                var norm = grp.Select(l => l.ReferenceNorm).FirstOrDefault(r => !string.IsNullOrWhiteSpace(r));
                if (!string.IsNullOrWhiteSpace(norm))
                    riep.Add(new XElement("RiferimentoNormativo", Truncate(norm, 100)));
            }
            datiBeniServizi.Add(riep);
        }

        var detPag = new XElement("DettaglioPagamento",
            new XElement("ModalitaPagamento", "MP05"));
        if (document.DueDate is not null)
            detPag.Add(new XElement("DataScadenzaPagamento", document.DueDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        var payable = document.GrossTotal - document.PrepaidAmount;
        if (payable < 0) payable = 0m;
        detPag.Add(new XElement("ImportoPagamento", Amt(payable)));

        var datiPagamento = new XElement("DatiPagamento",
            new XElement("CondizioniPagamento", "TP02"),
            detPag);

        var body = new XElement("FatturaElettronicaBody", datiGenerali, datiBeniServizi, datiPagamento);

        var root = new XElement(FatturaNs + "FatturaElettronica",
            new XAttribute(XNamespace.Xmlns + "p", FatturaNs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "ds", DsNs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xsi", XsiNs.NamespaceName),
            new XAttribute("versione", "FPR12"),
            header,
            body);

        var xdoc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var sb = new StringBuilder();
        using (var writer = XmlWriter.Create(sb, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false), OmitXmlDeclaration = false }))
        {
            xdoc.Save(writer);
        }
        return new EInvoiceDocumentResult(Id, fileName, "application/xml; charset=utf-8", sb.ToString());
    }

    private sealed record MappedLine(
        int Number,
        string Description,
        decimal Quantity,
        decimal UnitPrice,
        decimal Total,
        decimal VatRate,
        decimal Tax,
        string? Natura,
        string? ReferenceNorm);

    private static string MapTipoDocumento(string? type) => type switch
    {
        BillingDocumentType.CreditNote => "TD04",
        BillingDocumentType.PrepaymentInvoice => "TD02",
        _ => "TD01"
    };

    private static string MapNatura(BillingLineDto line)
    {
        if (line.CityTax)
            return "N1"; // Imposta di soggiorno: esclusa ex art. 15 DPR 633/72 (art. 29 D.Lgs. 10/2026)
        return (line.TaxCategory ?? "").ToUpperInvariant() switch
        {
            BillingTaxCategory.OutsideScope => "N2.2",
            BillingTaxCategory.Exempt => "N4",
            BillingTaxCategory.ReverseCharge => "N6.9",
            BillingTaxCategory.Zero => "N3.1",
            _ => "N2.2"
        };
    }

    private static string MapReferenceNorm(BillingLineDto line, string? natura) => natura switch
    {
        "N1" => "Imposta di soggiorno esclusa ex art. 15 DPR 633/72",
        "N2.2" => FirstNonEmpty(line.ExemptionReason, "Operazione non soggetta a IVA"),
        "N4" => FirstNonEmpty(line.ExemptionReason, "Operazione esente IVA"),
        "N6.9" => "Inversione contabile",
        "N3.1" => "Operazione non imponibile",
        _ => ""
    };

    private static string DeriveProgressive(BillingDocumentDto doc)
    {
        var num = doc.Number ?? doc.Id ?? "1";
        var digits = new string(num.Where(char.IsLetterOrDigit).ToArray());
        return digits.Length >= 5 ? digits[^5..] : digits.PadLeft(5, '0');
    }

    private static string ExtractVatCode(string? vat, string country)
    {
        if (string.IsNullOrWhiteSpace(vat)) return "";
        var clean = vat.Trim().Replace(" ", "").Replace("-", "").ToUpperInvariant();
        if (clean.Length > 2 && clean.StartsWith(country, StringComparison.OrdinalIgnoreCase))
            clean = clean[2..];
        return clean.Length > 28 ? clean[..28] : clean;
    }

    private static string NormalizeCountry(string? country)
    {
        if (string.IsNullOrWhiteSpace(country)) return "IT";
        var c = country.Trim().ToUpperInvariant();
        return c.Length == 2 ? c : "IT";
    }

    private static string NormalizeItalianCap(string? cap)
    {
        var digits = new string((cap ?? "").Where(char.IsDigit).ToArray());
        return digits.Length == 5 ? digits : "00100";
    }

    private static string? CombineStreet(string? street, string? number)
        => string.IsNullOrWhiteSpace(street) ? null
            : string.IsNullOrWhiteSpace(number) ? street.Trim()
            : $"{street.Trim()} {number.Trim()}";

    private static string Amt(decimal value)
        => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string FirstNonEmpty(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    private static string Truncate(string value, int max)
        => value.Length <= max ? value : value[..max];
}
