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
/// Italy-specific Natura codes (N1 for imposta di soggiorno, N2.2 outside scope, N4 exempt, N6.9 reverse charge),
/// and virtual stamp duty (DatiBollo) controlled by ApplyVirtualBollo (default on) and
/// RechargeBolloToCustomer (default off). Never invents placeholder addresses or names.
/// </summary>
public sealed class FatturaPaFormat : IEInvoiceFormat
{
    public const string Id = "fatturapa";
    public const decimal BolloThresholdEur = 77.47m;
    public const decimal BolloAmountEur = 2.00m;
    public const string BolloLineDescription = "Imposta di bollo virtuale";
    public const string BolloExemptionReason = "Imposta di bollo virtuale ex art. 15 DPR 633/72";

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

    public IReadOnlyList<EInvoiceAdditionalLine> GetAdditionalInvoiceLines(BillingDocumentDto document, SystemConfiguration config)
    {
        if (!IsActive(config))
            return Array.Empty<EInvoiceAdditionalLine>();

        var settings = config.FatturaPa!;
        if (!settings.ApplyVirtualBollo || !settings.RechargeBolloToCustomer)
            return Array.Empty<EInvoiceAdditionalLine>();

        if (!string.Equals(document.Type, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(document.Type, BillingDocumentType.FinalInvoice, StringComparison.OrdinalIgnoreCase))
            return Array.Empty<EInvoiceAdditionalLine>();

        var lines = document.Lines ?? [];
        if (lines.Any(IsBolloLine))
            return Array.Empty<EInvoiceAdditionalLine>();

        var bolloBase = ComputeBolloBase(lines);
        if (bolloBase <= BolloThresholdEur)
            return Array.Empty<EInvoiceAdditionalLine>();

        return
        [
            new EInvoiceAdditionalLine(
                Description: BolloLineDescription,
                Amount: BolloAmountEur,
                TaxCategory: BillingTaxCategory.OutsideScope,
                ExemptionReason: BolloExemptionReason)
        ];
    }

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

        var seller = document.Seller;
        var sellerName = FirstNonEmpty(seller?.Name, config.Settings?.GetValueOrDefault("HotelName"));
        var sellerStreet = FirstNonEmpty(CombineStreet(seller?.Street, seller?.StreetNumber), config.Settings?.GetValueOrDefault("HotelAddress"));
        var sellerCapRaw = FirstNonEmpty(seller?.PostalCode, config.Settings?.GetValueOrDefault("HotelPostalCode"), config.Settings?.GetValueOrDefault("HotelPostcode"));
        var sellerCity = FirstNonEmpty(seller?.City, config.Settings?.GetValueOrDefault("HotelCity"));
        var sellerCountry = NormalizeCountry(FirstNonEmpty(seller?.Country, config.Settings?.GetValueOrDefault("HotelCountry"), config.Settings?.GetValueOrDefault("Country")));

        var buyer = document.InvoiceRecipient ?? document.Payer;
        var buyerName = FirstNonEmpty(buyer?.Name);
        var buyerStreet = FirstNonEmpty(CombineStreet(buyer?.Street, buyer?.StreetNumber));
        var buyerCapRaw = FirstNonEmpty(buyer?.PostalCode);
        var buyerCity = FirstNonEmpty(buyer?.City);
        var buyerCountry = NormalizeCountry(buyer?.Country);

        var missing = new List<string>();
        if (string.IsNullOrWhiteSpace(sellerName)) missing.Add("Seller.Name");
        if (string.IsNullOrWhiteSpace(sellerStreet)) missing.Add("Seller.Street");
        if (string.IsNullOrWhiteSpace(sellerCapRaw) || !IsFiveDigits(sellerCapRaw)) missing.Add("Seller.PostalCode");
        if (string.IsNullOrWhiteSpace(sellerCity)) missing.Add("Seller.City");
        if (string.IsNullOrWhiteSpace(sellerCountry)) missing.Add("Seller.Country");

        if (string.IsNullOrWhiteSpace(buyerName)) missing.Add("Buyer.Name");
        if (string.IsNullOrWhiteSpace(buyerStreet)) missing.Add("Buyer.Street");
        if (string.IsNullOrWhiteSpace(buyerCountry))
        {
            missing.Add("Buyer.Country");
            if (string.IsNullOrWhiteSpace(buyerCapRaw))
                missing.Add("Buyer.PostalCode");
        }
        else if (string.Equals(buyerCountry, "IT", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(buyerCapRaw) || !IsFiveDigits(buyerCapRaw))
                missing.Add("Buyer.PostalCode");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(buyerCapRaw))
                missing.Add("Buyer.PostalCode");
        }
        if (string.IsNullOrWhiteSpace(buyerCity)) missing.Add("Buyer.City");

