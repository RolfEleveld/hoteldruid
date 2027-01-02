using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Orchestrates optional country compliance packs: builds snapshots from file-based storage,
/// validates and generates compliance deliverables, persists generated documents and metadata
/// on disk under &lt;dataRoot&gt;/compliance/, publishes pack events, and executes one-shot
/// cron runs without any in-app timers or background services.
/// </summary>
public sealed class CountryComplianceService(
    CountryComplianceLoader loader,
    ISystemConfigurationStore configStore,
    IKeyValueStore store,
    IBillingClock clock,
    string dataRoot,
    IEventPublisher? eventPublisher = null,
    ILogger<CountryComplianceService>? logger = null,
    ComplianceTaxRateService? taxRateService = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private string ComplianceRoot => Path.Combine(dataRoot, "compliance");

    public async Task<IReadOnlyList<CompliancePackSummaryDto>> ListPacksAsync()
    {
        var config = await configStore.GetAsync();
        return loader.ListKnownPackSummaries(config);
    }

    public async Task<IReadOnlyList<ComplianceFieldRequirement>> GetActiveGuestFieldsAsync(string? countryCode = null)
    {
        var config = await configStore.GetAsync();
        if (!string.IsNullOrWhiteSpace(countryCode))
        {
            var pack = loader.GetEnabledPack(countryCode, config);
            return pack is null ? Array.Empty<ComplianceFieldRequirement>() : pack.GetActiveGuestFields(config);
        }

        var result = new List<ComplianceFieldRequirement>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pack in loader.GetEnabledPacks(config))
        {
            foreach (var field in pack.GetActiveGuestFields(config))
            {
                if (seen.Add(field.FieldKey))
                    result.Add(field);
            }
        }
        return result;
    }

    public async Task<CompliancePackStatusDto?> GetPackStatusAsync(string countryCode, DateOnly? periodFrom = null, DateOnly? periodTo = null)
    {
        if (!CountryComplianceLoader.KnownPacks.TryGetValue(countryCode.Trim(), out var entry))
            return null;

        var config = await configStore.GetAsync();
        var enabled = entry.IsEnabledPredicate(config);
        if (!enabled)
        {
            return new CompliancePackStatusDto(
                CountryCode: entry.CountryCode,
                CountryName: entry.CountryName,
                PackId: entry.PackId,
                DisplayName: entry.DisplayName,
                PackEnabled: false,
                AssemblyLoaded: CountryComplianceLoader.IsAssemblyLoaded(entry.AssemblyName),
                ConfigurationError: null,
                Obligations: Array.Empty<ComplianceObligationStatusDto>(),
                Readiness: ComplianceValidationResult.Valid());
        }

        var pack = loader.GetEnabledPack(entry.CountryCode, config);
        if (pack is null)
        {
            return new CompliancePackStatusDto(
                CountryCode: entry.CountryCode,
                CountryName: entry.CountryName,
                PackId: entry.PackId,
                DisplayName: entry.DisplayName,
                PackEnabled: true,
                AssemblyLoaded: false,
                ConfigurationError: $"Compliance pack assembly {entry.AssemblyName}.dll was not found.",
                Obligations: Array.Empty<ComplianceObligationStatusDto>(),
                Readiness: ComplianceValidationResult.Valid());
        }

        var today = DateOnly.FromDateTime(clock.UtcNow);
        var from = periodFrom ?? today;
        var to = periodTo ?? today;
        var context = await BuildContextAsync(config!, from, to, null);
        var history = await ListDocumentsAsync(entry.CountryCode, null);
        var allMissing = new List<ComplianceMissingItem>();
        var obligationStatuses = new List<ComplianceObligationStatusDto>();

        foreach (var obl in pack.Describe().Obligations)
        {
            var oblEnabled = pack.IsObligationEnabled(config, obl.ObligationId);
            var cfgErr = oblEnabled ? pack.ValidateObligationConfiguration(config, obl.ObligationId) : null;
            var oblMissingCount = 0;
            if (oblEnabled && cfgErr is null)
            {
                var val = pack.ValidateObligation(obl.ObligationId, context);
                oblMissingCount = val.MissingItems.Count;
                allMissing.AddRange(val.MissingItems);
            }

            var latest = history.FirstOrDefault(d => string.Equals(d.ObligationId, obl.ObligationId, StringComparison.OrdinalIgnoreCase));
            obligationStatuses.Add(new ComplianceObligationStatusDto(
                ObligationId: obl.ObligationId,
                Name: obl.Name,
                Category: obl.Category,
                Description: obl.Description,
                Enabled: oblEnabled,
                Configured: oblEnabled && cfgErr is null,
                ConfigurationError: cfgErr,
                RequiredToCollect: obl.RequiredToCollect,
                Delivery: obl.Delivery,
                LinkedExistingAddOn: obl.LinkedExistingAddOn,
                MissingItemCount: oblMissingCount,
                LastGeneratedAtUtc: latest?.GeneratedAtUtc,
                LastDocumentId: latest?.DocumentId));
        }

        return new CompliancePackStatusDto(
            CountryCode: pack.CountryCode,
            CountryName: pack.CountryName,
            PackId: pack.PackId,
            DisplayName: pack.DisplayName,
            PackEnabled: true,
            AssemblyLoaded: CountryComplianceLoader.IsAssemblyLoaded(entry.AssemblyName),
            ConfigurationError: pack.ValidatePackConfiguration(config),
            Obligations: obligationStatuses,
            Readiness: new ComplianceValidationResult(allMissing.Count == 0, allMissing));
    }

    public async Task<ComplianceValidationResult?> ValidateObligationAsync(string countryCode, string obligationId, CompliancePeriodRequest? request)
    {
        var config = await configStore.GetAsync();
        var pack = loader.GetEnabledPack(countryCode, config);
        if (pack is null || !pack.IsObligationEnabled(config, obligationId))
            return null;

        var (from, to) = ResolvePeriod(obligationId, request);
        var context = await BuildContextAsync(config!, from, to, request?.RegionalChannel);
        return pack.ValidateObligation(obligationId, context);
    }

    public Task<ComplianceDocumentRecord?> GenerateObligationAsync(string countryCode, string obligationId, CompliancePeriodRequest? request, string? actor = null)
        => GenerateObligationCoreAsync(countryCode, obligationId, request, actor, reuseUnchanged: false);

    private async Task<ComplianceDocumentRecord?> GenerateObligationCoreAsync(string countryCode, string obligationId, CompliancePeriodRequest? request, string? actor, bool reuseUnchanged)
    {
        var config = await configStore.GetAsync();
        var pack = loader.GetEnabledPack(countryCode, config);
        if (pack is null || !pack.IsObligationEnabled(config, obligationId))
            return null;

        var (from, to) = ResolvePeriod(obligationId, request);
        var context = await BuildContextAsync(config!, from, to, request?.RegionalChannel);

        try
        {
            var generated = pack.GenerateObligation(obligationId, context);
            ComplianceDocumentRecord? record = null;
            if (reuseUnchanged)
            {
                var previous = (await ListDocumentsAsync(generated.CountryCode, generated.ObligationId))
                    .FirstOrDefault(d => d.PeriodFrom == generated.PeriodFrom && d.PeriodTo == generated.PeriodTo);
                if (previous is not null
                    && previous.Status != "privacy-redacted"
                    && previous.Format == generated.Format)
                {
                    var storedBytes = await GetDocumentBytesAsync(generated.CountryCode, previous.DocumentId);
                    var generatedBytes = generated.BinaryContent ?? System.Text.Encoding.UTF8.GetBytes(generated.Content);
                    if (storedBytes is not null && storedBytes.Value.Bytes.AsSpan().SequenceEqual(generatedBytes))
                        return previous;
                }
            }

            var privacy = pack.GetDocumentPrivacy(obligationId.ToLowerInvariant(), generated, context);
            record = await PersistDocumentAsync(generated, privacy);
            await PublishEventAsync(
                $"compliance.{pack.CountryCode.ToLowerInvariant()}.document_generated",
                "compliance-document",
                record.DocumentId,
                actor,
                new Dictionary<string, object?>
                {
                    ["countryCode"] = record.CountryCode,
                    ["obligationId"] = record.ObligationId,
                    ["documentId"] = record.DocumentId,
                    ["fileName"] = record.FileName,
                    ["format"] = record.Format,
                    ["periodFrom"] = record.PeriodFrom.ToString("yyyy-MM-dd"),
                    ["periodTo"] = record.PeriodTo.ToString("yyyy-MM-dd"),
                    ["recordCount"] = record.RecordCount,
                    ["dryRun"] = record.DryRun
                });
            return record;
        }
        catch (ComplianceValidationException ex)
        {
            await PublishEventAsync(
                $"compliance.{pack.CountryCode.ToLowerInvariant()}.validation_failed",
                "compliance-obligation",
                obligationId,
                actor,
                new Dictionary<string, object?>
                {
                    ["countryCode"] = pack.CountryCode,
                    ["obligationId"] = obligationId,
                    ["periodFrom"] = from.ToString("yyyy-MM-dd"),
                    ["periodTo"] = to.ToString("yyyy-MM-dd"),
                    ["missingCount"] = ex.Validation.MissingItems.Count
                });
            throw;
        }
    }

    public async Task<ComplianceRunDueResult?> RunDueAsync(string countryCode, DateOnly? asOfDate = null, string? actor = null)
    {
        var config = await configStore.GetAsync();
        var pack = loader.GetEnabledPack(countryCode, config);
        if (pack is null)
            return null;

        var effectiveDate = asOfDate ?? DateOnly.FromDateTime(clock.UtcNow);
        var results = new List<ComplianceRunDueItemResult>();

        foreach (var obl in pack.Describe().Obligations)
        {
            if (obl.LinkedExistingAddOn || !pack.IsObligationEnabled(config, obl.ObligationId))
                continue;

            // When an Italy Registratore Telematico (RT) is active, the RT transmits daily corrispettivi
            // directly to Agenzia delle Entrate; HotelDruid skips automatic COR10 filing while keeping
            // manual COR10 XML generation available.
            if (string.Equals(pack.CountryCode, ItalyComplianceRegistration.CountryCode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(obl.ObligationId, ItalyComplianceRegistration.CorrispettiviObligationId, StringComparison.OrdinalIgnoreCase)
                && ItalyComplianceRegistration.IsRtEnabled(config))
            {
                results.Add(new ComplianceRunDueItemResult(
                    obl.ObligationId, "skipped-rt-active", null, null, 0, 0,
                    "Skipped: active Registratore Telematico (RT) transmits daily corrispettivi directly to Agenzia delle Entrate. Manual COR10 XML export remains available."));
                continue;
            }

            var (from, to) = ComputeDuePeriod(obl.ObligationId, effectiveDate, config);
            try
            {
                var doc = await GenerateObligationCoreAsync(countryCode, obl.ObligationId, new CompliancePeriodRequest(from, to), actor, reuseUnchanged: true);
                if (doc is not null)
                {
                    results.Add(new ComplianceRunDueItemResult(
                        obl.ObligationId, doc.Status, doc.DocumentId, doc.FileName, doc.RecordCount, 0,
                        $"Generated {doc.FileName} ({doc.RecordCount} records) for {from:yyyy-MM-dd}..{to:yyyy-MM-dd}."));
                }
            }
            catch (ComplianceValidationException ex)
            {
                results.Add(new ComplianceRunDueItemResult(
                    obl.ObligationId, "validation-failed", null, null, 0, ex.Validation.MissingItems.Count,
                    $"Refused due to {ex.Validation.MissingItems.Count} missing/invalid field(s)."));
            }
        }

        return new ComplianceRunDueResult(pack.CountryCode, effectiveDate, clock.UtcNow, results);
    }

    public async Task<IReadOnlyList<ComplianceDocumentRecord>> ListDocumentsAsync(string countryCode, string? obligationId = null)
    {
        var countryDir = Path.Combine(ComplianceRoot, SanitizeSegment(countryCode.ToUpperInvariant()));
        if (!Directory.Exists(countryDir))
            return Array.Empty<ComplianceDocumentRecord>();

        var records = new List<ComplianceDocumentRecord>();
        var searchDir = string.IsNullOrWhiteSpace(obligationId)
            ? countryDir
            : Path.Combine(countryDir, SanitizeSegment(obligationId.ToLowerInvariant()));

        if (!Directory.Exists(searchDir))
            return Array.Empty<ComplianceDocumentRecord>();

        foreach (var metaFile in Directory.EnumerateFiles(searchDir, "*.meta.json", SearchOption.AllDirectories))
        {
            try
            {
                var json = await File.ReadAllTextAsync(metaFile);
                var rec = JsonSerializer.Deserialize<ComplianceDocumentRecord>(json, JsonOptions);
                if (rec is not null)
                    records.Add(rec);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Skipping unreadable compliance metadata file {File}", metaFile);
            }
        }

        return records.OrderByDescending(r => r.GeneratedAtUtc).ToList();
    }

    public async Task<(ComplianceDocumentRecord Record, string Content)?> GetDocumentAsync(string countryCode, string documentId)
    {
        var records = await ListDocumentsAsync(countryCode, null);
        var match = records.FirstOrDefault(r => string.Equals(r.DocumentId, documentId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return null;

        var dir = Path.Combine(ComplianceRoot, SanitizeSegment(match.CountryCode.ToUpperInvariant()), SanitizeSegment(match.ObligationId.ToLowerInvariant()));
        var payloadPath = Path.Combine(dir, SanitizeSegment(match.DocumentId) + ".payload");
        if (!File.Exists(payloadPath))
            return null;

        string content;
        lock (ComplianceDocumentStore.Gate)
        {
            if (!File.Exists(payloadPath))
                return null;
            content = File.ReadAllText(payloadPath);
        }
        return (match, content);
    }

    public async Task<(ComplianceDocumentRecord Record, byte[] Bytes)?> GetDocumentBytesAsync(string countryCode, string documentId)
    {
        var records = await ListDocumentsAsync(countryCode, null);
        var match = records.FirstOrDefault(r => string.Equals(r.DocumentId, documentId, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return null;

        var dir = Path.Combine(ComplianceRoot, SanitizeSegment(match.CountryCode.ToUpperInvariant()), SanitizeSegment(match.ObligationId.ToLowerInvariant()));
        var payloadPath = Path.Combine(dir, SanitizeSegment(match.DocumentId) + ".payload");
        if (!File.Exists(payloadPath))
            return null;

        byte[] bytes;
        lock (ComplianceDocumentStore.Gate)
        {
            if (!File.Exists(payloadPath))
                return null;
            bytes = File.ReadAllBytes(payloadPath);
        }
        return (match, bytes);
    }

    private Task<ComplianceDocumentRecord> PersistDocumentAsync(ComplianceGeneratedDocument doc, ComplianceDocumentPrivacy? privacy)
    {
        var dir = Path.Combine(ComplianceRoot, SanitizeSegment(doc.CountryCode.ToUpperInvariant()), SanitizeSegment(doc.ObligationId.ToLowerInvariant()));
        Directory.CreateDirectory(dir);

        lock (ComplianceDocumentStore.Gate)
        {
            var documentId = doc.DocumentId;
            for (var suffix = 2;
                 File.Exists(Path.Combine(dir, SanitizeSegment(documentId) + ".payload"))
                 || File.Exists(Path.Combine(dir, SanitizeSegment(documentId) + ".meta.json"));
                 suffix++)
            {
                documentId = $"{doc.DocumentId}-{suffix}";
            }

            var safeId = SanitizeSegment(documentId);
            var basePath = Path.Combine(dir, safeId);

            var record = new ComplianceDocumentRecord(
                DocumentId: documentId,
                CountryCode: doc.CountryCode,
                ObligationId: doc.ObligationId,
                Format: doc.Format,
                FileName: doc.FileName,
                ContentType: doc.ContentType,
                GeneratedAtUtc: doc.GeneratedAtUtc,
                PeriodFrom: doc.PeriodFrom,
                PeriodTo: doc.PeriodTo,
                RecordCount: doc.RecordCount,
                DryRun: doc.DryRun,
                Status: doc.Status,
                Summary: doc.Summary);

            if (privacy is not null)
                ComplianceDocumentStore.WriteAtomic(basePath + ".privacy.json", JsonSerializer.Serialize(privacy, JsonOptions));
            if (doc.BinaryContent is not null)
                ComplianceDocumentStore.WriteAtomicBytes(basePath + ".payload", doc.BinaryContent);
            else
                ComplianceDocumentStore.WriteAtomic(basePath + ".payload", doc.Content);
            ComplianceDocumentStore.WriteAtomic(basePath + ".meta.json", JsonSerializer.Serialize(record, JsonOptions));
            return Task.FromResult(record);
        }
    }

    private async Task<ComplianceGenerationContext> BuildContextAsync(
        SystemConfiguration config,
        DateOnly periodFrom,
        DateOnly periodTo,
        string? regionalChannelOverride)
    {
        // Load clients into dictionary
        var clients = new Dictionary<string, ComplianceGuestSnapshot>(StringComparer.OrdinalIgnoreCase);
        var clientIndex = await store.GetIndexAsync("clients");
        foreach (var kv in clientIndex)
        {
            var c = await store.GetAsync<ClientStorageModel>("clients", kv.Value);
            if (c is null) continue;
            clients[kv.Value] = new ComplianceGuestSnapshot(
                ClientId: kv.Value,
                LastName: c.LastName,
                FirstName: c.FirstName,
                Gender: c.Gender,
                DateOfBirth: c.DateOfBirth,
                BirthCity: c.BirthCity,
                BirthRegion: c.BirthRegion,
                BirthNation: c.BirthNation,
                Nationality: c.Nationality,
                Nation: c.Nation,
                Region: c.Region,
                City: c.City,
                DocumentType: c.DocumentType,
                DocumentNumber: c.DocumentNumber,
                DocumentExpiry: c.DocumentExpiry,
                DocumentCity: c.DocumentCity,
                DocumentRegion: c.DocumentRegion,
                DocumentNation: c.DocumentNation,
                TaxCode: c.TaxCode,
                VatNumber: c.VatNumber,
                ComplianceFields: c.ComplianceFields is { Count: > 0 }
                    ? new Dictionary<string, string>(c.ComplianceFields, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
        }

        // Load booking guests map (bookingId -> additional clientIds)
        var attachedGuestsByBooking = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var bgIndex = await store.GetIndexAsync("booking_guests");
        foreach (var kv in bgIndex)
        {
            var bg = await store.GetAsync<BookingGuestStorageModel>("booking_guests", kv.Value);
            if (bg is null || string.IsNullOrWhiteSpace(bg.BookingId) || string.IsNullOrWhiteSpace(bg.ClientId))
                continue;
            if (!attachedGuestsByBooking.TryGetValue(bg.BookingId, out var list))
            {
                list = new List<string>();
                attachedGuestsByBooking[bg.BookingId] = list;
            }
            if (!list.Contains(bg.ClientId, StringComparer.OrdinalIgnoreCase))
                list.Add(bg.ClientId);
        }

        // Load rooms for capacity
        var roomIndex = await store.GetIndexAsync("rooms");
        var totalRooms = 0;
        var totalBeds = 0;
        foreach (var kv in roomIndex)
        {
            var r = await store.GetAsync<RoomStorageModel>("rooms", kv.Value);
            if (r is null) continue;
            totalRooms++;
            totalBeds += Math.Max(1, r.Capacity ?? 1);
        }

        // Load billing documents with CityTaxTotal
        var invoices = new List<ComplianceInvoiceCityTaxSnapshot>();
        var cityTaxByBooking = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var docIndex = await store.GetIndexAsync(BillingService.DocumentCollection);
        foreach (var kv in docIndex)
        {
            var doc = await store.GetAsync<BillingDocumentStorage>(BillingService.DocumentCollection, kv.Value);
            if (doc is null || string.Equals(doc.State, "Voided", StringComparison.OrdinalIgnoreCase))
                continue;
            if (doc.CityTaxTotal != 0m || BillingDocumentState.IsIssuedFamily(doc.State))
            {
                invoices.Add(new ComplianceInvoiceCityTaxSnapshot(
                    DocumentId: kv.Value,
                    DocumentNumber: doc.Number ?? kv.Value,
                    IssueDate: DateOnly.FromDateTime(doc.IssuedUtc ?? doc.CreatedUtc),
                    BookingId: doc.BookingId,
                    CityTaxTotal: doc.CityTaxTotal,
                    Currency: doc.Currency ?? config.DefaultCurrency ?? "EUR",
                    NetTotal: doc.NetTotal,
                    TaxTotal: doc.TaxTotal,
                    GrossTotal: doc.GrossTotal));

                if (doc.CityTaxTotal != 0m && !string.IsNullOrWhiteSpace(doc.BookingId))
                    cityTaxByBooking[doc.BookingId] = cityTaxByBooking.GetValueOrDefault(doc.BookingId) + doc.CityTaxTotal;
            }
        }

        // Load bookings
        var stays = new List<ComplianceStaySnapshot>();
        var bookingIndex = await store.GetIndexAsync("bookings");
        foreach (var kv in bookingIndex)
        {
            var b = await store.GetAsync<BookingStorageModel>("bookings", kv.Value);
            if (b is null || b.DeletedAt.HasValue) continue;
            var arrival = b.ActualArrivalDate ?? b.ArrivalDate;
            var departure = b.ActualDepartureDate ?? b.DepartureDate;
            if (!arrival.HasValue || !departure.HasValue) continue;

            var stayGuests = new List<ComplianceGuestSnapshot>();
            var addedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(b.ClientId) && clients.TryGetValue(b.ClientId, out var lead) && addedIds.Add(lead.ClientId))
                stayGuests.Add(lead);
            if (attachedGuestsByBooking.TryGetValue(kv.Value, out var attachedIds))
            {
                foreach (var cid in attachedIds)
                {
                    if (clients.TryGetValue(cid, out var g) && addedIds.Add(g.ClientId))
                        stayGuests.Add(g);
                }
            }

            stays.Add(new ComplianceStaySnapshot(
                BookingId: kv.Value,
                Year: b.Year,
                RoomId: b.RoomId,
                ArrivalDate: arrival.Value,
                DepartureDate: departure.Value,
                Status: b.Status ?? "confirmed",
                GuestCount: b.ActualGuestCount ?? b.ExpectedGuestCount ?? Math.Max(1, stayGuests.Count),
                CityTaxTotal: cityTaxByBooking.GetValueOrDefault(kv.Value),
                LeadClientId: b.ClientId,
                Guests: stayGuests));
        }

        ComplianceTaxRateTable? rateTable = null;
        ComplianceTaxRateTable? vatRateTable = null;
        if (taxRateService is not null && !string.IsNullOrWhiteSpace(config.CountryCode))
        {
            var rateKey = ResolveMunicipalityRateKey(config);
            if (!string.IsNullOrWhiteSpace(rateKey))
                rateTable = await taxRateService.GetAsync(config.CountryCode, rateKey);
            var vatKey = $"{config.CountryCode.Trim().ToLowerInvariant()}-vat";
            vatRateTable = await taxRateService.GetAsync(config.CountryCode, vatKey);
        }

        var hotelName = config.Settings is not null && config.Settings.TryGetValue("HotelName", out var hn) ? hn : null;
        return new ComplianceGenerationContext(
            Configuration: config,
            PeriodFrom: periodFrom,
            PeriodTo: periodTo,
            UtcNow: clock.UtcNow,
            HotelName: hotelName,
            TotalRooms: totalRooms,
            TotalBeds: totalBeds,
            Stays: stays,
            Invoices: invoices,
            RegionalChannelOverride: regionalChannelOverride,
            TaxRateTable: rateTable,
            VatRateTable: vatRateTable,
            StateRoot: ComplianceRoot);
    }

    private (DateOnly From, DateOnly To) ResolvePeriod(string obligationId, CompliancePeriodRequest? request)
    {
        var today = DateOnly.FromDateTime(clock.UtcNow);
        if (request?.PeriodFrom is DateOnly from && request.PeriodTo is DateOnly to)
            return (from, to);
        if (request?.PeriodFrom is DateOnly singleFrom)
            return (singleFrom, singleFrom);
        return ComputeDuePeriod(obligationId, today, null);
    }

    private static (DateOnly From, DateOnly To) ComputeDuePeriod(string obligationId, DateOnly asOf, SystemConfiguration? config)
    {
        return obligationId.ToLowerInvariant() switch
        {
            ItalyComplianceRegistration.AlloggiatiObligationId => (asOf, asOf),
            ItalyComplianceRegistration.CorrispettiviObligationId => (asOf, asOf),
            ItalyComplianceRegistration.IstatObligationId => PreviousMonth(asOf),
            ItalyComplianceRegistration.CityTaxAnnualObligationId => (new DateOnly(asOf.Year - 1, 1, 1), new DateOnly(asOf.Year - 1, 12, 31)),
            ItalyComplianceRegistration.CityTaxPeriodicObligationId =>
                string.Equals(config?.Compliance?.Italy?.CityTax?.ReportingPeriod, "monthly", StringComparison.OrdinalIgnoreCase)
                    ? PreviousMonth(asOf)
                    : PreviousQuarter(asOf),
            GermanyComplianceRegistration.MeldescheinObligationId => (asOf, asOf),
            GermanyComplianceRegistration.KassenSichVDsfinvkObligationId => (asOf, asOf),
            GermanyComplianceRegistration.KassenSichVElsterObligationId => (asOf, asOf),
            GermanyComplianceRegistration.BeherbergungsstatistikObligationId => PreviousMonth(asOf),
            GermanyComplianceRegistration.CityTaxObligationId =>
                string.Equals(config?.Compliance?.Germany?.CityTax?.ReportingPeriod, "monthly", StringComparison.OrdinalIgnoreCase)
                    ? PreviousMonth(asOf)
                    : PreviousQuarter(asOf),
            SpainComplianceRegistration.HospedajesObligationId => (asOf, asOf),
            SpainComplianceRegistration.IneEohObligationId => PreviousMonth(asOf),
            SpainComplianceRegistration.VeriFactuObligationId => (asOf, asOf),
            SpainComplianceRegistration.TicketBaiObligationId => (asOf, asOf),
            SpainComplianceRegistration.TouristTaxObligationId => PreviousQuarter(asOf),
            SwitzerlandComplianceRegistration.MeldescheinObligationId => (asOf, asOf),
            SwitzerlandComplianceRegistration.HestaObligationId => PreviousMonth(asOf),
            SwitzerlandComplianceRegistration.QrBillObligationId => (asOf, asOf),
            SwitzerlandComplianceRegistration.KurtaxeObligationId => PreviousQuarter(asOf),
            AustriaComplianceRegistration.GaesteverzeichnisObligationId => (asOf, asOf),
            AustriaComplianceRegistration.BeherbergungsstatistikObligationId => PreviousMonth(asOf),
            AustriaComplianceRegistration.EInvoiceObligationId => (asOf, asOf),
            AustriaComplianceRegistration.RksvObligationId => (asOf, asOf),
            AustriaComplianceRegistration.OrtstaxeObligationId => PreviousMonth(asOf),
            UkComplianceRegistration.HotelRecordsObligationId => (asOf, asOf),
            UkComplianceRegistration.MtdVatObligationId =>
                string.Equals(config?.Compliance?.UnitedKingdom?.MtdVat?.ReportingPeriod, "monthly", StringComparison.OrdinalIgnoreCase)
                    ? PreviousMonth(asOf)
                    : PreviousQuarter(asOf),
            UkComplianceRegistration.VisitorLevyObligationId => PreviousQuarter(asOf),
            UkComplianceRegistration.OccupancySurveyObligationId => PreviousMonth(asOf),
            _ => (asOf, asOf)
        };
    }

    private static string? ResolveMunicipalityRateKey(SystemConfiguration config)
    {
        if (string.Equals(config.CountryCode?.Trim(), "DE", StringComparison.OrdinalIgnoreCase))
            return config.Compliance?.Germany?.CityTax?.MunicipalityProfile?.Trim().ToLowerInvariant();
        if (string.Equals(config.CountryCode?.Trim(), "ES", StringComparison.OrdinalIgnoreCase))
            return config.Compliance?.Spain?.TouristTax?.RegionProfile?.Trim().ToLowerInvariant();
        if (string.Equals(config.CountryCode?.Trim(), "CH", StringComparison.OrdinalIgnoreCase))
            return config.Compliance?.Switzerland?.Kurtaxe?.MunicipalityProfile?.Trim().ToLowerInvariant();
        if (string.Equals(config.CountryCode?.Trim(), "AT", StringComparison.OrdinalIgnoreCase))
            return config.Compliance?.Austria?.Ortstaxe?.MunicipalityProfile?.Trim().ToLowerInvariant();
        if (string.Equals(config.CountryCode?.Trim(), "GB", StringComparison.OrdinalIgnoreCase))
            return config.Compliance?.UnitedKingdom?.VisitorLevy?.LocalAuthorityProfile?.Trim().ToLowerInvariant();
        var itKey = config.Compliance?.Italy?.CityTax?.MunicipalityRateKey;
        if (!string.IsNullOrWhiteSpace(itKey)) return itKey;
        if (string.Equals(config.Compliance?.Italy?.CityTax?.CadastralCode?.Trim(), "H501", StringComparison.OrdinalIgnoreCase)
            || string.Equals(config.Compliance?.Italy?.CityTax?.MunicipalityName?.Trim(), "Roma", StringComparison.OrdinalIgnoreCase)
            || string.Equals(config.Compliance?.Italy?.CityTax?.MunicipalityName?.Trim(), "Roma Capitale", StringComparison.OrdinalIgnoreCase))
            return "roma-capitale";
        return null;
    }

    private static (DateOnly From, DateOnly To) PreviousMonth(DateOnly asOf)
    {
        var firstOfThis = new DateOnly(asOf.Year, asOf.Month, 1);
        var prevEnd = firstOfThis.AddDays(-1);
        return (new DateOnly(prevEnd.Year, prevEnd.Month, 1), prevEnd);
    }

    private static (DateOnly From, DateOnly To) PreviousQuarter(DateOnly asOf)
    {
        var q = (asOf.Month - 1) / 3;
        if (q == 0)
            return (new DateOnly(asOf.Year - 1, 10, 1), new DateOnly(asOf.Year - 1, 12, 31));
        var startMonth = (q - 1) * 3 + 1;
        var start = new DateOnly(asOf.Year, startMonth, 1);
        return (start, start.AddMonths(3).AddDays(-1));
    }

    private async Task PublishEventAsync(string eventType, string entityType, string entityId, string? actor, Dictionary<string, object?> payload)
    {
        if (eventPublisher is null)
            return;
        try
        {
            await eventPublisher.PublishAsync(eventType, "compliance", entityType, entityId, payload, actor);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to publish compliance event {EventType}", eventType);
        }
    }

    private static string SanitizeSegment(string value)
    {
        var chars = value.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray();
        return new string(chars);
    }
}
