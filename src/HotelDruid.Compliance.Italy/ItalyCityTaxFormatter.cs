using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Compliance.Italy;

/// <summary>
/// Generates Italian Imposta di Soggiorno deliverables built on HotelDruid's existing city tax ledger/billing data:
/// 1. Periodic municipal return (monthly or quarterly internal CSV until a specific municipality format is chosen)
/// 2. Annual MEF fixed-width 1,900-char declaration file (D.M. 29 aprile 2022, Specifica Tecnica v3 del 13 giugno 2022,
///    due 30 June of the following year; Records A, B, C, D, E, Z).
/// </summary>
public static partial class ItalyCityTaxFormatter
{
    public const int MefRecordLength = 1900;
    public const string MefSpecUrl = "https://www.finanze.gov.it/export/sites/finanze/.galleries/Documenti/Fiscalita-locale/IMPOSTA-DI-SOGGIORNO-SPECIFICA-TECNICA_versione-3-a.pdf";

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
            ValidateAnnualMef(settings, context, missing);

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

    private static void ValidateAnnualMef(
        ItalyCityTaxSettingsDto? settings,
        ComplianceGenerationContext context,
        List<ComplianceMissingItem> missing)
    {
        void Add(string field, string msg) => missing.Add(new ComplianceMissingItem(
            ItalyComplianceRegistration.CityTaxAnnualObligationId, "hotel", "system", "Hotel configuration", field, msg));

        if (context.PeriodFrom.Year < 2020)
            Add("PeriodFrom", "MEF Imposta di Soggiorno declaration requires tax year >= 2020.");

        var fiscalCode = ResolveTaxPayerFiscalCode(context);
        if (string.IsNullOrWhiteSpace(fiscalCode) || !FiscalCodeRegex().IsMatch(fiscalCode))
            Add("Compliance.Italy.CityTax.TaxPayerFiscalCode", "Annual MEF declaration requires a valid 11-digit or 16-character Codice Fiscale / Partita IVA.");

        var vat11 = ResolvePartitaIva11(context);
        if (string.IsNullOrWhiteSpace(vat11))
            Add("Compliance.Italy.CityTax.TaxPayerFiscalCode", "Annual MEF declaration for a commercial accommodation requires an 11-digit Partita IVA (in TaxPayerFiscalCode or FatturaPa.PartitaIva).");

        var province = settings?.MunicipalityProvince?.Trim();
        if (string.IsNullOrWhiteSpace(province) || !TwoLetterRegex().IsMatch(province))
            Add("Compliance.Italy.CityTax.MunicipalityProvince", "Annual MEF declaration requires a 2-letter Italian MunicipalityProvince code (e.g. MI, RM).");

        var legalName = ResolveLegalName(settings, context);
        if (string.IsNullOrWhiteSpace(legalName))
            Add("Compliance.Italy.CityTax.ManagerLegalName", "Annual MEF declaration requires ManagerLegalName (Denominazione / Ragione sociale) or HotelName.");

        if (string.IsNullOrWhiteSpace(settings?.ManagerEmail))
            Add("Compliance.Italy.CityTax.ManagerEmail", "Annual MEF declaration requires ManagerEmail (PEO, Record B field 20 & Record C field 20).");

        if (string.IsNullOrWhiteSpace(settings?.ManagerPhone))
            Add("Compliance.Italy.CityTax.ManagerPhone", "Annual MEF declaration requires ManagerPhone (Telefono, Record B field 21 & Record C field 21).");

        if (string.IsNullOrWhiteSpace(settings?.Street))
            Add("Compliance.Italy.CityTax.Street", "Annual MEF declaration requires Street (Via/Piazza, Record B & Record C).");

        if (string.IsNullOrWhiteSpace(settings?.StreetNumber))
            Add("Compliance.Italy.CityTax.StreetNumber", "Annual MEF declaration requires StreetNumber (Numero civico, e.g. '10' or 'SNC').");

        var cap = settings?.PostalCode?.Trim();
        if (string.IsNullOrWhiteSpace(cap) || !FiveDigitCapRegex().IsMatch(cap))
            Add("Compliance.Italy.CityTax.PostalCode", "Annual MEF declaration requires a 5-digit Italian PostalCode (C.A.P.).");

        var ateco = settings?.AtecoCode?.Trim();
        if (string.IsNullOrWhiteSpace(ateco) || ateco.Length > 8)
            Add("Compliance.Italy.CityTax.AtecoCode", "Annual MEF declaration requires an ATECO activity code (max 8 chars, e.g. '551000').");

        var declType = (settings?.DeclarationType ?? "N").Trim().ToUpperInvariant();
        if (declType is not ("N" or "S"))
            Add("Compliance.Italy.CityTax.DeclarationType", "Annual MEF DeclarationType must be 'N' (Nuova) or 'S' (Sostitutiva).");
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
        var totalCappedNights = 0;
        var ordinaryGuests = 0;
        var exemptGuests = 0;
        decimal totalCollected = 0m;
        var exemptionsByCode = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var currency = context.Configuration.DefaultCurrency ?? "EUR";
        var ratesUsed = new HashSet<decimal>();

        foreach (var stay in stays)
        {
            var nights = ComputeNightsInPeriod(stay, context.PeriodFrom, context.PeriodTo);
            if (nights <= 0)
                continue;

            var resolvedRate = ComplianceTaxRateResolver.Resolve(context.TaxRateTable, stay.ArrivalDate, settings.StructureCategoryCode);
            var maxNights = resolvedRate?.MaxTaxableNights is > 0 ? resolvedRate.MaxTaxableNights.Value : int.MaxValue;
            var billableNights = Math.Min(nights, maxNights);
            var cappedPerGuest = Math.Max(0, nights - billableNights);

            var (taxable, exempt, codes) = SplitTaxableAndExemptNights(stay, billableNights, exemptionsByCode);
            var stayGuestCount = Math.Max(1, stay.Guests.Count > 0 ? stay.Guests.Count : stay.GuestCount);
            var stayExemptGuests = stay.Guests.Count(g => ItalyComplianceFields.GetBag(g, ItalyComplianceFields.CityTaxExemptionCode) is not null);
            var stayOrdinaryGuests = Math.Max(0, stayGuestCount - stayExemptGuests);
            ordinaryGuests += stayOrdinaryGuests;
            exemptGuests += stayExemptGuests;
            totalCappedNights += cappedPerGuest * stayOrdinaryGuests;

            decimal collected;
            if (stay.CityTaxTotal > 0)
                collected = stay.CityTaxTotal;
            else if (invoiceByBooking.TryGetValue(stay.BookingId, out var invTax) && invTax > 0)
                collected = invTax;
            else if (resolvedRate is not null && string.Equals(resolvedRate.RateType, "fixed", StringComparison.OrdinalIgnoreCase))
                collected = Math.Round(taxable * (resolvedRate.Amount + resolvedRate.MunicipalSurcharge), 2, MidpointRounding.AwayFromZero);
            else
                collected = 0m;

            if (resolvedRate is not null)
                ratesUsed.Add(resolvedRate.Amount);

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
                ["totalCappedNights"] = totalCappedNights,
                ["ordinaryGuests"] = ordinaryGuests,
                ["exemptGuests"] = exemptGuests,
                ["totalCityTaxCollected"] = Math.Round(totalCollected, 2),
                ["currency"] = currency,
                ["exemptionsByCode"] = exemptionsByCode,
                ["rateTableKey"] = context.TaxRateTable?.MunicipalityKey,
                ["rateTableStatus"] = context.TaxRateTable?.Status,
                ["portalName"] = context.TaxRateTable?.PortalName,
                ["effectiveRatesApplied"] = ratesUsed.OrderBy(r => r).ToList()
            });
    }

    public static ComplianceGeneratedDocument GenerateAnnualMef(ComplianceGenerationContext context)
    {
        var validation = Validate(ItalyComplianceRegistration.CityTaxAnnualObligationId, context);
        if (!validation.IsValid)
            throw new ComplianceValidationException(validation);

        var settings = context.Configuration.Compliance!.Italy!.CityTax!;
        var year = context.PeriodFrom.Year;
        var declarationYear = Math.Max(context.UtcNow.Year, year + 1);
        var fiscalCode = ResolveTaxPayerFiscalCode(context)!;
        var vat11 = ResolvePartitaIva11(context)!;
        var legalName = ResolveLegalName(settings, context)!;
        var structureName = string.IsNullOrWhiteSpace(context.HotelName) ? legalName : context.HotelName!.Trim();
        var municipality = settings.MunicipalityName!.Trim();
        var province = settings.MunicipalityProvince!.Trim().ToUpperInvariant();
        var cadastral = settings.CadastralCode!.Trim().ToUpperInvariant();
        var declType = (settings.DeclarationType ?? "N").Trim().ToUpperInvariant();
        var currency = context.Configuration.DefaultCurrency ?? "EUR";

        var invoiceByBooking = context.Invoices
            .Where(i => !string.IsNullOrWhiteSpace(i.BookingId) && i.IssueDate.Year == year)
            .GroupBy(i => i.BookingId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.CityTaxTotal), StringComparer.OrdinalIgnoreCase);

        var quarterSummaries = new List<object>();
        var quarterFields = new List<(string Rates, string OrdinaryNights, long ExemptNights)>(4);
        var annualTaxable = 0;
        var annualExempt = 0;
        decimal annualCollected = 0m;
        var overflowRateNotes = new List<string>();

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
            var nightsByRate = new SortedDictionary<decimal, int>();

            foreach (var stay in qStays)
            {
                var nights = ComputeNightsInPeriod(stay, qStart, qEnd);
                if (nights <= 0) continue;
                var (taxable, exempt, _) = SplitTaxableAndExemptNights(stay, nights, qExemptions);
                qTaxable += taxable;
                qExempt += exempt;

                var stayCollected = stay.CityTaxTotal > 0
                    ? stay.CityTaxTotal
                    : (invoiceByBooking.TryGetValue(stay.BookingId, out var invTax) ? invTax : 0m);

                if (stay.DepartureDate >= qStart && stay.DepartureDate <= qEnd.AddDays(1))
                    qCollected += stayCollected;

                if (taxable > 0)
                {
                    var totalStayNights = Math.Max(1, stay.DepartureDate.DayNumber - stay.ArrivalDate.DayNumber);
                    var (stayTaxableTotal, _, _) = SplitTaxableAndExemptNights(stay, totalStayNights, new SortedDictionary<string, int>());
                    var rate = stayCollected > 0 && stayTaxableTotal > 0
                        ? Math.Round(stayCollected / stayTaxableTotal, 2, MidpointRounding.AwayFromZero)
                        : (settings.StandardRatePerNight ?? 0m);
                    nightsByRate[rate] = nightsByRate.GetValueOrDefault(rate) + taxable;
                }
            }

            string ratesField;
            string nightsField;
            if (nightsByRate.Count == 0)
            {
                ratesField = FormatItalianRate(settings.StandardRatePerNight ?? 0m);
                nightsField = "0";
            }
            else
            {
                var ordered = nightsByRate.ToList();
                var top3 = ordered.Take(3).ToList();
                ratesField = string.Join(";", top3.Select(kv => FormatItalianRate(kv.Key)));
                nightsField = string.Join(";", top3.Select(kv => kv.Value.ToString(CultureInfo.InvariantCulture)));
                if (ordered.Count > 3)
                {
                    var extra = string.Join("; ", ordered.Skip(3).Select(kv => $"{FormatItalianRate(kv.Key)} EUR x {kv.Value}"));
                    overflowRateNotes.Add($"Q{q} TARIFFE AGGIUNTIVE: {extra}");
                }
            }

            quarterFields.Add((ratesField, nightsField, qExempt));
            annualTaxable += qTaxable;
            annualExempt += qExempt;
            annualCollected += qCollected;

            quarterSummaries.Add(new Dictionary<string, object?>
            {
                ["trimestre"] = $"Q{q}",
                ["dal"] = qStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["al"] = qEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["numeroSoggiorni"] = qStays.Count,
                ["impostaApplicataANotte"] = ratesField,
                ["presenzeImponibili"] = qTaxable,
                ["presenzeEsenti"] = qExempt,
                ["esenzioniPerCodice"] = qExemptions,
                ["impostaRiscossa"] = Math.Round(qCollected, 2)
            });
        }

        // Art. 1, c. 166, L. 296/2006: round down if fraction <= 0.49, up if >= 0.50
        var roundedAnnualEuro = RoundMefEuro(annualCollected);

        var notesParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(settings.GeneralNotes))
            notesParts.Add(settings.GeneralNotes.Trim());
        notesParts.AddRange(overflowRateNotes);
        var generalNotes = string.Join(" | ", notesParts);

        var recordA = BuildRecordA(fiscalCode);
        var recordB = BuildRecordB(fiscalCode, vat11, declarationYear, year, declType, municipality, province, cadastral, legalName, settings);
        var recordC = BuildRecordC(fiscalCode, vat11, structureName, municipality, province, settings, quarterFields);
        var recordD = BuildRecordD(fiscalCode, settings.PaymentReferences, roundedAnnualEuro);
        var recordE = BuildRecordE(fiscalCode, generalNotes);
        var recordZ = BuildRecordZ(cCount: 1, eCount: 1);

        var content = string.Concat(recordA, recordB, recordC, recordD, recordE, recordZ);
        var docId = $"it-citytax-mef-{year}-{context.UtcNow:yyyyMMddHHmmss}";
        var fileName = $"mef-imposta-soggiorno-{year}.txt";

        return new ComplianceGeneratedDocument(
            DocumentId: docId,
            CountryCode: ItalyComplianceRegistration.CountryCode,
            ObligationId: ItalyComplianceRegistration.CityTaxAnnualObligationId,
            Format: "italy-mef-city-tax-annual-fixed-1900",
            FileName: fileName,
            ContentType: "text/plain; charset=iso-8859-1",
            Content: content,
            GeneratedAtUtc: context.UtcNow,
            PeriodFrom: new DateOnly(year, 1, 1),
            PeriodTo: new DateOnly(year, 12, 31),
            RecordCount: 6,
            DryRun: true,
            Status: "generated",
            Summary: new Dictionary<string, object?>
            {
                ["spec"] = "MEF Dichiarazione Imposta di Soggiorno — Specifica Tecnica v3 (13 giugno 2022)",
                ["recordLength"] = MefRecordLength,
                ["recordTypes"] = new[] { "A", "B", "C", "D", "E", "Z" },
                ["declarationYear"] = declarationYear,
                ["taxYear"] = year,
                ["declarationType"] = declType,
                ["filingDeadline"] = $"{year + 1}-06-30",
                ["municipalityName"] = municipality,
                ["municipalityProvince"] = province,
                ["cadastralCode"] = cadastral,
                ["taxPayerFiscalCode"] = fiscalCode,
                ["partitaIva"] = vat11,
                ["annualTaxableNights"] = annualTaxable,
                ["annualExemptNights"] = annualExempt,
                ["annualCityTaxCollected"] = Math.Round(annualCollected, 2),
                ["annualCityTaxRoundedEuro"] = roundedAnnualEuro,
                ["currency"] = currency,
                ["quarters"] = quarterSummaries
            });
    }

    /// <summary>Art. 1, c. 166, L. 296/2006: round down for fractions up to 0.49, up from 0.50.</summary>
    public static long RoundMefEuro(decimal amount)
        => amount <= 0m ? 0L : (long)Math.Floor(amount + 0.5m);

    private static string BuildRecordA(string fiscalCode)
    {
        var rec = CreateBlankRecord();
        PutAn(rec, 1, 1, "A");
        PutAn(rec, 16, 5, "SOG00");
        PutAn(rec, 21, 2, "01");
        PutCf(rec, 23, 16, fiscalCode);
        PutNu(rec, 522, 4, 1);
        PutNu(rec, 526, 4, 1);
        return FinalizeRecord(rec);
    }

    private static string BuildRecordB(
        string fiscalCode,
        string vat11,
        int declarationYear,
        int taxYear,
        string declType,
        string municipality,
        string province,
        string cadastral,
        string legalName,
        ItalyCityTaxSettingsDto settings)
    {
        var rec = CreateBlankRecord();
        PutAn(rec, 1, 1, "B");
        PutCf(rec, 2, 16, fiscalCode);
        PutNu(rec, 18, 8, 1);
        PutNu(rec, 90, 4, declarationYear);
        PutNu(rec, 94, 4, taxYear);
        PutAn(rec, 98, 1, declType);
        PutAn(rec, 99, 50, municipality);
        PutAn(rec, 149, 2, province);
        PutAn(rec, 151, 4, cadastral);

        // Tipologia dichiarante: Gestore della struttura ricettiva
        PutCb(rec, 155, true);
        PutCb(rec, 156, false);
        PutCb(rec, 157, false);
        PutCb(rec, 158, false);

        // Attivita d'impresa: Si
        PutCb(rec, 159, true);
        PutCb(rec, 160, false);
        PutCf(rec, 161, 11, vat11);
        PutCf(rec, 172, 16, fiscalCode);
        PutAn(rec, 188, 100, settings.ManagerEmail!);
        PutAn(rec, 288, 20, settings.ManagerPhone!);
        PutAn(rec, 308, 100, settings.ManagerPec ?? "");

        // Persone fisiche section checkboxes unchecked (0)
        PutCb(rec, 608, false);
        PutCb(rec, 609, false);
        PutCb(rec, 670, false);
        PutCb(rec, 943, false);

        // Soggetti diversi dalle persone fisiche (legal entity / accommodation enterprise)
        PutAn(rec, 994, 100, legalName);
        PutCb(rec, 1094, true); // Domicilio fiscale in Italia
        PutAn(rec, 1095, 100, settings.Street!);
        PutAn(rec, 1195, 15, settings.StreetNumber!);
        PutAn(rec, 1210, 5, settings.PostalCode!);
        PutAn(rec, 1215, 50, municipality);
        PutAn(rec, 1265, 2, province);
        PutCb(rec, 1367, false); // Domicilio fiscale estero

        // Dichiarante diverso section checkboxes unchecked (0)
        PutCb(rec, 1647, false);
        PutCb(rec, 1648, false);

        // Firma della dichiarazione (mandatory = 1)
        PutCb(rec, 1709, true);

        // Intermediario firma checkbox unchecked (0)
        PutCb(rec, 1739, false);

        return FinalizeRecord(rec);
    }

    private static string BuildRecordC(
        string fiscalCode,
        string vat11,
        string structureName,
        string municipality,
        string province,
        ItalyCityTaxSettingsDto settings,
        IReadOnlyList<(string Rates, string OrdinaryNights, long ExemptNights)> quarters)
    {
        var rec = CreateBlankRecord();
        PutAn(rec, 1, 1, "C");
        PutCf(rec, 2, 16, fiscalCode);
        PutNu(rec, 18, 8, 1);
        PutNu(rec, 90, 5, 1);
        PutAn(rec, 95, 200, structureName);

        // Struttura ricettiva commerciale: Si
        PutCb(rec, 295, true);
        PutCb(rec, 296, false);
        PutAn(rec, 297, 8, settings.AtecoCode!);
        PutCf(rec, 305, 16, fiscalCode);
        PutCf(rec, 321, 11, vat11);

        PutAn(rec, 332, 100, settings.Street!);
        PutAn(rec, 432, 10, settings.StreetNumber!);
        PutAn(rec, 442, 5, settings.PostalCode!);
        PutAn(rec, 447, 50, municipality);
        PutAn(rec, 497, 2, province);
        PutAn(rec, 599, 100, settings.ManagerEmail!);
        PutAn(rec, 699, 20, settings.ManagerPhone!);
        PutAn(rec, 719, 100, settings.ManagerPec ?? "");

        // Quarterly blocks: Q1=819, Q2=910, Q3=1001, Q4=1092 (each 91 chars: 17+17+20+17+20)
        int[] qStarts = [819, 910, 1001, 1092];
        for (var i = 0; i < 4; i++)
        {
            var pos = qStarts[i];
            var (rates, ordinaryNights, exemptNights) = quarters[i];
            PutAn(rec, pos, 17, rates);
            PutAn(rec, pos + 17, 17, ""); // Imposta ridotta applicata a notte
            PutAn(rec, pos + 34, 20, ordinaryNights);
            PutNu(rec, pos + 54, 17, exemptNights);
            PutAn(rec, pos + 71, 20, ""); // Numero presenze cui spetta la riduzione
        }

        return FinalizeRecord(rec);
    }

    private static string BuildRecordD(string fiscalCode, string? paymentReferences, long roundedAnnualEuro)
    {
        var rec = CreateBlankRecord();
        PutAn(rec, 1, 1, "D");
        PutCf(rec, 2, 16, fiscalCode);
        PutNu(rec, 18, 1, 1); // Spec v3: 1 NU at position 18
        PutAn(rec, 83, 1800, paymentReferences ?? "");
        PutNu(rec, 1883, 15, roundedAnnualEuro);
        return FinalizeRecord(rec);
    }

    private static string BuildRecordE(string fiscalCode, string generalNotes)
    {
        var rec = CreateBlankRecord();
        PutAn(rec, 1, 1, "E");
        PutCf(rec, 2, 16, fiscalCode);
        PutNu(rec, 18, 8, 1);
        PutAn(rec, 90, 1808, generalNotes);
        return FinalizeRecord(rec);
    }

    private static string BuildRecordZ(int cCount, int eCount)
    {
        var rec = CreateBlankRecord();
        PutAn(rec, 1, 1, "Z");
        PutNu(rec, 2, 1, 1);
        PutNu(rec, 3, 9, cCount);
        PutNu(rec, 12, 1, 1);
        PutNu(rec, 13, 9, eCount);
        return FinalizeRecord(rec);
    }

    private static char[] CreateBlankRecord()
    {
        var arr = new char[MefRecordLength];
        Array.Fill(arr, ' ');
        return arr;
    }

    private static string FinalizeRecord(char[] rec)
    {
        rec[1897] = 'A';   // Position 1898 (1-based)
        rec[1898] = '\r';  // Position 1899 (0x0D)
        rec[1899] = '\n';  // Position 1900 (0x0A)
        var s = new string(rec);
        if (s.Length != MefRecordLength)
            throw new InvalidOperationException($"MEF record length mismatch: expected {MefRecordLength}, got {s.Length}.");
        return s;
    }

    private static void PutAn(char[] rec, int pos1Based, int length, string value)
    {
        var norm = NormalizeAsciiUpper(value);
        var count = Math.Min(norm.Length, length);
        for (var i = 0; i < count; i++)
            rec[pos1Based - 1 + i] = norm[i];
    }

    private static void PutCf(char[] rec, int pos1Based, int length, string value)
        => PutAn(rec, pos1Based, length, value);

    private static void PutNu(char[] rec, int pos1Based, int length, long value)
    {
        var s = Math.Max(0L, value).ToString(CultureInfo.InvariantCulture).PadLeft(length, '0');
        if (s.Length > length)
            s = s[^length..];
        for (var i = 0; i < length; i++)
            rec[pos1Based - 1 + i] = s[i];
    }

    private static void PutCb(char[] rec, int pos1Based, bool checkedFlag)
        => rec[pos1Based - 1] = checkedFlag ? '1' : '0';

    private static string FormatItalianRate(decimal rate)
        => rate.ToString("0.00", CultureInfo.InvariantCulture).Replace('.', ',');

    private static string NormalizeAsciiUpper(string value)
    {
        var normalized = value.Trim().ToUpperInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            if (ch >= 32 && ch <= 126)
                sb.Append(ch);
            else if (ch is '\t' or '\r' or '\n')
                sb.Append(' ');
        }
        return sb.ToString();
    }

    private static string? ResolveTaxPayerFiscalCode(ComplianceGenerationContext context)
    {
        var cf = context.Configuration.Compliance?.Italy?.CityTax?.TaxPayerFiscalCode?.Trim();
        if (!string.IsNullOrWhiteSpace(cf))
            return StripItPrefix(cf);
        var piva = context.Configuration.FatturaPa?.PartitaIva?.Trim();
        return string.IsNullOrWhiteSpace(piva) ? null : StripItPrefix(piva);
    }

    private static string? ResolvePartitaIva11(ComplianceGenerationContext context)
    {
        var fpa = StripItPrefix(context.Configuration.FatturaPa?.PartitaIva?.Trim() ?? "");
        if (ElevenDigitRegex().IsMatch(fpa))
            return fpa;
        var cf = StripItPrefix(context.Configuration.Compliance?.Italy?.CityTax?.TaxPayerFiscalCode?.Trim() ?? "");
        return ElevenDigitRegex().IsMatch(cf) ? cf : null;
    }

    private static string? ResolveLegalName(ItalyCityTaxSettingsDto? settings, ComplianceGenerationContext context)
        => !string.IsNullOrWhiteSpace(settings?.ManagerLegalName)
            ? settings.ManagerLegalName.Trim()
            : (!string.IsNullOrWhiteSpace(context.HotelName) ? context.HotelName.Trim() : null);

    private static string StripItPrefix(string value)
    {
        var up = value.Trim().ToUpperInvariant();
        return up.StartsWith("IT", StringComparison.Ordinal) && up.Length == 13 ? up[2..] : up;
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

    [GeneratedRegex(@"^(\d{11}|[A-Za-z0-9]{16})$")]
    private static partial Regex FiscalCodeRegex();

    [GeneratedRegex(@"^\d{11}$")]
    private static partial Regex ElevenDigitRegex();

    [GeneratedRegex(@"^[A-Za-z]{2}$")]
    private static partial Regex TwoLetterRegex();

    [GeneratedRegex(@"^\d{5}$")]
    private static partial Regex FiveDigitCapRegex();
}
