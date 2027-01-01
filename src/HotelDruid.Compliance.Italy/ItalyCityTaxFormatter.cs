using System.Globalization;
using System.Text;
using System.Text.Json;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy;

/// <summary>
/// Generates Italian Imposta di Soggiorno deliverables built on HotelDruid's existing city tax ledger/billing data:
/// 1. Periodic municipal return (monthly or quarterly CSV)
/// 2. Annual MEF declaration data (D.M. 29 aprile 2022, Specifica Tecnica v3, due 30 June of following year)
/// </summary>
public static class ItalyCityTaxFormatter
{
    public const string MefSpecUrl = "https://www.finanze.gov.it/export/sites/finanze/.galleries/Documenti/Fiscalita-locale/IMPOSTA-DI-SOGGIORNO-SPECIFICA-TECNICA_versione-3-a.pdf";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static ComplianceValidationResult Validate(string obligationId, ComplianceGenerationContext context)
    {
        var missing = new List<ComplianceMissingItem>();
        var settings = context.Configuration.Compliance?.Italy?.CityTax;
        var cfgErr = ItalyComplianceRegistration.ValidateCityTax(settings);
        if (cfgErr is not null)
        {
            missing.Add(new ComplianceMissingItem(
                obligationId,
                "hotel",
                "system",
                "Hotel configuration",
                "Compliance.Italy.CityTax",
                cfgErr));
        }

        if (string.Equals(obligationId, ItalyComplianceRegistration.CityTaxAnnualObligationId, StringComparison.OrdinalIgnoreCase))
        {
            var fiscalCode = ResolveTaxPayerFiscalCode(context);
            if (string.IsNullOrWhiteSpace(fiscalCode))
            {
                missing.Add(new ComplianceMissingItem(
                    obligationId,
                    "hotel",
                    "system",
                    "Hotel configuration",
                    "Compliance.Italy.CityTax.TaxPayerFiscalCode",
                    "Annual MEF declaration requires TaxPayerFiscalCode (Codice Fiscale or Partita IVA of the accommodation manager)."));
            }
        }

        if (context.PeriodTo < context.PeriodFrom)
        {
            missing.Add(new ComplianceMissingItem(
                obligationId,
                "period",
                "period",
                "Reporting period",
                "PeriodTo",
                "PeriodTo must be on or after PeriodFrom."));
        }

        return new ComplianceValidationResult(missing.Count == 0, missing);
    }