        if (missing.Count > 0)
            throw new InvalidOperationException("Cannot generate FatturaPA XML: missing required fields: " + string.Join(", ", missing) + ".");

        var isForeignBuyer = !string.Equals(buyerCountry, "IT", StringComparison.OrdinalIgnoreCase);
        var sellerCap = DigitsOnly(sellerCapRaw);
        var buyerCap = isForeignBuyer
            ? (IsFiveDigits(buyerCapRaw) ? DigitsOnly(buyerCapRaw) : "00000")
            : DigitsOnly(buyerCapRaw);

        string codiceDestinatario;
        string? pecDestinatario = null;
        if (isForeignBuyer)
        {
            codiceDestinatario = "XXXXXXX";
        }
        else if (FatturaPaValidator.IsValidCodiceDestinatario(buyer?.SdiCode))
        {
            codiceDestinatario = buyer!.SdiCode!.Trim().ToUpperInvariant();
        }
        else
        {
            codiceDestinatario = "0000000";
            if (!string.IsNullOrWhiteSpace(buyer?.Pec))
                pecDestinatario = buyer.Pec.Trim();
        }

        var tipoDocumento = MapTipoDocumento(document.Type);
        var currency = string.IsNullOrWhiteSpace(document.Currency) ? "EUR" : document.Currency.Trim().ToUpperInvariant();
        var issueDate = (document.IssuedUtc ?? DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var docNumber = FirstNonEmpty(document.Number, document.Id, "1");

        // Map each line to FatturaPA rate + Natura
        var mappedLines = new List<MappedLine>();
        var rawLines = document.Lines ?? [];
        var lineNo = 1;
        foreach (var line in rawLines)
        {
            var rate = Math.Round(line.TaxRate, 2, MidpointRounding.AwayFromZero);
            var natura = rate == 0m ? MapNatura(line) : null;
            var qty = line.Quantity == 0m ? 1m : line.Quantity;
            var lineTotal = line.Net;
            var unitPrice = qty == 1m ? lineTotal : Math.Round(lineTotal / qty, 2, MidpointRounding.AwayFromZero);
            mappedLines.Add(new MappedLine(
                lineNo++,
                Truncate(FirstNonEmpty(line.Description, "Soggiorno"), 1000),
                qty,
                unitPrice,
                lineTotal,
                line.Tax,
                rate,
                natura,
                MapReferenceNorm(line, natura),
                IsBolloLine(line)));
        }

        // Virtual stamp duty (Bollo virtuale): EUR 2.00 when ApplyVirtualBollo is on and non-bollo exempt/non-subject lines > 77.47
        var bolloBase = mappedLines
            .Where(l => !l.IsBollo && l.Natura is not null && BolloNaturaCodes.Contains(l.Natura))
            .Sum(l => l.Total);
        var requiresBollo = settings.ApplyVirtualBollo && bolloBase > BolloThresholdEur;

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
                new XElement("IdPaese", sellerCountry),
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
                new XElement("Nazione", sellerCountry)));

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
                new XElement("ImportoBollo", Amt(BolloAmountEur))));
        }
        datiGenDoc.Add(new XElement("ImportoTotaleDocumento", Amt(document.GrossTotal)));

        var datiGenerali = new XElement("DatiGenerali", datiGenDoc);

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
            var riep = new XElement("DatiRiepilogo",
                new XElement("AliquotaIVA", Amt(grp.Key.VatRate)));
            if (grp.Key.Natura is not null)
                riep.Add(new XElement("Natura", grp.Key.Natura));
            riep.Add(
                new XElement("ImponibileImporto", Amt(grp.Sum(l => l.Total))),
                new XElement("Imposta", Amt(grp.Sum(l => l.Tax))));
            if (grp.Key.Natura is null)
            {
                riep.Add(new XElement("EsigibilitaIVA", "I"));
            }
            else
            {
                var norm = grp.Select(l => l.ReferenceNorm).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
                if (!string.IsNullOrWhiteSpace(norm))
                    riep.Add(new XElement("RiferimentoNormativo", Truncate(norm, 100)));
            }
            datiBeniServizi.Add(riep);
        }

        var body = new XElement("FatturaElettronicaBody", datiGenerali, datiBeniServizi);
        if (document.GrossTotal > 0m)
        {
            var due = document.DueDate ?? DateOnly.FromDateTime(document.IssuedUtc ?? DateTime.UtcNow);
            body.Add(new XElement("DatiPagamento",
                new XElement("CondizioniPagamento", "TP02"),
                new XElement("DettaglioPagamento",
                    new XElement("ModalitaPagamento", "MP05"),
                    new XElement("DataScadenzaPagamento", due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    new XElement("ImportoPagamento", Amt(document.GrossTotal)))));
        }

        var root = new XElement(FatturaNs + "FatturaElettronica",
            new XAttribute(XNamespace.Xmlns + "p", FatturaNs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "ds", DsNs.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "xsi", XsiNs.NamespaceName),
            new XAttribute("versione", "FPR12"),
            header,
            body);

        var xdoc = new XDocument(new XDeclaration("1.0", "UTF-8", null), root);
        using var sw = new Utf8StringWriter();
        using (var xw = XmlWriter.Create(sw, new XmlWriterSettings { Indent = true, Encoding = Encoding.UTF8, OmitXmlDeclaration = false }))
            xdoc.Save(xw);

        return new EInvoiceDocumentResult(Id, fileName, "application/xml; charset=utf-8", sw.ToString());
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }

    private sealed record MappedLine(
        int Number,
        string Description,
        decimal Quantity,
        decimal UnitPrice,
        decimal Total,
        decimal Tax,
        decimal VatRate,
        string? Natura,
        string ReferenceNorm,
        bool IsBollo);

    private static decimal ComputeBolloBase(IEnumerable<BillingLineDto> lines)
    {
        var total = 0m;
        foreach (var line in lines)
        {
            if (IsBolloLine(line))
                continue;
            var rate = Math.Round(line.TaxRate, 2, MidpointRounding.AwayFromZero);
            if (rate != 0m)
                continue;
            var natura = MapNatura(line);
            if (BolloNaturaCodes.Contains(natura))
                total += line.Net;
        }
        return total;
    }

    private static bool IsBolloLine(BillingLineDto line)
        => string.Equals(line.Description, BolloLineDescription, StringComparison.OrdinalIgnoreCase)
            || string.Equals(line.ExemptionReason, BolloExemptionReason, StringComparison.OrdinalIgnoreCase);

    private static string MapTipoDocumento(string? docType) => docType switch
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
            return clean[2..];
        return clean;
    }

    private static string NormalizeCountry(string? country)
    {
        if (string.IsNullOrWhiteSpace(country)) return "";
        var c = country.Trim().ToUpperInvariant();
        if (c.Length == 2) return c;
        return c switch
        {
            "ITALY" or "ITALIA" => "IT",
            "GERMANY" or "DEUTSCHLAND" => "DE",
            "AUSTRIA" or "ÖSTERREICH" or "OSTERREICH" => "AT",
            "SWITZERLAND" or "SCHWEIZ" or "SUISSE" or "SVIZZERA" => "CH",
            "SPAIN" or "ESPAÑA" or "ESPANA" => "ES",
            "FRANCE" => "FR",
            _ => ""
        };
    }

    private static string DigitsOnly(string value)
        => new(value.Where(char.IsDigit).ToArray());

    private static bool IsFiveDigits(string? value)
        => !string.IsNullOrWhiteSpace(value) && DigitsOnly(value).Length == 5;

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