    public static ComplianceGeneratedDocument GeneratePeriodic(ComplianceGenerationContext context)
    {
        var validation = Validate(ItalyComplianceRegistration.CityTaxPeriodicObligationId, context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Italy!.CityTax!;
        var stays = GetStaysInPeriod(context).ToList();
        var invoiceByBooking = context.Invoices
            .Where(i => !string.IsNullOrWhiteSpace(i.BookingId))
            .GroupBy(i => i.BookingId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.CityTaxTotal), StringComparer.OrdinalIgnoreCase);

        var sb = new StringBuilder();
        sb.Append("BookingId,ArrivalDate,DepartureDate,NightsInPeriod,Guests,TaxableNights,ExemptNights,ExemptionCodes,CityTaxCollected,Currency").Append("\r\n");

        var totalTaxableNights = 0;
        var totalExemptNights = 0;
        decimal totalCollected = 0m;
        var exemptionsByCode = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var currency = context.Configuration.DefaultCurrency ?? "EUR";

        foreach (var stay in stays)
        {
            var nights = ComputeNightsInPeriod(stay, context.PeriodFrom, context.PeriodTo);
            if (nights <= 0)
                continue;

            var (taxable, exempt, codes) = SplitTaxableAndExemptNights(stay, nights, exemptionsByCode);
            var collected = stay.CityTaxTotal > 0
                ? stay.CityTaxTotal
                : (invoiceByBooking.TryGetValue(stay.BookingId, out var invTax) ? invTax : 0m);

            totalTaxableNights += taxable;
            totalExemptNights += exempt;
            totalCollected += collected;

            sb.Append(string.Join(",",
                Csv(stay.BookingId),
                stay.ArrivalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                stay.DepartureDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                nights.ToString(CultureInfo.InvariantCulture),
                Math.Max(1, stay.Guests.Count > 0 ? stay.Guests.Count : stay.GuestCount).ToString(CultureInfo.InvariantCulture),
                taxable.ToString(CultureInfo.InvariantCulture),
                exempt.ToString(CultureInfo.InvariantCulture),
                Csv(string.Join(";", codes)),
                collected.ToString("0.00", CultureInfo.InvariantCulture),
                Csv(currency))).Append("\r\n");
        }

        var docId = $"it-citytax-periodic-{context.PeriodFrom:yyyyMMdd}-{context.PeriodTo:yyyyMMdd}-{context.UtcNow:yyyyMMddHHmmss}";
        var fileName = $"imposta-soggiorno-{context.PeriodFrom:yyyy-MM-dd}_to_{context.PeriodTo:yyyy-MM-dd}.csv";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: ItalyComplianceRegistration.CountryCode,
            ObligationId: ItalyComplianceRegistration.CityTaxPeriodicObligationId,
            Format: "italy-city-tax-periodic-csv",
            FileName: fileName,
            ContentType: "text/csv; charset=utf-8",
            Content: sb.ToString(),
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: context.PeriodFrom,
            PeriodTo: context.PeriodTo,
            RecordCount: stays.Count,
            DryRun: true,
            Status: "generated",
            Summary: new Dictionary<string, object?>
            {
                ["municipalityName"] = settings.MunicipalityName,
                ["cadastralCode"] = settings.CadastralCode!.Trim().ToUpperInvariant(),
                ["reportingPeriod"] = (settings.ReportingPeriod ?? "quarterly").Trim().ToLowerInvariant(),
                ["staysCount"] = stays.Count,
                ["totalTaxableNights"] = totalTaxableNights,
                ["totalExemptNights"] = totalExemptNights,
                ["totalCityTaxCollected"] = Math.Round(totalCollected, 2),
                ["currency"] = currency,
                ["exemptionsByCode"] = exemptionsByCode
            });
    }

    public static ComplianceGeneratedDocument GenerateAnnualMef(ComplianceGenerationContext context)
    {
        var validation = Validate(ItalyComplianceRegistration.CityTaxAnnualObligationId, context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Italy!.CityTax!;
        var year = context.PeriodFrom.Year;
        var yearStart = new DateOnly(year, 1, 1);
        var yearEnd = new DateOnly(year, 12, 31);
        var fiscalCode = ResolveTaxPayerFiscalCode(context)!;
        var currency = context.Configuration.DefaultCurrency ?? "EUR";

        var invoiceByBooking = context.Invoices
            .Where(i => !string.IsNullOrWhiteSpace(i.BookingId) && i.IssueDate.Year == year)
            .GroupBy(i => i.BookingId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.CityTaxTotal), StringComparer.OrdinalIgnoreCase);

        var quarters = new List<object>();
        var annualTaxable = 0;
        var annualExempt = 0;
        decimal annualCollected = 0m;
        var annualStays = 0;

        for (var q = 1; q <= 4; q++)
        {
            var qStart = new DateOnly(year, (q - 1) * 3 + 1, 1);
            var qEnd = qStart.AddMonths(3).AddDays(-1);
            var qStays = context.Stays
                .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                            && s.ArrivalDate <= qEnd && s.DepartureDate > qStart)
                .ToList();

            var qTaxable = 0;
            var qExempt = 0;
            decimal qCollected = 0m;
            var qExemptions = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);

            foreach (var stay in qStays)
            {
                var nights = ComputeNightsInPeriod(stay, qStart, qEnd);
                if (nights <= 0) continue;
                var (taxable, exempt, _) = SplitTaxableAndExemptNights(stay, nights, qExemptions);
                qTaxable += taxable;
                qExempt += exempt;

                // Attribute stay city tax to the quarter of departure (or arrival if single quarter)
                if (stay.DepartureDate >= qStart && stay.DepartureDate <= qEnd.AddDays(1))
                {
                    var collected = stay.CityTaxTotal > 0
                        ? stay.CityTaxTotal
                        : (invoiceByBooking.TryGetValue(stay.BookingId, out var invTax) ? invTax : 0m);
                    qCollected += collected;
                }
            }

            annualTaxable += qTaxable;
            annualExempt += qExempt;
            annualCollected += qCollected;
            annualStays += qStays.Count;

            quarters.Add(new
            {
                trimestre = $"Q{q}",
                dal = qStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                al = qEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                numeroSoggiorni = qStays.Count,
                presenzeImponibili = qTaxable,
                presenzeEsenti = qExempt,
                esenzioniPerCodice = qExemptions,
                impostaRiscossa = Math.Round(qCollected, 2)
            });
        }

        var payload = new
        {
            spec = "MEF Dichiarazione Imposta di Soggiorno (D.M. 29/04/2022 - Specifica Tecnica v3)",
            codiceFiscaleGestore = fiscalCode,
            codiceCatastaleComune = settings.CadastralCode!.Trim().ToUpperInvariant(),
            comune = settings.MunicipalityName!.Trim(),
            denominazioneStruttura = context.HotelName ?? "",
            categoriaStruttura = settings.StructureCategory ?? "",
            annoImposta = year,
            scadenzaPresentazione = $"{year + 1}-06-30",
            valuta = currency,
            trimestri = quarters,
            totaliAnnuali = new
            {
                presenzeImponibili = annualTaxable,
                presenzeEsenti = annualExempt,
                impostaRiscossa = Math.Round(annualCollected, 2)
            }
        };

        var json = JsonSerializer.Serialize(payload, JsonOptions).Replace("\r\n", "\n") + "\n";
        var docId = $"it-citytax-mef-{year}-{context.UtcNow:yyyyMMddHHmmss}";
        var fileName = $"mef-imposta-soggiorno-{year}.json";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: ItalyComplianceRegistration.CountryCode,
            ObligationId: ItalyComplianceRegistration.CityTaxAnnualObligationId,
            Format: "italy-mef-city-tax-annual-json",
            FileName: fileName,
            ContentType: "application/json; charset=utf-8",
            Content: json,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: yearStart,
            PeriodTo: yearEnd,
            RecordCount: annualStays,
            DryRun: true,
            Status: "generated",
            Summary: new Dictionary<string, object?>
            {
                ["taxYear"] = year,
                ["filingDeadline"] = $"{year + 1}-06-30",
                ["municipalityName"] = settings.MunicipalityName!.Trim(),
                ["cadastralCode"] = settings.CadastralCode!.Trim().ToUpperInvariant(),
                ["taxPayerFiscalCode"] = fiscalCode,
                ["annualTaxableNights"] = annualTaxable,
                ["annualExemptNights"] = annualExempt,
                ["annualCityTaxCollected"] = Math.Round(annualCollected, 2),
                ["currency"] = currency
            });
    }

    private static string? ResolveTaxPayerFiscalCode(ComplianceGenerationContext context)
    {
        var explicitCode = context.Configuration.Compliance?.Italy?.CityTax?.TaxPayerFiscalCode;
        if (!string.IsNullOrWhiteSpace(explicitCode))
            return explicitCode.Trim().ToUpperInvariant();
        var piva = context.Configuration.FatturaPa?.PartitaIva;
        return !string.IsNullOrWhiteSpace(piva) ? piva.Trim().ToUpperInvariant() : null;
    }

    private static IEnumerable<ComplianceStaySnapshot> GetStaysInPeriod(ComplianceGenerationContext context)
        => context.Stays
            .Where(s => !string.Equals(s.Status, "cancelled", StringComparison.OrdinalIgnoreCase)
                        && s.ArrivalDate <= context.PeriodTo
                        && s.DepartureDate > context.PeriodFrom)
            .OrderBy(s => s.ArrivalDate)
            .ThenBy(s => s.BookingId, StringComparer.Ordinal);

    private static int ComputeNightsInPeriod(ComplianceStaySnapshot stay, DateOnly from, DateOnly to)
    {
        var start = stay.ArrivalDate > from ? stay.ArrivalDate : from;
        var endExclusive = stay.DepartureDate < to.AddDays(1) ? stay.DepartureDate : to.AddDays(1);
        return Math.Max(0, endExclusive.DayNumber - start.DayNumber);
    }

    private static (int Taxable, int Exempt, List<string> Codes) SplitTaxableAndExemptNights(
        ComplianceStaySnapshot stay,
        int nights,
        SortedDictionary<string, int> exemptionsByCode)
    {
        if (stay.Guests.Count == 0)
            return (nights * Math.Max(1, stay.GuestCount), 0, new List<string>());

        var taxable = 0;
        var exempt = 0;
        var codes = new List<string>();
        foreach (var guest in stay.Guests)
        {
            var exemption = ItalyComplianceFields.GetBag(guest, ItalyComplianceFields.CityTaxExemptionCode);
            if (exemption is not null)
            {
                exempt += nights;
                var code = exemption.ToUpperInvariant();
                codes.Add(code);
                exemptionsByCode[code] = exemptionsByCode.GetValueOrDefault(code) + nights;
            }
            else
            {
                taxable += nights;
            }
        }
        return (taxable, exempt, codes);
    }

    private static string Csv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }
}
