using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HotelDruid.Api.Models;
using HotelDruid.Api.Services.Link;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed class PrivacyRequestStorage
{
    public string Type { get; set; } = PrivacyRequestType.Access;
    public string SubjectId { get; set; } = "";
    public string? SubjectSummary { get; set; }
    public DateOnly RequestedDate { get; set; }
    public DateOnly DueDate { get; set; }
    public string Status { get; set; } = PrivacyRequestStatus.Open;
    public string? HandledBy { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTime? CompletedUtc { get; set; }
    public string? ActionSummary { get; set; }
    public string? Notes { get; set; }
}

public sealed record PrivacyExportFile(string FileName, byte[] Bytes);

/// <summary>
/// Core GDPR privacy engine: subject discovery, data map, JSON/CSV export,
/// rectification, retention-aware staged erasure, and request log persistence.
/// Purely event-based: all overdue checks use the injected <see cref="IBillingClock"/> on read.
/// </summary>
public sealed partial class PrivacyService
{
    public const string RequestCollection = "privacy_requests";

    private static readonly JsonSerializerOptions ExportJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private readonly IKeyValueStore _store;
    private readonly ILedgerRepository _ledger;
    private readonly ISystemConfigurationStore _configStore;
    private readonly IBillingClock _clock;
    private readonly IReadOnlyList<IRetentionRuleProvider> _retentionProviders;
    private readonly BillingWriteAhead? _ahead;
    private readonly LinkSettingsStore? _linkSettings;
    private readonly IEndpointQueryCache? _queryCache;
    private readonly IListPayloadCache? _listCache;
    private readonly IEventPublisher? _events;
    private readonly ComplianceDocumentStore? _complianceDocuments;

    public PrivacyService(
        IKeyValueStore store,
        ILedgerRepository ledger,
        ISystemConfigurationStore configStore,
        IBillingClock clock,
        IEnumerable<IRetentionRuleProvider> retentionProviders,
        BillingWriteAhead? ahead = null,
        LinkSettingsStore? linkSettings = null,
        IEndpointQueryCache? queryCache = null,
        IListPayloadCache? listCache = null,
        IEventPublisher? events = null,
        ComplianceDocumentStore? complianceDocuments = null)
    {
        _store = store;
        _ledger = ledger;
        _configStore = configStore;
        _clock = clock;
        _retentionProviders = retentionProviders.ToList();
        _ahead = ahead;
        _linkSettings = linkSettings;
        _queryCache = queryCache;
        _listCache = listCache;
        _events = events;
        _complianceDocuments = complianceDocuments;
    }

    public async Task<PrivacyRetentionOverviewDto> GetRetentionOverviewAsync()
    {
        var config = await _configStore.GetAsync();
        return new PrivacyRetentionOverviewDto(
            InvoiceRetentionYears: CoreRetentionRuleProvider.GetInvoiceYears(config),
            AccountingRetentionYears: CoreRetentionRuleProvider.GetAccountingYears(config),
            GuestRegistrationRetentionYears: CoreRetentionRuleProvider.GetGuestRegistrationYears(config, config?.RegistrationStandard),
            DunningRetentionYears: CoreRetentionRuleProvider.GetDunningYears(config),
            RegistrationStandard: config?.RegistrationStandard,
            Providers: _retentionProviders
                .Select(p => new PrivacyRetentionProviderInfoDto(p.ProviderId, p.DisplayName))
                .ToList());
    }

    private static readonly SemaphoreSlim RetentionSaveGate = new(1, 1);

    public async Task<PrivacyRetentionOverviewDto> SaveRetentionSettingsAsync(PrivacySettingsDto settings)
    {
        if (settings is null)
            throw new InvalidOperationException("Retention settings are required.");
        var error = settings.Validate();
        if (error is not null)
            throw new InvalidOperationException(error);

        await RetentionSaveGate.WaitAsync();
        try
        {
            var config = await _configStore.GetAsync() ?? new HotelDruid.Shared.Configuration.SystemConfiguration();
            config.Privacy = settings;
            await _configStore.SaveAsync(config);
        }
        finally
        {
            RetentionSaveGate.Release();
        }
        return await GetRetentionOverviewAsync();
    }

    // ---------- 1. Find data subjects ----------

    public async Task<List<PrivacySubjectMatchDto>> FindSubjectsAsync(string query)
    {
        var q = (query ?? "").Trim();
        if (string.IsNullOrEmpty(q))
            return [];

        var clients = await ReadCollectionAsync<ClientStorageModel>("clients");
        var payers = await ReadCollectionAsync<BillingPayerStorage>(BillingService.PayerCollection);
        var principals = await ReadCollectionAsync<AccessPrincipal>(AccessDirectory.Collection);
        var bookings = await ReadCollectionAsync<BookingStorageModel>("bookings");

        var matches = new Dictionary<string, PrivacySubjectMatchDto>(StringComparer.OrdinalIgnoreCase);

        // Search clients
        foreach (var (id, c) in clients)
        {
            var matchedIn = new List<string>();
            if (ClientMatchesQuery(id, c, q))
                matchedIn.Add("clients");

            var clientPayers = payers.Where(p => string.Equals(p.Value.ClientId, id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (clientPayers.Any(p => PayerMatchesQuery(p.Key, p.Value, q)))
                matchedIn.Add(BillingService.PayerCollection);

            var clientBookings = bookings.Where(b =>
                string.Equals(b.Value.ClientId, id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(b.Value.BookerId, id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (clientBookings.Any(b => MatchesToken(b.Value.ExternalReference, q) || MatchesToken(b.Key, q)))
                matchedIn.Add("bookings");

            if (matchedIn.Count == 0)
                continue;

            var emails = CollectEmails(c);
            var phones = CollectPhones(c);
            var subjectId = "client:" + id;
            matches[subjectId] = new PrivacySubjectMatchDto(
                SubjectId: subjectId,
                SubjectKind: "Client",
                ClientId: id,
                DisplayName: FormatClientName(c) ?? (c.PrivacyErased ? AnonymousGuest.Format(AnonymousGuest.Reference(id)) : id),
                Email: emails.FirstOrDefault(),
                Phone: phones.FirstOrDefault(),
                DocumentNumber: NonEmpty(c.DocumentNumber),
                TaxCode: NonEmpty(c.TaxCode),
                VatNumber: NonEmpty(c.VatNumber),
                MatchedIn: matchedIn.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                RelatedRecordCount: 1 + clientBookings.Count + clientPayers.Count);
        }

        // Search standalone payers (no ClientId or ClientId not in clients)
        foreach (var (id, p) in payers)
        {
            if (!PayerMatchesQuery(id, p, q))
                continue;

            if (!string.IsNullOrWhiteSpace(p.ClientId) && clients.ContainsKey(p.ClientId))
                continue;

            var subjectId = "payer:" + id;
            matches[subjectId] = new PrivacySubjectMatchDto(
                SubjectId: subjectId,
                SubjectKind: "Payer",
                ClientId: null,
                DisplayName: NonEmpty(p.Name) ?? id,
                Email: NonEmpty(p.Pec),
                Phone: null,
                DocumentNumber: null,
                TaxCode: NonEmpty(p.CodiceFiscale) ?? NonEmpty(p.TaxId) ?? NonEmpty(p.Nif),
                VatNumber: NonEmpty(p.VatNumber),
                MatchedIn: [BillingService.PayerCollection],
                RelatedRecordCount: 1);
        }

        // Search access principals not already linked to a matched client
        foreach (var (id, ap) in principals)
        {
            if (!MatchesToken(ap.Username, q) && !MatchesToken(ap.Email, q) && !MatchesToken(ap.Subject, q) && !MatchesToken(id, q))
                continue;

            if (!string.IsNullOrWhiteSpace(ap.ClientId) && matches.ContainsKey("client:" + ap.ClientId))
                continue;

            var subjectId = "principal:" + id;
            matches[subjectId] = new PrivacySubjectMatchDto(
                SubjectId: subjectId,
                SubjectKind: "AccessPrincipal",
                ClientId: NonEmpty(ap.ClientId),
                DisplayName: NonEmpty(ap.Username) ?? NonEmpty(ap.Email) ?? id,
                Email: NonEmpty(ap.Email),
                Phone: null,
                DocumentNumber: null,
                TaxCode: null,
                VatNumber: null,
                MatchedIn: [AccessDirectory.Collection],
                RelatedRecordCount: 1);
        }

        return matches.Values
            .OrderBy(m => m.DisplayName ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.SubjectId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ---------- 2. Data map ----------

    public async Task<PrivacyDataMapDto?> BuildDataMapAsync(string subjectId)
    {
        var bundle = await LoadSubjectBundleAsync(subjectId);
        if (bundle is null)
            return null;

        var asOf = TodayUtc();
        var locations = EvaluateLocations(bundle, asOf);
        locations.AddRange(EventPrivacyLocations(await BuildEventPrivacyPlanAsync(bundle), locations));
        if (_complianceDocuments is not null)
            locations.AddRange(_complianceDocuments.LocationsForClient(bundle.ClientId, asOf));
        var counts = locations
            .GroupBy(l => l.Category, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        return new PrivacyDataMapDto(
            SubjectId: bundle.SubjectId,
            SubjectKind: bundle.SubjectKind,
            ClientId: bundle.ClientId,
            DisplayName: bundle.DisplayName,
            GeneratedUtc: _clock.UtcNow,
            Client: bundle.Client is null ? null : ToClientFields(bundle.Client),
            Locations: locations,
            CountsByCategory: counts,
            LinkReplicationNotes: bundle.LinkNotes,
            PrivacyErased: bundle.Client?.PrivacyErased ?? false,
            AnonymousReference: bundle.Client?.AnonymousReference);
    }

    // ---------- 3. Export (JSON & CSV ZIP) ----------

    public async Task<PrivacyExportFile?> ExportJsonAsync(string subjectId, string? handledBy, bool recordRequest = true)
    {
        var bundle = await LoadSubjectBundleAsync(subjectId);
        if (bundle is null)
            return null;

        var asOf = TodayUtc();
        var locations = EvaluateLocations(bundle, asOf);
        locations.AddRange(EventPrivacyLocations(await BuildEventPrivacyPlanAsync(bundle), locations));
        if (_complianceDocuments is not null)
            locations.AddRange(_complianceDocuments.LocationsForClient(bundle.ClientId, asOf));
        var payload = BuildExportPayload(bundle, locations, asOf);
        var complianceExports = _complianceDocuments?.ExportForClient(bundle.ClientId) ?? [];
        string json;
        if (complianceExports.Count > 0)
        {
            var node = JsonSerializer.SerializeToNode(payload, ExportJsonOptions)!.AsObject();
            node["complianceDocuments"] = JsonSerializer.SerializeToNode(complianceExports, ExportJsonOptions);
            json = node.ToJsonString(ExportJsonOptions);
        }
        else
        {
            json = JsonSerializer.Serialize(payload, ExportJsonOptions);
        }
        var bytes = Encoding.UTF8.GetBytes(json);

        if (recordRequest)
        {
            await RecordCompletedActionAsync(
                PrivacyRequestType.Export,
                bundle.SubjectId,
                bundle.DisplayName,
                handledBy,
                $"Exported GDPR data package (JSON, {locations.Count} data locations).");
        }

        var fileName = $"gdpr-export-{SanitizeFileName(bundle.SubjectId)}-{asOf:yyyy-MM-dd}.json";
        return new PrivacyExportFile(fileName, bytes);
    }

    public async Task<PrivacyExportFile?> ExportCsvZipAsync(string subjectId, string? handledBy, bool recordRequest = true)
    {
        var bundle = await LoadSubjectBundleAsync(subjectId);
        if (bundle is null)
            return null;

        var asOf = TodayUtc();
        var locations = EvaluateLocations(bundle, asOf);
        locations.AddRange(EventPrivacyLocations(await BuildEventPrivacyPlanAsync(bundle), locations));
        if (_complianceDocuments is not null)
            locations.AddRange(_complianceDocuments.LocationsForClient(bundle.ClientId, asOf));

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddCsvEntry(archive, "summary.csv",
                ["subject_id", "subject_kind", "client_id", "display_name", "exported_utc", "total_locations"],
                [[bundle.SubjectId, bundle.SubjectKind, bundle.ClientId ?? "", bundle.DisplayName ?? "", _clock.UtcNow.ToString("O"), locations.Count.ToString()]]);

            if (bundle.Client is not null)
            {
                var c = bundle.Client;
                AddCsvEntry(archive, "client.csv",
                    ["id", "last_name", "first_name", "nickname", "title", "gender", "language", "date_of_birth",
                     "birth_city", "birth_region", "birth_nation", "document_type", "document_number", "document_expiry",
                     "document_city", "document_region", "document_nation", "nationality", "second_nationality",
                     "street", "street_number", "postal_code", "city", "region", "nation",
                     "phones", "emails", "tax_code", "vat_number", "notes"],
                    [[bundle.ClientId ?? "", c.LastName ?? "", c.FirstName ?? "", c.Nickname ?? "", c.Title ?? "", c.Gender ?? "",
                      c.Language ?? "", c.DateOfBirth?.ToString("yyyy-MM-dd") ?? "", c.BirthCity ?? "", c.BirthRegion ?? "", c.BirthNation ?? "",
                      c.DocumentType ?? "", c.DocumentNumber ?? "", c.DocumentExpiry?.ToString("yyyy-MM-dd") ?? "",
                      c.DocumentCity ?? "", c.DocumentRegion ?? "", c.DocumentNation ?? "", c.Nationality ?? "", c.SecondNationality ?? "",
                      c.Street ?? "", c.StreetNumber ?? "", c.PostalCode ?? "", c.City ?? "", c.Region ?? "", c.Nation ?? "",
                      string.Join("; ", CollectPhones(c)), string.Join("; ", CollectEmails(c)),
                      c.TaxCode ?? "", c.VatNumber ?? "", c.Notes ?? ""]]);
            }

            if (bundle.Client?.ComplianceFields is { Count: > 0 } complianceFields)
            {
                AddCsvEntry(archive, "compliance_fields.csv",
                    ["client_id", "field", "value"],
                    complianceFields.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                        .Select(kv => new[] { bundle.ClientId ?? "", kv.Key, kv.Value }));
            }

            var complianceDocumentExports = _complianceDocuments?.ExportForClient(bundle.ClientId) ?? [];
            if (complianceDocumentExports.Count > 0)
            {
                AddCsvEntry(archive, "compliance_documents.csv",
                    ["document_id", "country", "obligation", "format", "generated_utc", "period_from", "period_to", "record"],
                    complianceDocumentExports.SelectMany(d =>
                        (d.Records.Count > 0 ? d.Records : [""]).Select(record => new[]
                        {
                            d.DocumentId, d.CountryCode, d.ObligationId, d.Format, d.GeneratedAtUtc.ToString("O"),
                            d.PeriodFrom.ToString("yyyy-MM-dd"), d.PeriodTo.ToString("yyyy-MM-dd"), record
                        })));
            }

            AddCsvEntry(archive, "bookings.csv",
                ["id", "year", "role", "room_id", "arrival_date", "departure_date", "status", "source", "external_reference", "notes"],
                bundle.Bookings.Select(b => new[]
                {
                    b.Id, b.Model.Year.ToString(),
                    string.Equals(b.Model.BookerId, bundle.ClientId, StringComparison.OrdinalIgnoreCase) && !string.Equals(b.Model.ClientId, bundle.ClientId, StringComparison.OrdinalIgnoreCase) ? "booker" : "guest",
                    b.Model.RoomId ?? "", b.Model.ArrivalDate?.ToString("yyyy-MM-dd") ?? "", b.Model.DepartureDate?.ToString("yyyy-MM-dd") ?? "",
                    b.Model.Status ?? "", b.Model.Source ?? "", b.Model.ExternalReference ?? "", b.Model.Notes ?? ""
                }));

            AddCsvEntry(archive, "cancelled_bookings.csv",
                ["id", "year", "booking_id", "room_id", "arrival_date", "departure_date", "cancelled_at", "notes"],
                bundle.CancelledBookings.Select(cb => new[]
                {
                    cb.Id, cb.Model.Year.ToString(), cb.Model.BookingId ?? "", cb.Model.RoomId ?? "",
                    cb.Model.ArrivalDate?.ToString("yyyy-MM-dd") ?? "", cb.Model.DepartureDate?.ToString("yyyy-MM-dd") ?? "",
                    cb.Model.CancelledAt?.ToString("O") ?? "", cb.Model.Notes ?? ""
                }));

            AddCsvEntry(archive, "guest_registrations.csv",
                ["id", "year", "booking_id", "guest_number", "covered_by_lead", "card_state"],
                bundle.BookingGuests.Select(g => new[]
                {
                    g.Id, g.Model.Year.ToString(), g.Model.BookingId ?? "", g.Model.GuestNumber?.ToString() ?? "",
                    g.Model.CoveredByLead.ToString(), g.Model.CardState ?? ""
                }));

            AddCsvEntry(archive, "folios.csv",
                ["id", "year", "booking_id", "payer_id", "payer_kind", "name", "created_utc"],
                bundle.Folios.Select(f => new[]
                {
                    f.Id, f.Model.Year.ToString(), f.Model.BookingId ?? "", f.Model.PayerId ?? "",
                    f.Model.PayerKind ?? "", f.Model.Name ?? "", f.Model.CreatedUtc.ToString("O")
                }));

            AddCsvEntry(archive, "billing_documents.csv",
                ["id", "type", "state", "number", "booking_id", "year", "currency", "net_total", "tax_total", "gross_total",
                 "issued_utc", "payer_name", "payer_email", "recipient_name", "recipient_email"],
                bundle.Documents.Select(d => new[]
                {
                    d.Id, d.Model.Type ?? "", d.Model.State ?? "", d.Model.Number ?? "", d.Model.BookingId ?? "",
                    d.Model.Year.ToString(), d.Model.Currency ?? "", d.Model.NetTotal.ToString("F2"),
                    d.Model.TaxTotal.ToString("F2"), d.Model.GrossTotal.ToString("F2"),
                    d.Model.IssuedUtc?.ToString("O") ?? "", d.Model.Payer?.Name ?? "", d.Model.Payer?.Email ?? "",
                    d.Model.InvoiceRecipient?.Name ?? "", d.Model.InvoiceRecipient?.Email ?? ""
                }));

            AddCsvEntry(archive, "payments.csv",
                ["source", "id", "booking_or_debtor_id", "amount", "method", "reference", "date_utc"],
                bundle.PrepaymentPayments.Select(p => new[]
                {
                    "prepayment_payment", p.Id, p.Model.BookingId ?? "", p.Model.Amount.ToString("F2"),
                    p.Model.Method ?? "", p.Model.Reference ?? "", p.Model.PostedUtc.ToString("O")
                })
                .Concat(bundle.DebtorPayments.Select(p => new[]
                {
                    "debtor_payment", p.Id, p.Model.DebtorId ?? "", p.Model.Amount.ToString("F2"),
                    p.Model.Method ?? "", p.Model.Reference ?? "", p.Model.PostedUtc.ToString("O")
                }))
                .Concat(bundle.MoneyHistory.Select(m => new[]
                {
                    "money_history", m.Id, m.Model.CashRegisterId ?? "", (m.Model.Amount ?? 0).ToString("F2"),
                    m.Model.PaymentMethod ?? "", m.Model.Description ?? "", m.Model.Date?.ToString("yyyy-MM-dd") ?? ""
                })));

            AddCsvEntry(archive, "ledger_references.csv",
                ["id", "timestamp_utc", "booking_id", "entry_type", "account_code", "debit", "credit", "payer_name", "reference"],
                bundle.LedgerEntries.Select(l => new[]
                {
                    l.Id ?? "", l.Timestamp.ToString("O"), l.BookingId ?? "", l.EntryType ?? "",
                    l.AccountCode ?? "", l.Debit.ToString("F2"), l.Credit.ToString("F2"),
                    l.PayerName ?? "", l.Reference ?? ""
                }));

            AddCsvEntry(archive, "dunning_documents.csv",
                ["id", "reference_number", "invoice_number", "level", "level_name", "open_amount", "total_due", "currency", "created_utc", "sent_utc", "sent_channel"],
                bundle.DunningDocuments.Select(d => new[]
                {
                    d.Id, d.Model.ReferenceNumber ?? "", d.Model.InvoiceNumber ?? "", d.Model.Level.ToString(),
                    d.Model.LevelName ?? "", d.Model.OpenAmount.ToString("F2"), d.Model.TotalDue.ToString("F2"),
                    d.Model.Currency ?? "", d.Model.CreatedUtc.ToString("O"), d.Model.SentUtc?.ToString("O") ?? "", d.Model.SentChannel ?? ""
                }));

            AddCsvEntry(archive, "channel_data.csv",
                ["source", "id", "channel", "external_reference", "commission_amount", "status"],
                bundle.Commissions.Select(c => new[]
                {
                    "billing_commissions", c.Id, c.Model.Channel ?? "", c.Model.ExternalReference ?? "",
                    c.Model.CommissionAmount.ToString("F2"), c.Model.Status ?? ""
                }));

            AddCsvEntry(archive, "messages.csv",
                ["id", "type", "sender", "created_at", "body"],
                bundle.Messages.Select(m => new[]
                {
                    m.Id, m.Model.MessageType ?? "", m.Model.Sender ?? "", m.Model.CreatedAt?.ToString("O") ?? "", m.Model.Body ?? ""
                }));

            AddCsvEntry(archive, "access_principals.csv",
                ["id", "kind", "username", "email", "client_id", "roles"],
                bundle.Principals.Select(p => new[]
                {
                    p.Id, p.Model.Kind, p.Model.Username ?? "", p.Model.Email ?? "", p.Model.ClientId ?? "", string.Join("; ", p.Model.Roles)
                }));

            AddCsvEntry(archive, "retention_holds.csv",
                ["category", "collection", "record_id", "proposed_action", "rule_id", "provider_id", "retain_until", "reason"],
                locations.SelectMany(loc => loc.Holds.Count == 0
                    ? [new[] { loc.Category, loc.Collection, loc.RecordId, loc.ProposedEraseAction, "", "", "", "" }]
                    : loc.Holds.Select(h => new[]
                    {
                        loc.Category, loc.Collection, loc.RecordId, loc.ProposedEraseAction,
                        h.RuleId, h.ProviderId, h.RetainUntil?.ToString("yyyy-MM-dd") ?? "", h.Reason
                    })));
        }

        if (recordRequest)
        {
            await RecordCompletedActionAsync(
                PrivacyRequestType.Export,
                bundle.SubjectId,
                bundle.DisplayName,
                handledBy,
                $"Exported GDPR data package (CSV ZIP, {locations.Count} data locations).");
        }

        var fileName = $"gdpr-export-{SanitizeFileName(bundle.SubjectId)}-{asOf:yyyy-MM-dd}.zip";
        return new PrivacyExportFile(fileName, ms.ToArray());
    }

    // ---------- 4. Rectify ----------

    public async Task<PrivacyRectifyResultDto?> RectifyAsync(string subjectId, PrivacyRectifyRequest request, string? handledBy)
    {
        if (request?.Fields is null)
            throw new InvalidOperationException("Rectification fields are required.");

        var bundle = await LoadSubjectBundleAsync(subjectId);
        if (bundle is null)
            return null;

        var fields = request.Fields;
        var updatedFields = new List<string>();
        var updatedPayers = 0;

        if (bundle.Client is not null && !string.IsNullOrWhiteSpace(bundle.ClientId))
        {
            var c = bundle.Client;
            if (c.PrivacyErased)
                throw new InvalidOperationException("An anonymized client cannot be rectified.");
            if (!c.PrivacyErased && string.IsNullOrWhiteSpace(fields.LastName))
                throw new InvalidOperationException("LastName is required for an active client record.");

            TrackChange(updatedFields, "LastName", c.LastName, NormalizeNullable(fields.LastName), v => c.LastName = v);
            TrackChange(updatedFields, "FirstName", c.FirstName, NormalizeNullable(fields.FirstName), v => c.FirstName = v);
            TrackChange(updatedFields, "Nickname", c.Nickname, NormalizeNullable(fields.Nickname), v => c.Nickname = v);
            TrackChange(updatedFields, "Gender", c.Gender, NormalizeNullable(fields.Gender), v => c.Gender = v);
            TrackChange(updatedFields, "Title", c.Title, NormalizeNullable(fields.Title), v => c.Title = v);
            TrackChange(updatedFields, "Language", c.Language, NormalizeNullable(fields.Language), v => c.Language = v);
            if (c.DateOfBirth != fields.DateOfBirth) { updatedFields.Add("DateOfBirth"); c.DateOfBirth = fields.DateOfBirth; }
            TrackChange(updatedFields, "BirthCity", c.BirthCity, NormalizeNullable(fields.BirthCity), v => c.BirthCity = v);
            TrackChange(updatedFields, "BirthRegion", c.BirthRegion, NormalizeNullable(fields.BirthRegion), v => c.BirthRegion = v);
            TrackChange(updatedFields, "BirthNation", c.BirthNation, NormalizeNullable(fields.BirthNation), v => c.BirthNation = v);
            TrackChange(updatedFields, "DocumentNumber", c.DocumentNumber, NormalizeNullable(fields.DocumentNumber), v => c.DocumentNumber = v);
            if (c.DocumentExpiry != fields.DocumentExpiry) { updatedFields.Add("DocumentExpiry"); c.DocumentExpiry = fields.DocumentExpiry; }
            TrackChange(updatedFields, "DocumentType", c.DocumentType, NormalizeNullable(fields.DocumentType), v => c.DocumentType = v);
            TrackChange(updatedFields, "DocumentCity", c.DocumentCity, NormalizeNullable(fields.DocumentCity), v => c.DocumentCity = v);
            TrackChange(updatedFields, "DocumentRegion", c.DocumentRegion, NormalizeNullable(fields.DocumentRegion), v => c.DocumentRegion = v);
            TrackChange(updatedFields, "DocumentNation", c.DocumentNation, NormalizeNullable(fields.DocumentNation), v => c.DocumentNation = v);
            TrackChange(updatedFields, "Nationality", c.Nationality, NormalizeNullable(fields.Nationality), v => c.Nationality = v);
            TrackChange(updatedFields, "SecondNationality", c.SecondNationality, NormalizeNullable(fields.SecondNationality), v => c.SecondNationality = v);
            TrackChange(updatedFields, "Nation", c.Nation, NormalizeNullable(fields.Nation), v => c.Nation = v);
            TrackChange(updatedFields, "Region", c.Region, NormalizeNullable(fields.Region), v => c.Region = v);
            TrackChange(updatedFields, "City", c.City, NormalizeNullable(fields.City), v => c.City = v);
            TrackChange(updatedFields, "Street", c.Street, NormalizeNullable(fields.Street), v => c.Street = v);
            TrackChange(updatedFields, "StreetNumber", c.StreetNumber, NormalizeNullable(fields.StreetNumber), v => c.StreetNumber = v);
            TrackChange(updatedFields, "PostalCode", c.PostalCode, NormalizeNullable(fields.PostalCode), v => c.PostalCode = v);
            TrackChange(updatedFields, "TaxCode", c.TaxCode, NormalizeNullable(fields.TaxCode), v => c.TaxCode = v);
            TrackChange(updatedFields, "VatNumber", c.VatNumber, NormalizeNullable(fields.VatNumber), v => c.VatNumber = v);
            TrackChange(updatedFields, "Notes", c.Notes, NormalizeNullable(fields.Notes), v => c.Notes = v);

            var oldPhones = CollectPhones(c);
            var newPhones = NormalizeContactList(fields.Phones);
            if (!oldPhones.SequenceEqual(newPhones, StringComparer.Ordinal))
            {
                updatedFields.Add("Phones");
                c.Phones = newPhones.Count > 0 ? newPhones : null;
                c.Phone = newPhones.ElementAtOrDefault(0);
                c.Phone2 = newPhones.ElementAtOrDefault(1);
                c.Phone3 = newPhones.ElementAtOrDefault(2);
            }

            var oldEmails = CollectEmails(c);
            var newEmails = NormalizeContactList(fields.Emails);
            if (!oldEmails.SequenceEqual(newEmails, StringComparer.Ordinal))
            {
                updatedFields.Add("Emails");
                c.Emails = newEmails.Count > 0 ? newEmails : null;
                c.Email = newEmails.ElementAtOrDefault(0);
                c.Email2 = newEmails.ElementAtOrDefault(1);
                c.Email3 = newEmails.ElementAtOrDefault(2);
            }

            await _store.PutAsync("clients", bundle.ClientId, c);

            // Sync matching working payer records (never mutates billing_issued snapshots)
            var updatedName = FormatClientName(c);
            foreach (var (payerId, payer) in bundle.Payers)
            {
                if (!string.Equals(payer.ClientId, bundle.ClientId, StringComparison.OrdinalIgnoreCase))
                    continue;
                payer.Name = updatedName;
                payer.Street = c.Street;
                payer.StreetNumber = c.StreetNumber;
                payer.PostalCode = c.PostalCode;
                payer.City = c.City;
                payer.Region = c.Region;
                payer.Country = c.Nation;
                payer.VatNumber = c.VatNumber;
                payer.CodiceFiscale = c.TaxCode;
                payer.Language = c.Language;
                await _store.PutAsync(BillingService.PayerCollection, payerId, payer);
                updatedPayers++;
            }

            InvalidateCaches();
        }
        else if (bundle.SubjectKind == "Payer" && bundle.Payers.Count > 0)
        {
            var (payerId, payer) = bundle.Payers[0];
            var newName = NormalizeNullable(string.Join(" ", new[] { fields.FirstName, fields.LastName }.Where(s => !string.IsNullOrWhiteSpace(s))));
            TrackChange(updatedFields, "Name", payer.Name, newName, v => payer.Name = v);
            TrackChange(updatedFields, "Street", payer.Street, NormalizeNullable(fields.Street), v => payer.Street = v);
            TrackChange(updatedFields, "StreetNumber", payer.StreetNumber, NormalizeNullable(fields.StreetNumber), v => payer.StreetNumber = v);
            TrackChange(updatedFields, "PostalCode", payer.PostalCode, NormalizeNullable(fields.PostalCode), v => payer.PostalCode = v);
            TrackChange(updatedFields, "City", payer.City, NormalizeNullable(fields.City), v => payer.City = v);
            TrackChange(updatedFields, "Region", payer.Region, NormalizeNullable(fields.Region), v => payer.Region = v);
            TrackChange(updatedFields, "Country", payer.Country, NormalizeNullable(fields.Nation), v => payer.Country = v);
            TrackChange(updatedFields, "VatNumber", payer.VatNumber, NormalizeNullable(fields.VatNumber), v => payer.VatNumber = v);
            TrackChange(updatedFields, "CodiceFiscale", payer.CodiceFiscale, NormalizeNullable(fields.TaxCode), v => payer.CodiceFiscale = v);
            await _store.PutAsync(BillingService.PayerCollection, payerId, payer);
            updatedPayers = 1;
            InvalidateCaches();
        }
        else
        {
            throw new InvalidOperationException("Only client or payer records can be rectified through this endpoint.");
        }

        var summary = updatedFields.Count == 0
            ? "Rectification requested; no fields changed."
            : $"Rectified fields: {string.Join(", ", updatedFields)}" + (string.IsNullOrWhiteSpace(request.Reason) ? "" : $" ({request.Reason.Trim()})");

        var reqId = await CompleteOrCreateRequestAsync(
            request.RequestId,
            PrivacyRequestType.Rectify,
            bundle.SubjectId,
            bundle.DisplayName,
            handledBy,
            summary);

        return new PrivacyRectifyResultDto(
            SubjectId: bundle.SubjectId,
            RequestId: reqId,
            UpdatedFields: updatedFields,
            UpdatedPayerRecords: updatedPayers,
            CompletedUtc: _clock.UtcNow);
    }

    // ---------- 5. Erase preview & staged execution ----------

    public async Task<PrivacyErasePreviewDto?> PreviewEraseAsync(string subjectId)
    {
        var bundle = await LoadSubjectBundleAsync(subjectId);
        if (bundle is null)
            return null;

        var asOf = TodayUtc();
        var locations = EvaluateLocations(bundle, asOf);
        locations.AddRange(EventPrivacyLocations(await BuildEventPrivacyPlanAsync(bundle), locations));
        if (_complianceDocuments is not null)
            locations.AddRange(_complianceDocuments.LocationsForClient(bundle.ClientId, asOf));
        var items = locations
            .Select(l => new PrivacyEraseItemDto(l.Category, l.Collection, l.RecordId, l.Summary, l.ProposedEraseAction, l.Holds))
            .ToList();

        var notes = new List<string>(bundle.LinkNotes);
        if (items.Any(i => i.Action == PrivacyEraseAction.Retain))
            notes.Add("Records marked 'retain' are protected by active retention holds and will not be altered.");
        if (items.Any(i => i.Action == PrivacyEraseAction.Anonymize))
            notes.Add("Records marked 'anonymize' replace the identity with an anonymous guest and a stable anonymous reference. Other personal fields are cleared while preserving structural/financial integrity.");

        return new PrivacyErasePreviewDto(
            SubjectId: bundle.SubjectId,
            DisplayName: bundle.DisplayName,
            AsOfDate: asOf,
            DeleteCount: items.Count(i => i.Action == PrivacyEraseAction.Delete),
            AnonymizeCount: items.Count(i => i.Action == PrivacyEraseAction.Anonymize),
            RetainCount: items.Count(i => i.Action == PrivacyEraseAction.Retain),
            AlreadyErasedCount: items.Count(i => i.Action == PrivacyEraseAction.AlreadyErased),
            Items: items,
            Notes: notes);
    }

    public async Task<PrivacyEraseResultDto?> EraseAsync(string subjectId, PrivacyEraseRequest request, string? handledBy)
    {
        if (request is null || !request.Confirm)
            throw new InvalidOperationException("Explicit confirmation (confirm=true) is required to execute erasure.");

        var bundle = await LoadSubjectBundleAsync(subjectId);
        if (bundle is null)
            return null;

        var asOf = TodayUtc();
        var nowUtc = _clock.UtcNow;
        var locations = EvaluateLocations(bundle, asOf);

        var executedItems = new List<PrivacyEraseItemDto>();
        var deleted = 0;
        var anonymized = 0;
        var retained = 0;
        var skippedAlreadyErased = 0;

        await RunStagedUnitAsync("privacy", async () =>
        {
            // The bundle still contains the original personal data needed to find and scrub event payloads.
            var eventPrivacy = await BuildEventPrivacyPlanAsync(bundle);
            locations.AddRange(EventPrivacyLocations(eventPrivacy, locations));

            foreach (var loc in locations)
            {
                if (loc.Collection is IntegrationEventService.EventsCollection or IntegrationEventService.DeliveriesCollection)
                {
                    switch (loc.ProposedEraseAction)
                    {
                        case PrivacyEraseAction.Retain: retained++; break;
                        case PrivacyEraseAction.Anonymize: anonymized++; break;
                        case PrivacyEraseAction.AlreadyErased: skippedAlreadyErased++; break;
                    }
                    executedItems.Add(new PrivacyEraseItemDto(loc.Category, loc.Collection, loc.RecordId, loc.Summary, loc.ProposedEraseAction, loc.Holds));
                    continue;
                }

                switch (loc.ProposedEraseAction)
                {
                    case PrivacyEraseAction.Retain:
                        retained++;
                        executedItems.Add(new PrivacyEraseItemDto(loc.Category, loc.Collection, loc.RecordId, loc.Summary, PrivacyEraseAction.Retain, loc.Holds));
                        break;

                    case PrivacyEraseAction.AlreadyErased:
                        skippedAlreadyErased++;
                        executedItems.Add(new PrivacyEraseItemDto(loc.Category, loc.Collection, loc.RecordId, loc.Summary, PrivacyEraseAction.AlreadyErased, loc.Holds));
                        break;

                    case PrivacyEraseAction.Informational:
                        executedItems.Add(new PrivacyEraseItemDto(loc.Category, loc.Collection, loc.RecordId, loc.Summary, PrivacyEraseAction.Informational, loc.Holds));
                        break;

                    case PrivacyEraseAction.Delete:
                        await DeleteRecordAsync(loc.Collection, loc.RecordId);
                        deleted++;
                        executedItems.Add(new PrivacyEraseItemDto(loc.Category, loc.Collection, loc.RecordId, loc.Summary, PrivacyEraseAction.Delete, loc.Holds));
                        break;

                    case PrivacyEraseAction.Anonymize:
                        var changed = await AnonymizeRecordAsync(bundle, loc.Collection, loc.RecordId, nowUtc);
                        if (changed)
                        {
                            anonymized++;
                            executedItems.Add(new PrivacyEraseItemDto(loc.Category, loc.Collection, loc.RecordId, loc.Summary, PrivacyEraseAction.Anonymize, loc.Holds));
                        }
                        else
                        {
                            skippedAlreadyErased++;
                            executedItems.Add(new PrivacyEraseItemDto(loc.Category, loc.Collection, loc.RecordId, loc.Summary, PrivacyEraseAction.AlreadyErased, loc.Holds));
                        }
                        break;
                }
            }
            await ApplyEventPrivacyPlanAsync(bundle, eventPrivacy, locations);

            if (locations.Any(l => l.Collection == "clients"
                && (l.ProposedEraseAction == PrivacyEraseAction.Anonymize || l.ProposedEraseAction == PrivacyEraseAction.AlreadyErased)))
            {
                var previousRequests = await ReadCollectionAsync<PrivacyRequestStorage>(RequestCollection);
                foreach (var (requestId, previousRequest) in previousRequests)
                {
                    if (string.Equals(previousRequest.SubjectId, bundle.SubjectId, StringComparison.OrdinalIgnoreCase)
                        && previousRequest.SubjectSummary != MarkerFor(bundle))
                    {
                        previousRequest.SubjectSummary = MarkerFor(bundle);
                        await _store.PutAsync(RequestCollection, requestId, previousRequest);
                    }
                }
            }
            return true;
        });

        if (_complianceDocuments is not null)
        {
            foreach (var loc in _complianceDocuments.LocationsForClient(bundle.ClientId, asOf))
            {
                var action = loc.ProposedEraseAction;
                if (action == PrivacyEraseAction.Retain)
                {
                    retained++;
                }
                else if (_complianceDocuments.EraseClient(loc.RecordId, bundle.ClientId, asOf))
                {
                    anonymized++;
                }
                else
                {
                    action = PrivacyEraseAction.AlreadyErased;
                    skippedAlreadyErased++;
                }
                executedItems.Add(new PrivacyEraseItemDto(loc.Category, loc.Collection, loc.RecordId, loc.Summary, action, loc.Holds));
            }
        }

        InvalidateCaches();

        var isNoOp = deleted == 0 && anonymized == 0;
        var actionSummary = isNoOp
            ? $"Erasure idempotent no-op (retained: {retained}, already erased: {skippedAlreadyErased})."
            : $"Erasure completed: deleted {deleted}, anonymized {anonymized}, retained {retained}, already erased {skippedAlreadyErased}."
              + (string.IsNullOrWhiteSpace(request.Reason) ? "" : $" Reason: {request.Reason.Trim()}");

        var reqId = await CompleteOrCreateRequestAsync(
            request.RequestId,
            PrivacyRequestType.Erase,
            bundle.SubjectId,
            MarkerFor(bundle),
            handledBy,
            actionSummary);

        if (_events is not null)
        {
            await _events.PublishAsync(
                IntegrationEventTypes.PrivacyGuestErased,
                "hoteldruid.privacy",
                entityType: "guest_subject",
                entityId: bundle.SubjectId,
                payload: new Dictionary<string, object?>
                {
                    ["subjectId"] = bundle.SubjectId,
                    ["requestId"] = reqId,
                    ["deletedCount"] = deleted,
                    ["anonymizedCount"] = anonymized
                },
                actor: handledBy);
        }

        return new PrivacyEraseResultDto(
            SubjectId: bundle.SubjectId,
            RequestId: reqId,
            CompletedUtc: nowUtc,
            DeletedCount: deleted,
            AnonymizedCount: anonymized,
            RetainedCount: retained,
            SkippedAlreadyErasedCount: skippedAlreadyErased,
            IdempotentNoOp: isNoOp,
            Items: executedItems);
    }

    // ---------- 6. Request log ----------

    public async Task<List<PrivacyRequestLogDto>> ListRequestsAsync(string? statusFilter = null, string? typeFilter = null)
    {
        var asOf = TodayUtc();
        var entries = await ReadCollectionAsync<PrivacyRequestStorage>(RequestCollection);
        var list = entries
            .Select(kv => ToRequestDto(kv.Key, kv.Value, asOf))
            .ToList();

        if (!string.IsNullOrWhiteSpace(statusFilter))
        {
            var sf = statusFilter.Trim().ToLowerInvariant();
            if (sf == "overdue")
                list = list.Where(r => r.IsOverdue).ToList();
            else
                list = list.Where(r => string.Equals(r.Status, sf, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        if (!string.IsNullOrWhiteSpace(typeFilter))
        {
            var tf = typeFilter.Trim().ToLowerInvariant();
            list = list.Where(r => string.Equals(r.Type, tf, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return list
            .OrderByDescending(r => r.IsOverdue)
            .ThenByDescending(r => r.CreatedUtc)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<PrivacyRequestLogDto> CreateRequestAsync(PrivacyRequestCreateDto request, string? handledBy)
    {
        if (request is null || !PrivacyRequestType.IsKnown(request.Type))
            throw new InvalidOperationException("Request type must be access, export, rectify, or erase.");
        if (string.IsNullOrWhiteSpace(request.SubjectId))
            throw new InvalidOperationException("SubjectId is required.");

        var asOf = TodayUtc();
        var requestedDate = request.RequestedDate ?? asOf;
        var dueDate = requestedDate.AddMonths(1);
        var id = "pr_" + Guid.NewGuid().ToString("N")[..12];

        var stored = new PrivacyRequestStorage
        {
            Type = PrivacyRequestType.Normalize(request.Type),
            SubjectId = request.SubjectId.Trim(),
            SubjectSummary = NormalizeNullable(request.SubjectSummary),
            RequestedDate = requestedDate,
            DueDate = dueDate,
            Status = PrivacyRequestStatus.Open,
            HandledBy = NormalizeNullable(handledBy),
            CreatedUtc = _clock.UtcNow,
            Notes = NormalizeNullable(request.Notes)
        };

        await _store.PutAsync(RequestCollection, id, stored);
        return ToRequestDto(id, stored, asOf);
    }

    public async Task<PrivacyRequestLogDto?> UpdateRequestAsync(string id, PrivacyRequestUpdateDto request, string? handledBy)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        var stored = await _store.GetAsync<PrivacyRequestStorage>(RequestCollection, id);
        if (stored is null)
            return null;

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            if (!PrivacyRequestStatus.IsKnown(request.Status))
                throw new InvalidOperationException("Status must be open, completed, or rejected.");
            var normalized = PrivacyRequestStatus.Normalize(request.Status);
            stored.Status = normalized;
            if (normalized == PrivacyRequestStatus.Completed && stored.CompletedUtc is null)
                stored.CompletedUtc = _clock.UtcNow;
            else if (normalized == PrivacyRequestStatus.Open)
                stored.CompletedUtc = null;
        }

        if (request.ActionSummary is not null)
            stored.ActionSummary = NormalizeNullable(request.ActionSummary);
        if (request.Notes is not null)
            stored.Notes = NormalizeNullable(request.Notes);
        if (!string.IsNullOrWhiteSpace(handledBy))
            stored.HandledBy = handledBy;

        await _store.PutAsync(RequestCollection, id, stored);
        return ToRequestDto(id, stored, TodayUtc());
    }

    // ---------- Internal subject resolution & evaluation ----------

    private sealed class SubjectBundle
    {
        public required string SubjectId { get; init; }
        public required string SubjectKind { get; init; }
        public string? ClientId { get; init; }
        public string? DisplayName { get; init; }
        public ClientStorageModel? Client { get; init; }
        public SystemConfiguration? Configuration { get; init; }
        public List<(string Id, BookingStorageModel Model)> Bookings { get; } = [];
        public List<(string Id, CancelledBookingStorageModel Model)> CancelledBookings { get; } = [];
        public List<(string Id, BookingGuestStorageModel Model)> BookingGuests { get; } = [];
        public List<(string Id, BillingFolioStorage Model)> Folios { get; } = [];
        public List<(string Id, BillingDocumentStorage Model, BillingIssuedSnapshotStorage? Issued)> Documents { get; } = [];
        public List<(string Id, BillingPayerStorage Model)> Payers { get; } = [];
        public List<(string Id, BillingDebtorStorage Model)> Debtors { get; } = [];
        public List<(string Id, BillingPrepaymentPaymentStorage Model)> PrepaymentPayments { get; } = [];
        public List<(string Id, BillingDebtorPaymentStorage Model)> DebtorPayments { get; } = [];
        public List<(string Id, MoneyHistoryStorageModel Model)> MoneyHistory { get; } = [];
        public List<LedgerEntry> LedgerEntries { get; } = [];
        public List<(string Id, BillingDunningDocumentStorage Model)> DunningDocuments { get; } = [];
        public List<(string Id, ChannelCommissionStorage Model)> Commissions { get; } = [];
        public List<(string Id, MessageStorageModel Model)> Messages { get; } = [];
        public List<(string Id, AccessPrincipal Model)> Principals { get; } = [];
        public List<string> LinkNotes { get; } = [];
        public bool LinkEnabled { get; set; }
        public string? LinkRole { get; set; }
    }

    private async Task<SubjectBundle?> LoadSubjectBundleAsync(string rawSubjectId)
    {
        if (string.IsNullOrWhiteSpace(rawSubjectId))
            return null;

        var trimmed = Uri.UnescapeDataString(rawSubjectId.Trim());
        string kind;
        string rawId;

        if (trimmed.StartsWith("client:", StringComparison.OrdinalIgnoreCase))
        {
            kind = "Client";
            rawId = trimmed["client:".Length..];
        }
        else if (trimmed.StartsWith("payer:", StringComparison.OrdinalIgnoreCase))
        {
            kind = "Payer";
            rawId = trimmed["payer:".Length..];
        }
        else if (trimmed.StartsWith("principal:", StringComparison.OrdinalIgnoreCase))
        {
            kind = "AccessPrincipal";
            rawId = trimmed["principal:".Length..];
        }
        else
        {
            kind = "Client";
            rawId = trimmed;
        }

        var config = await _configStore.GetAsync();
        ClientStorageModel? client = null;
        string? clientId = null;
        string? displayName = null;

        if (kind == "Client")
        {
            client = await _store.GetAsync<ClientStorageModel>("clients", rawId);
            if (client is null)
                return null;
            clientId = rawId;
            displayName = FormatClientName(client) ?? (client.PrivacyErased ? AnonymousGuest.Format(AnonymousGuest.Reference(rawId)) : rawId);
        }
        else if (kind == "Payer")
        {
            var payer = await _store.GetAsync<BillingPayerStorage>(BillingService.PayerCollection, rawId);
            if (payer is null)
                return null;
            if (!string.IsNullOrWhiteSpace(payer.ClientId))
            {
                var linkedClient = await _store.GetAsync<ClientStorageModel>("clients", payer.ClientId);
                if (linkedClient is not null)
                {
                    kind = "Client";
                    clientId = payer.ClientId;
                    client = linkedClient;
                    rawId = payer.ClientId;
                    displayName = FormatClientName(linkedClient) ?? NonEmpty(payer.Name) ?? rawId;
                }
            }
            displayName ??= NonEmpty(payer.Name) ?? rawId;
        }
        else if (kind == "AccessPrincipal")
        {
            var principal = await _store.GetAsync<AccessPrincipal>(AccessDirectory.Collection, rawId);
            if (principal is null)
                return null;
            displayName = NonEmpty(principal.Username) ?? NonEmpty(principal.Email) ?? rawId;
        }

        var canonicalSubjectId = kind switch
        {
            "Client" => "client:" + rawId,
            "Payer" => "payer:" + rawId,
            _ => "principal:" + rawId
        };

        var bundle = new SubjectBundle
        {
            SubjectId = canonicalSubjectId,
            SubjectKind = kind,
            ClientId = clientId,
            DisplayName = displayName,
            Client = client,
            Configuration = config
        };

        var allBookings = await ReadCollectionAsync<BookingStorageModel>("bookings");
        var allCancelled = await ReadCollectionAsync<CancelledBookingStorageModel>("cancelled_bookings");
        var allGuests = await ReadCollectionAsync<BookingGuestStorageModel>("booking_guests");
        var allFolios = await ReadCollectionAsync<BillingFolioStorage>(BillingService.FolioCollection);
        var allPayers = await ReadCollectionAsync<BillingPayerStorage>(BillingService.PayerCollection);
        var allDebtors = await ReadCollectionAsync<BillingDebtorStorage>(BillingService.DebtorCollection);
        var allDocs = await ReadCollectionAsync<BillingDocumentStorage>(BillingService.DocumentCollection);
        var allIssued = await ReadCollectionAsync<BillingIssuedSnapshotStorage>(BillingService.IssuedCollection);
        var allPrepay = await ReadCollectionAsync<BillingPrepaymentPaymentStorage>(BillingService.PrepaymentPaymentCollection);
        var allDebtorPay = await ReadCollectionAsync<BillingDebtorPaymentStorage>(BillingService.DebtorPaymentCollection);
        var allMoney = await ReadCollectionAsync<MoneyHistoryStorageModel>("money_history");
        var allDunning = await ReadCollectionAsync<BillingDunningDocumentStorage>(BillingService.DunningDocumentCollection);
        var allCommissions = await ReadCollectionAsync<ChannelCommissionStorage>(ChannelCommissionService.Collection);
        var allMessages = await ReadCollectionAsync<MessageStorageModel>("messages");
        var allPrincipals = await ReadCollectionAsync<AccessPrincipal>(AccessDirectory.Collection);
        var allLedger = await _ledger.ReadAllAsync();

        var bookingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var payerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var debtorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var docIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var groupKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (kind == "Payer")
            payerIds.Add(rawId);

        if (!string.IsNullOrWhiteSpace(clientId))
        {
            foreach (var (id, b) in allBookings)
            {
                if (string.Equals(b.ClientId, clientId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(b.BookerId, clientId, StringComparison.OrdinalIgnoreCase))
                {
                    bundle.Bookings.Add((id, b));
                    bookingIds.Add(id);
                    var gk = GroupKeys.For(b);
                    if (!string.IsNullOrWhiteSpace(gk))
                        groupKeys.Add(gk);
                }
            }

            foreach (var (id, cb) in allCancelled)
            {
                if (string.Equals(cb.ClientId, clientId, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(cb.BookingId) && bookingIds.Contains(cb.BookingId)))
                {
                    bundle.CancelledBookings.Add((id, cb));
                    if (!string.IsNullOrWhiteSpace(cb.BookingId))
                        bookingIds.Add(cb.BookingId);
                }
            }

            foreach (var (id, g) in allGuests)
            {
                if (string.Equals(g.ClientId, clientId, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(g.BookingId) && bookingIds.Contains(g.BookingId)))
                {
                    bundle.BookingGuests.Add((id, g));
                }
            }

            foreach (var (id, p) in allPayers)
            {
                if (string.Equals(p.ClientId, clientId, StringComparison.OrdinalIgnoreCase))
                    payerIds.Add(id);
            }
        }

        // Folios linked by booking or payer
        foreach (var (id, f) in allFolios)
        {
            if ((!string.IsNullOrWhiteSpace(f.BookingId) && bookingIds.Contains(f.BookingId))
                || (!string.IsNullOrWhiteSpace(f.PayerId) && payerIds.Contains(f.PayerId)))
            {
                bundle.Folios.Add((id, f));
                if (!string.IsNullOrWhiteSpace(f.PayerId))
                    payerIds.Add(f.PayerId);
            }
        }

        // Payers
        foreach (var pid in payerIds.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (allPayers.TryGetValue(pid, out var p))
                bundle.Payers.Add((pid, p));
        }

        // Debtors linked to payers
        foreach (var (id, d) in allDebtors)
        {
            if (!string.IsNullOrWhiteSpace(d.PayerId) && payerIds.Contains(d.PayerId))
            {
                bundle.Debtors.Add((id, d));
                debtorIds.Add(id);
            }
        }

        // Billing documents & issued snapshots
        foreach (var (id, doc) in allDocs)
        {
            var matchesBooking = !string.IsNullOrWhiteSpace(doc.BookingId) && bookingIds.Contains(doc.BookingId);
            var matchesPayer = !string.IsNullOrWhiteSpace(doc.PayerId) && payerIds.Contains(doc.PayerId);
            var matchesDebtor = !string.IsNullOrWhiteSpace(doc.DebtorId) && debtorIds.Contains(doc.DebtorId);
            var matchesGroup = doc.BookingIds is not null && doc.BookingIds.Any(bid => bookingIds.Contains(bid));
            if (matchesBooking || matchesPayer || matchesDebtor || matchesGroup)
            {
                allIssued.TryGetValue(id, out var issued);
                bundle.Documents.Add((id, doc, issued));
                docIds.Add(id);
                if (!string.IsNullOrWhiteSpace(doc.DebtorId))
                    debtorIds.Add(doc.DebtorId);
            }
        }

        // Payments
        foreach (var (id, pp) in allPrepay)
        {
            if ((!string.IsNullOrWhiteSpace(pp.BookingId) && bookingIds.Contains(pp.BookingId))
                || (!string.IsNullOrWhiteSpace(pp.DocumentId) && docIds.Contains(pp.DocumentId))
                || (!string.IsNullOrWhiteSpace(pp.DebtorId) && debtorIds.Contains(pp.DebtorId)))
            {
                bundle.PrepaymentPayments.Add((id, pp));
            }
        }

        foreach (var (id, dp) in allDebtorPay)
        {
            if (!string.IsNullOrWhiteSpace(dp.DebtorId) && debtorIds.Contains(dp.DebtorId))
                bundle.DebtorPayments.Add((id, dp));
        }

        var subjectEmails = client is not null ? CollectEmails(client) : [];
        var subjectFullName = client is not null ? FormatClientName(client) : displayName;

        foreach (var (id, mh) in allMoney)
        {
            if (!string.IsNullOrWhiteSpace(subjectFullName) && !string.IsNullOrWhiteSpace(mh.Person)
                && string.Equals(mh.Person.Trim(), subjectFullName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                bundle.MoneyHistory.Add((id, mh));
            }
        }

        // Ledger references
        foreach (var entry in allLedger)
        {
            var matchesBooking = !string.IsNullOrWhiteSpace(entry.BookingId) && bookingIds.Contains(entry.BookingId);
            var matchesDebtor = !string.IsNullOrWhiteSpace(entry.DebtorId) && debtorIds.Contains(entry.DebtorId);
            if (matchesBooking || matchesDebtor)
                bundle.LedgerEntries.Add(entry);
        }

        // Dunning documents
        foreach (var (id, dd) in allDunning)
        {
            if ((!string.IsNullOrWhiteSpace(dd.InvoiceId) && docIds.Contains(dd.InvoiceId))
                || (!string.IsNullOrWhiteSpace(dd.DebtorId) && debtorIds.Contains(dd.DebtorId))
                || (!string.IsNullOrWhiteSpace(dd.PayerId) && payerIds.Contains(dd.PayerId))
                || (!string.IsNullOrWhiteSpace(dd.BookingId) && bookingIds.Contains(dd.BookingId)))
            {
                bundle.DunningDocuments.Add((id, dd));
            }
        }

        // Channel commissions
        foreach (var (id, comm) in allCommissions)
        {
            if (!string.IsNullOrWhiteSpace(comm.GroupKey) && groupKeys.Contains(comm.GroupKey))
                bundle.Commissions.Add((id, comm));
        }

        // Messages
        foreach (var (id, msg) in allMessages)
        {
            var matchesExtra = msg.ExtraData is not null && (
                (!string.IsNullOrWhiteSpace(clientId) && msg.ExtraData.Values.Any(v => string.Equals(v, clientId, StringComparison.OrdinalIgnoreCase)))
                || msg.ExtraData.Values.Any(v => !string.IsNullOrWhiteSpace(v) && bookingIds.Contains(v!)));
            var matchesSender = !string.IsNullOrWhiteSpace(msg.Sender) && subjectEmails.Any(e => msg.Sender.Contains(e, StringComparison.OrdinalIgnoreCase));
            if (matchesExtra || matchesSender)
                bundle.Messages.Add((id, msg));
        }

        // Access principals
        if (kind == "AccessPrincipal")
        {
            if (allPrincipals.TryGetValue(rawId, out var ap))
                bundle.Principals.Add((rawId, ap));
        }
        else
        {
            foreach (var (id, ap) in allPrincipals)
            {
                var matchesClient = !string.IsNullOrWhiteSpace(clientId) && string.Equals(ap.ClientId, clientId, StringComparison.OrdinalIgnoreCase);
                var matchesEmail = !string.IsNullOrWhiteSpace(ap.Email) && subjectEmails.Any(e => string.Equals(e, ap.Email, StringComparison.OrdinalIgnoreCase));
                if (matchesClient || matchesEmail)
                    bundle.Principals.Add((id, ap));
            }
        }

        // Link replication notes
        if (_linkSettings is not null)
        {
            var link = await _linkSettings.ReadAsync();
            bundle.LinkEnabled = link.Enabled;
            bundle.LinkRole = link.Role;
            if (link.Enabled)
            {
                bundle.LinkNotes.Add($"Desk Link replication is enabled (role: {link.Role}). Rectifications and erasures replicate through the Link journal to connected desks.");
            }
            else
            {
                bundle.LinkNotes.Add("Desk Link replication is disabled; all personal data resides in this desk's file store.");
            }
        }

        return bundle;
    }

    private List<PrivacyDataLocationDto> EvaluateLocations(SubjectBundle bundle, DateOnly asOf)
    {
        var locations = new List<PrivacyDataLocationDto>();
        var bookingDepartureById = bundle.Bookings.ToDictionary(b => b.Id, b => b.Model.ActualDepartureDate ?? b.Model.DepartureDate, StringComparer.OrdinalIgnoreCase);
        var ledgerBookingIds = bundle.LedgerEntries
            .Where(l => !string.IsNullOrWhiteSpace(l.BookingId))
            .Select(l => l.BookingId!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var retainedPayerIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var retainedDebtorIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Issued & draft billing documents
        foreach (var (id, doc, issued) in bundle.Documents)
        {
            var isIssued = BillingDocumentState.IsIssuedFamily(doc.State) || issued is not null;
            var refDate = doc.IssuedUtc.HasValue
                ? DateOnly.FromDateTime(doc.IssuedUtc.Value)
                : (issued is not null ? DateOnly.FromDateTime(issued.IssuedUtc) : DateOnly.FromDateTime(doc.CreatedUtc));

            var holds = EvaluateHolds(new PrivacyRetentionContext(
                Category: PrivacyRecordCategory.Invoice,
                RecordId: id,
                ReferenceDate: refDate,
                IsIssuedFinancialDocument: isIssued,
                DocumentType: doc.Type,
                Configuration: bundle.Configuration), asOf);

            var pii = CollectPartySnapshotFields(doc.Payer, "payer.")
                .Concat(CollectPartySnapshotFields(doc.InvoiceRecipient, "recipient."))
                .ToList();

            string action;
            if (holds.Count > 0)
            {
                action = PrivacyEraseAction.Retain;
                if (!string.IsNullOrWhiteSpace(doc.PayerId)) retainedPayerIds.Add(doc.PayerId);
                if (!string.IsNullOrWhiteSpace(doc.DebtorId)) retainedDebtorIds.Add(doc.DebtorId);
            }
            else if (pii.Count == 0)
            {
                action = PrivacyEraseAction.AlreadyErased;
            }
            else
            {
                action = PrivacyEraseAction.Anonymize;
            }

            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.Invoice,
                Collection: BillingService.DocumentCollection,
                RecordId: id,
                Summary: $"{doc.Type ?? "Document"} {doc.Number ?? id} ({doc.State ?? "Draft"}, {doc.GrossTotal:F2} {doc.Currency ?? "EUR"})",
                ReferenceDate: refDate,
                PersonalFields: pii,
                HasLegalHold: holds.Count > 0,
                Holds: holds,
                ProposedEraseAction: action));
        }

        // 2. Bookings
        foreach (var (id, b) in bundle.Bookings)
        {
            var dep = b.ActualDepartureDate ?? b.DepartureDate;
            var holds = EvaluateHolds(new PrivacyRetentionContext(
                Category: PrivacyRecordCategory.Booking,
                RecordId: id,
                ReferenceDate: dep,
                Configuration: bundle.Configuration), asOf);

            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(b.Notes)) pii.Add("notes");
            if (!string.IsNullOrWhiteSpace(b.ExternalReference)) pii.Add("externalReference");
            if (!string.IsNullOrWhiteSpace(b.ChannelRoomReference)) pii.Add("channelRoomReference");
            if (!string.IsNullOrWhiteSpace(b.PrepaidReference)) pii.Add("prepaidReference");

            string action;
            if (holds.Count > 0)
            {
                action = PrivacyEraseAction.Retain;
            }
            else if (pii.Count == 0)
            {
                action = PrivacyEraseAction.AlreadyErased;
            }
            else
            {
                action = PrivacyEraseAction.Anonymize;
            }

            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.Booking,
                Collection: "bookings",
                RecordId: id,
                Summary: $"Booking {id} ({b.ArrivalDate?.ToString("yyyy-MM-dd") ?? "?"} to {b.DepartureDate?.ToString("yyyy-MM-dd") ?? "?"}, {b.Status ?? "active"})",
                ReferenceDate: dep,
                PersonalFields: pii,
                HasLegalHold: holds.Count > 0,
                Holds: holds,
                ProposedEraseAction: action));
        }

        // 3. Cancelled bookings
        foreach (var (id, cb) in bundle.CancelledBookings)
        {
            var refDate = cb.CancelledAt.HasValue ? DateOnly.FromDateTime(cb.CancelledAt.Value) : cb.DepartureDate;
            var referencedByLedger = !string.IsNullOrWhiteSpace(cb.BookingId) && ledgerBookingIds.Contains(cb.BookingId);
            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(cb.Notes)) pii.Add("notes");

            string action;
            if (!referencedByLedger)
            {
                action = PrivacyEraseAction.Delete;
            }
            else
            {
                action = pii.Count == 0 ? PrivacyEraseAction.AlreadyErased : PrivacyEraseAction.Anonymize;
            }

            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.CancelledBooking,
                Collection: "cancelled_bookings",
                RecordId: id,
                Summary: $"Cancelled booking {cb.BookingId ?? id} ({cb.ArrivalDate?.ToString("yyyy-MM-dd") ?? "?"})",
                ReferenceDate: refDate,
                PersonalFields: pii,
                HasLegalHold: false,
                Holds: [],
                ProposedEraseAction: action));
        }

        // 4. Guest registrations (booking_guests)
        foreach (var (id, g) in bundle.BookingGuests)
        {
            DateOnly? dep = !string.IsNullOrWhiteSpace(g.BookingId) && bookingDepartureById.TryGetValue(g.BookingId, out var d) ? d : null;
            var holds = EvaluateHolds(new PrivacyRetentionContext(
                Category: PrivacyRecordCategory.GuestRegistration,
                RecordId: id,
                ReferenceDate: dep,
                RegistrationStandard: bundle.Configuration?.RegistrationStandard,
                Configuration: bundle.Configuration), asOf);

            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(g.ClientId)) pii.Add("clientId");
            if (!string.IsNullOrWhiteSpace(g.CardState)) pii.Add("cardState");

            string action;
            if (holds.Count > 0)
            {
                action = PrivacyEraseAction.Retain;
            }
            else
            {
                action = PrivacyEraseAction.Delete;
            }

            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.GuestRegistration,
                Collection: "booking_guests",
                RecordId: id,
                Summary: $"Guest registration #{g.GuestNumber?.ToString() ?? "?"} for booking {g.BookingId ?? "?"} ({g.CardState ?? "unfiled"})",
                ReferenceDate: dep,
                PersonalFields: pii,
                HasLegalHold: holds.Count > 0,
                Holds: holds,
                ProposedEraseAction: action));
        }

        // 5. Folios
        foreach (var (id, f) in bundle.Folios)
        {
            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(f.Name)) pii.Add("name");
            var hasHeldDoc = bundle.Documents.Any(d => string.Equals(d.Model.FolioId, id, StringComparison.OrdinalIgnoreCase)
                && locations.Any(l => l.Collection == BillingService.DocumentCollection && l.RecordId == d.Id && l.HasLegalHold));
            if (hasHeldDoc && !string.IsNullOrWhiteSpace(f.PayerId))
                retainedPayerIds.Add(f.PayerId);

            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.Folio,
                Collection: BillingService.FolioCollection,
                RecordId: id,
                Summary: $"Folio {f.Name ?? id} (booking {f.BookingId ?? "?"})",
                ReferenceDate: DateOnly.FromDateTime(f.CreatedUtc),
                PersonalFields: pii,
                HasLegalHold: hasHeldDoc,
                Holds: hasHeldDoc ? [new PrivacyRetentionHold("core:folio-invoiced", "core", "Folio is linked to a legally retained financial document.", PrivacyEraseAction.Retain)] : [],
                ProposedEraseAction: hasHeldDoc ? PrivacyEraseAction.Retain : PrivacyEraseAction.Informational));
        }

        // 6. Payers
        foreach (var (id, p) in bundle.Payers)
        {
            var pii = CollectPayerFields(p);
            var isHeld = retainedPayerIds.Contains(id);
            string action;
            if (isHeld)
            {
                action = PrivacyEraseAction.Retain;
            }
            else if (pii.Count == 0)
            {
                action = PrivacyEraseAction.AlreadyErased;
            }
            else
            {
                var referencedByFolioOrDebtor = bundle.Folios.Any(f => string.Equals(f.Model.PayerId, id, StringComparison.OrdinalIgnoreCase))
                    || bundle.Debtors.Any(d => string.Equals(d.Model.PayerId, id, StringComparison.OrdinalIgnoreCase));
                action = referencedByFolioOrDebtor ? PrivacyEraseAction.Anonymize : PrivacyEraseAction.Delete;
            }

            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.Payer,
                Collection: BillingService.PayerCollection,
                RecordId: id,
                Summary: $"Billing payer {NonEmpty(p.Name) ?? id} ({p.Kind ?? "Guest"})",
                ReferenceDate: null,
                PersonalFields: pii,
                HasLegalHold: isHeld,
                Holds: isHeld ? [new PrivacyRetentionHold("core:payer-invoiced", "core", "Payer is linked to a legally retained financial document.", PrivacyEraseAction.Retain)] : [],
                ProposedEraseAction: action));
        }

        // 7. Debtors
        foreach (var (id, d) in bundle.Debtors)
        {
            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(AnonymousGuest.OtherwisePersonal(d.Name))) pii.Add("name");
            if (!string.IsNullOrWhiteSpace(d.DunningPauseReason)) pii.Add("dunningPauseReason");
            var isHeld = retainedDebtorIds.Contains(id);
            string action = isHeld ? PrivacyEraseAction.Retain
                : (pii.Count == 0 ? PrivacyEraseAction.AlreadyErased : PrivacyEraseAction.Anonymize);

            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.Debtor,
                Collection: BillingService.DebtorCollection,
                RecordId: id,
                Summary: $"Debtor {NonEmpty(d.Name) ?? id} ({d.Kind ?? "Company"})",
                ReferenceDate: DateOnly.FromDateTime(d.CreatedUtc),
                PersonalFields: pii,
                HasLegalHold: isHeld,
                Holds: isHeld ? [new PrivacyRetentionHold("core:debtor-invoiced", "core", "Debtor is linked to a legally retained invoice.", PrivacyEraseAction.Retain)] : [],
                ProposedEraseAction: action));
        }

        // 8. Payments (prepayments, debtor payments, money history)
        foreach (var (id, pp) in bundle.PrepaymentPayments)
        {
            var refDate = DateOnly.FromDateTime(pp.PostedUtc);
            var holds = EvaluateHolds(new PrivacyRetentionContext(PrivacyRecordCategory.Payment, id, refDate, Configuration: bundle.Configuration), asOf);
            var pii = !string.IsNullOrWhiteSpace(pp.Reference) ? new List<string> { "reference" } : [];
            var action = holds.Count > 0 ? PrivacyEraseAction.Retain : (pii.Count == 0 ? PrivacyEraseAction.AlreadyErased : PrivacyEraseAction.Anonymize);
            locations.Add(new PrivacyDataLocationDto(PrivacyRecordCategory.Payment, BillingService.PrepaymentPaymentCollection, id,
                $"Prepayment {pp.Amount:F2} ({pp.Method ?? "payment"})", refDate, pii, holds.Count > 0, holds, action));
        }

        foreach (var (id, dp) in bundle.DebtorPayments)
        {
            var refDate = DateOnly.FromDateTime(dp.PostedUtc);
            var holds = EvaluateHolds(new PrivacyRetentionContext(PrivacyRecordCategory.Payment, id, refDate, Configuration: bundle.Configuration), asOf);
            var pii = !string.IsNullOrWhiteSpace(dp.Reference) ? new List<string> { "reference" } : [];
            var action = holds.Count > 0 ? PrivacyEraseAction.Retain : (pii.Count == 0 ? PrivacyEraseAction.AlreadyErased : PrivacyEraseAction.Anonymize);
            locations.Add(new PrivacyDataLocationDto(PrivacyRecordCategory.Payment, BillingService.DebtorPaymentCollection, id,
                $"Debtor payment {dp.Amount:F2} ({dp.Method ?? "payment"})", refDate, pii, holds.Count > 0, holds, action));
        }

        foreach (var (id, mh) in bundle.MoneyHistory)
        {
            var holds = EvaluateHolds(new PrivacyRetentionContext(PrivacyRecordCategory.Payment, id, mh.Date, Configuration: bundle.Configuration), asOf);
            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(AnonymousGuest.OtherwisePersonal(mh.Person))) pii.Add("person");
            if (!string.IsNullOrWhiteSpace(mh.Description)) pii.Add("description");
            var action = holds.Count > 0 ? PrivacyEraseAction.Retain : (pii.Count == 0 ? PrivacyEraseAction.AlreadyErased : PrivacyEraseAction.Anonymize);
            locations.Add(new PrivacyDataLocationDto(PrivacyRecordCategory.Payment, "money_history", id,
                $"Cash/money entry {(mh.Amount ?? 0):F2} {mh.Currency ?? "EUR"}", mh.Date, pii, holds.Count > 0, holds, action));
        }

        // 9. Ledger references (summarized per booking/subject so we never alter immutable ledger)
        if (bundle.LedgerEntries.Count > 0)
        {
            var latestDate = DateOnly.FromDateTime(bundle.LedgerEntries.Max(l => l.Timestamp));
            var holds = EvaluateHolds(new PrivacyRetentionContext(PrivacyRecordCategory.Ledger, bundle.SubjectId, latestDate, IsImmutableLedger: true, Configuration: bundle.Configuration), asOf);
            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.Ledger,
                Collection: "ledger",
                RecordId: $"ledger:{bundle.LedgerEntries.Count}-entries",
                Summary: $"{bundle.LedgerEntries.Count} immutable accounting ledger entries",
                ReferenceDate: latestDate,
                PersonalFields: bundle.LedgerEntries.Any(l => !string.IsNullOrWhiteSpace(l.PayerName)) ? ["payerName"] : [],
                HasLegalHold: true,
                Holds: holds,
                ProposedEraseAction: PrivacyEraseAction.Retain));
        }

        // 10. Dunning documents
        foreach (var (id, dd) in bundle.DunningDocuments)
        {
            var refDate = DateOnly.FromDateTime(dd.CreatedUtc);
            var holds = EvaluateHolds(new PrivacyRetentionContext(PrivacyRecordCategory.Dunning, id, refDate, Configuration: bundle.Configuration), asOf);
            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(AnonymousGuest.OtherwisePersonal(dd.PayerName))) pii.Add("payerName");
            if (!string.IsNullOrWhiteSpace(dd.SentNote)) pii.Add("sentNote");
            var action = holds.Count > 0 ? PrivacyEraseAction.Retain : (pii.Count == 0 ? PrivacyEraseAction.AlreadyErased : PrivacyEraseAction.Anonymize);
            locations.Add(new PrivacyDataLocationDto(PrivacyRecordCategory.Dunning, BillingService.DunningDocumentCollection, id,
                $"Dunning {dd.ReferenceNumber ?? id} (level {dd.Level}, {dd.TotalDue:F2} {dd.Currency ?? "EUR"})", refDate, pii, holds.Count > 0, holds, action));
        }

        // 11. Channel commissions
        foreach (var (id, comm) in bundle.Commissions)
        {
            var refDate = DateOnly.FromDateTime(comm.UpdatedUtc);
            var holds = EvaluateHolds(new PrivacyRetentionContext(PrivacyRecordCategory.ChannelData, id, refDate, Configuration: bundle.Configuration), asOf);
            var pii = !string.IsNullOrWhiteSpace(comm.ExternalReference) ? new List<string> { "externalReference" } : [];
            var action = holds.Count > 0 ? PrivacyEraseAction.Retain : (pii.Count == 0 ? PrivacyEraseAction.AlreadyErased : PrivacyEraseAction.Anonymize);
            locations.Add(new PrivacyDataLocationDto(PrivacyRecordCategory.ChannelData, ChannelCommissionService.Collection, id,
                $"Channel commission ({comm.Channel ?? "OTA"}, {comm.CommissionAmount:F2})", refDate, pii, holds.Count > 0, holds, action));
        }

        // 12. Messages
        foreach (var (id, msg) in bundle.Messages)
        {
            DateOnly? refDate = msg.CreatedAt.HasValue ? DateOnly.FromDateTime(msg.CreatedAt.Value) : null;
            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(msg.Sender)) pii.Add("sender");
            if (!string.IsNullOrWhiteSpace(msg.Body)) pii.Add("body");
            locations.Add(new PrivacyDataLocationDto(PrivacyRecordCategory.Message, "messages", id,
                $"Message {id} ({msg.MessageType ?? "note"})", refDate, pii, false, [], PrivacyEraseAction.Delete));
        }

        // 13. Access principals
        foreach (var (id, ap) in bundle.Principals)
        {
            var isAdmin = ap.Roles.Any(r => string.Equals(r, DeskAccess.Administrator, StringComparison.OrdinalIgnoreCase));
            var pii = new List<string>();
            if (!string.IsNullOrWhiteSpace(ap.Username)) pii.Add("username");
            if (!string.IsNullOrWhiteSpace(ap.Email)) pii.Add("email");
            if (!string.IsNullOrWhiteSpace(ap.ClientId)) pii.Add("clientId");

            var holds = isAdmin
                ? new List<PrivacyRetentionHold> { new("core:admin-principal", "core", "Active administrator access principal cannot be erased automatically.", PrivacyEraseAction.Retain) }
                : new List<PrivacyRetentionHold>();

            var action = isAdmin ? PrivacyEraseAction.Retain : (pii.Count == 0 ? PrivacyEraseAction.AlreadyErased : PrivacyEraseAction.Anonymize);
            locations.Add(new PrivacyDataLocationDto(PrivacyRecordCategory.AccessPrincipal, AccessDirectory.Collection, id,
                $"Access principal {NonEmpty(ap.Username) ?? NonEmpty(ap.Email) ?? id} ({string.Join(", ", ap.Roles)})",
                DateOnly.FromDateTime(ap.FirstSeenAt.UtcDateTime), pii, isAdmin, holds, action));
        }

        // 14. Link replication informational entry
        if (bundle.LinkEnabled)
        {
            locations.Add(new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.LinkReplication,
                Collection: "link",
                RecordId: "link:replication",
                Summary: $"Desk Link replication ({bundle.LinkRole ?? "enabled"}) propagates rectifications and erasures to linked desks.",
                ReferenceDate: null,
                PersonalFields: [],
                HasLegalHold: false,
                Holds: [],
                ProposedEraseAction: PrivacyEraseAction.Informational));
        }

        // 15. Client profile itself (evaluated last so we know whether any retained record still references ClientId)
        if (bundle.Client is not null && !string.IsNullOrWhiteSpace(bundle.ClientId))
        {
            var pii = CollectClientPersonalFields(bundle.Client);
            var hasActiveStayHold = locations.Any(l => l.Category == PrivacyRecordCategory.Booking && l.HasLegalHold);

            var holds = new List<PrivacyRetentionHold>();
            string action;
            if (hasActiveStayHold)
            {
                holds.Add(new PrivacyRetentionHold("core:active-stay", "core", "Client has an active or upcoming stay.", PrivacyEraseAction.Retain));
                action = PrivacyEraseAction.Retain;
            }
            else if (bundle.Client.PrivacyErased && pii.Count == 0 && AnonymousGuest.IsMarker(bundle.Client.LastName))
            {
                action = PrivacyEraseAction.AlreadyErased;
            }
            else
            {
                // GDPR replaces every requested client with a stable anonymous identity.
                // Permanent removal belongs to the separate retention cleanup.
                action = PrivacyEraseAction.Anonymize;
            }

            locations.Insert(0, new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.ClientProfile,
                Collection: "clients",
                RecordId: bundle.ClientId,
                Summary: $"Client profile {FormatClientName(bundle.Client) ?? (bundle.Client.PrivacyErased ? MarkerFor(bundle) : bundle.ClientId)}",
                ReferenceDate: bundle.Client.CreatedAt.HasValue ? DateOnly.FromDateTime(bundle.Client.CreatedAt.Value) : null,
                PersonalFields: pii,
                HasLegalHold: holds.Count > 0,
                Holds: holds,
                ProposedEraseAction: action));
        }

        return locations;
    }

    private List<PrivacyRetentionHold> EvaluateHolds(PrivacyRetentionContext context, DateOnly asOf)
    {
        var holds = new List<PrivacyRetentionHold>();
        foreach (var provider in _retentionProviders)
        {
            var providerHolds = provider.Evaluate(context, asOf);
            if (providerHolds is { Count: > 0 })
                holds.AddRange(providerHolds);
        }
        return holds;
    }

    private async Task DeleteRecordAsync(string collection, string id)
    {
        await _store.DeleteAsync(collection, id);
    }

    private async Task<bool> AnonymizeRecordAsync(SubjectBundle bundle, string collection, string id, DateTime nowUtc)
    {
        switch (collection)
        {
            case "clients":
            {
                var c = await _store.GetAsync<ClientStorageModel>("clients", id);
                if (c is null) return false;
                if (c.PrivacyErased && CollectClientPersonalFields(c).Count == 0 && AnonymousGuest.IsMarker(c.LastName)) return false;
                ClearClientPii(c, nowUtc, id);
                await _store.PutAsync("clients", id, c);
                return true;
            }
            case "bookings":
            {
                var b = await _store.GetAsync<BookingStorageModel>("bookings", id);
                if (b is null) return false;
                if (b.Notes is null && b.ExternalReference is null && b.ChannelRoomReference is null && b.PrepaidReference is null)
                    return false;
                b.Notes = null;
                b.ExternalReference = null;
                b.ChannelRoomReference = null;
                b.PrepaidReference = null;
                await _store.PutAsync("bookings", id, b);
                return true;
            }
            case "cancelled_bookings":
            {
                var cb = await _store.GetAsync<CancelledBookingStorageModel>("cancelled_bookings", id);
                if (cb is null || cb.Notes is null) return false;
                cb.Notes = null;
                await _store.PutAsync("cancelled_bookings", id, cb);
                return true;
            }
            case BillingService.DocumentCollection:
            {
                // Non-legal working copy only; billing_issued is never modified.
                var doc = await _store.GetAsync<BillingDocumentStorage>(BillingService.DocumentCollection, id);
                if (doc is null) return false;
                var marker = MarkerFor(bundle);
                var changed = ClearPartySnapshot(doc.Payer, marker) | ClearPartySnapshot(doc.InvoiceRecipient, marker);
                if (!changed) return false;
                await _store.PutAsync(BillingService.DocumentCollection, id, doc);
                return true;
            }
            case BillingService.PayerCollection:
            {
                var p = await _store.GetAsync<BillingPayerStorage>(BillingService.PayerCollection, id);
                if (p is null || CollectPayerFields(p).Count == 0) return false;
                p.Name = MarkerFor(bundle); p.Street = null; p.StreetNumber = null; p.PostalCode = null;
                p.City = null; p.Region = null; p.Country = null; p.VatNumber = null;
                p.TaxId = null; p.CodiceFiscale = null; p.SdiCode = null; p.Pec = null; p.Nif = null;
                await _store.PutAsync(BillingService.PayerCollection, id, p);
                return true;
            }
            case BillingService.DebtorCollection:
            {
                var d = await _store.GetAsync<BillingDebtorStorage>(BillingService.DebtorCollection, id);
                if (d is null || (AnonymousGuest.OtherwisePersonal(d.Name) is null && d.DunningPauseReason is null)) return false;
                d.Name = MarkerFor(bundle);
                d.DunningPauseReason = null;
                await _store.PutAsync(BillingService.DebtorCollection, id, d);
                return true;
            }
            case BillingService.PrepaymentPaymentCollection:
            {
                var pp = await _store.GetAsync<BillingPrepaymentPaymentStorage>(BillingService.PrepaymentPaymentCollection, id);
                if (pp is null || pp.Reference is null) return false;
                pp.Reference = null;
                await _store.PutAsync(BillingService.PrepaymentPaymentCollection, id, pp);
                return true;
            }
            case BillingService.DebtorPaymentCollection:
            {
                var dp = await _store.GetAsync<BillingDebtorPaymentStorage>(BillingService.DebtorPaymentCollection, id);
                if (dp is null || dp.Reference is null) return false;
                dp.Reference = null;
                await _store.PutAsync(BillingService.DebtorPaymentCollection, id, dp);
                return true;
            }
            case "money_history":
            {
                var mh = await _store.GetAsync<MoneyHistoryStorageModel>("money_history", id);
                if (mh is null || (AnonymousGuest.OtherwisePersonal(mh.Person) is null && mh.Description is null)) return false;
                mh.Person = mh.Person is null ? null : MarkerFor(bundle);
                mh.Description = null;
                await _store.PutAsync("money_history", id, mh);
                return true;
            }
            case BillingService.DunningDocumentCollection:
            {
                var dd = await _store.GetAsync<BillingDunningDocumentStorage>(BillingService.DunningDocumentCollection, id);
                if (dd is null || (AnonymousGuest.OtherwisePersonal(dd.PayerName) is null && dd.SentNote is null)) return false;
                dd.PayerName = MarkerFor(bundle);
                dd.SentNote = null;
                await _store.PutAsync(BillingService.DunningDocumentCollection, id, dd);
                return true;
            }
            case ChannelCommissionService.Collection:
            {
                var c = await _store.GetAsync<ChannelCommissionStorage>(ChannelCommissionService.Collection, id);
                if (c is null || c.ExternalReference is null) return false;
                c.ExternalReference = null;
                await _store.PutAsync(ChannelCommissionService.Collection, id, c);
                return true;
            }
            case AccessDirectory.Collection:
            {
                var ap = await _store.GetAsync<AccessPrincipal>(AccessDirectory.Collection, id);
                if (ap is null || (ap.Username is null && ap.Email is null && ap.ClientId is null)) return false;
                ap.Username = null;
                ap.Email = null;
                ap.ClientId = null;
                await _store.PutAsync(AccessDirectory.Collection, id, ap);
                return true;
            }
            default:
                return false;
        }
    }

    private async Task<T> RunStagedUnitAsync<T>(string propertyId, Func<Task<T>> action)
    {
        if (_ahead is null || BillingUnit.Current is not null || _store is not BillingStagingStore staging || _ledger is not BillingStagingLedger ledger)
            return await action();

        var unit = _ahead.BeginUnit(propertyId);
        try
        {
            var result = await action();
            await _ahead.CommitUnitAsync(unit, staging, ledger);
            return result;
        }
        catch
        {
            await _ahead.RollbackUnitAsync(unit);
            throw;
        }
    }

    // ---------- Helpers ----------

    private object BuildExportPayload(SubjectBundle bundle, List<PrivacyDataLocationDto> locations, DateOnly asOf)
    {
        return new
        {
            metadata = new
            {
                format = "hoteldruid-gdpr-export-v1",
                exportedUtc = _clock.UtcNow,
                asOfDate = asOf,
                subjectId = bundle.SubjectId,
                subjectKind = bundle.SubjectKind,
                clientId = bundle.ClientId,
                displayName = bundle.DisplayName
            },
            client = bundle.Client is null ? null : ToClientFields(bundle.Client),
            bookings = bundle.Bookings.Select(b => new
            {
                id = b.Id,
                b.Model.Year,
                b.Model.ClientId,
                b.Model.BookerId,
                b.Model.RoomId,
                b.Model.ArrivalDate,
                b.Model.DepartureDate,
                b.Model.ActualArrivalDate,
                b.Model.ActualDepartureDate,
                b.Model.Status,
                b.Model.Source,
                b.Model.ExternalReference,
                b.Model.Notes
            }),
            cancelledBookings = bundle.CancelledBookings.Select(cb => new
            {
                id = cb.Id,
                cb.Model.Year,
                cb.Model.BookingId,
                cb.Model.RoomId,
                cb.Model.ArrivalDate,
                cb.Model.DepartureDate,
                cb.Model.CancelledAt,
                cb.Model.Notes
            }),
            guestRegistrations = bundle.BookingGuests.Select(g => new
            {
                id = g.Id,
                g.Model.Year,
                g.Model.BookingId,
                g.Model.GuestNumber,
                g.Model.CoveredByLead,
                g.Model.CardState
            }),
            folios = bundle.Folios.Select(f => new
            {
                id = f.Id,
                f.Model.Year,
                f.Model.BookingId,
                f.Model.PayerId,
                f.Model.PayerKind,
                f.Model.Name,
                f.Model.CreatedUtc
            }),
            billingDocuments = bundle.Documents.Select(d => new
            {
                id = d.Id,
                d.Model.Type,
                d.Model.State,
                d.Model.Number,
                d.Model.BookingId,
                d.Model.Year,
                d.Model.Currency,
                d.Model.NetTotal,
                d.Model.TaxTotal,
                d.Model.CityTaxTotal,
                d.Model.GrossTotal,
                d.Model.IssuedUtc,
                payer = d.Model.Payer,
                invoiceRecipient = d.Model.InvoiceRecipient
            }),
            payers = bundle.Payers.Select(p => new { id = p.Id, p.Model.Kind, p.Model.Name, p.Model.Street, p.Model.StreetNumber, p.Model.PostalCode, p.Model.City, p.Model.Region, p.Model.Country, p.Model.VatNumber, p.Model.TaxId, p.Model.CodiceFiscale, p.Model.SdiCode, p.Model.Pec, p.Model.Nif }),
            debtors = bundle.Debtors.Select(d => new { id = d.Id, d.Model.Kind, d.Model.Name, d.Model.PaymentTermsDays, d.Model.Currency }),
            payments = new
            {
                prepayments = bundle.PrepaymentPayments.Select(p => new { id = p.Id, p.Model.BookingId, p.Model.DocumentId, p.Model.Amount, p.Model.Method, p.Model.Reference, p.Model.PostedUtc }),
                debtorPayments = bundle.DebtorPayments.Select(p => new { id = p.Id, p.Model.DebtorId, p.Model.Amount, p.Model.Method, p.Model.Reference, p.Model.PostedUtc }),
                moneyHistory = bundle.MoneyHistory.Select(m => new { id = m.Id, m.Model.Date, m.Model.Amount, m.Model.Currency, m.Model.PaymentMethod, m.Model.Person, m.Model.Description })
            },
            ledgerReferences = bundle.LedgerEntries.Select(l => new { l.Id, l.Timestamp, l.BookingId, l.EntryType, l.AccountCode, l.Debit, l.Credit, l.PayerName, l.Reference }),
            dunningDocuments = bundle.DunningDocuments.Select(d => new { id = d.Id, d.Model.ReferenceNumber, d.Model.InvoiceNumber, d.Model.Level, d.Model.LevelName, d.Model.OpenAmount, d.Model.TotalDue, d.Model.Currency, d.Model.CreatedUtc, d.Model.SentUtc, d.Model.SentChannel }),
            channelData = bundle.Commissions.Select(c => new { id = c.Id, c.Model.Channel, c.Model.ExternalReference, c.Model.CommissionAmount, c.Model.Status }),
            messages = bundle.Messages.Select(m => new { id = m.Id, m.Model.MessageType, m.Model.Sender, m.Model.CreatedAt, m.Model.Body }),
            accessPrincipals = bundle.Principals.Select(p => new { id = p.Id, p.Model.Kind, p.Model.Username, p.Model.Email, p.Model.ClientId, p.Model.Roles }),
            retentionHolds = locations.Where(l => l.Holds.Count > 0).Select(l => new { l.Category, l.Collection, l.RecordId, l.ProposedEraseAction, l.Holds }),
            linkReplicationNotes = bundle.LinkNotes
        };
    }

    private async Task<string> RecordCompletedActionAsync(string type, string subjectId, string? subjectSummary, string? handledBy, string actionSummary)
    {
        var asOf = TodayUtc();
        var id = "pr_" + Guid.NewGuid().ToString("N")[..12];
        var stored = new PrivacyRequestStorage
        {
            Type = type,
            SubjectId = subjectId,
            SubjectSummary = subjectSummary,
            RequestedDate = asOf,
            DueDate = asOf.AddMonths(1),
            Status = PrivacyRequestStatus.Completed,
            HandledBy = NormalizeNullable(handledBy),
            CreatedUtc = _clock.UtcNow,
            CompletedUtc = _clock.UtcNow,
            ActionSummary = actionSummary
        };
        await _store.PutAsync(RequestCollection, id, stored);
        return id;
    }

    private async Task<string> CompleteOrCreateRequestAsync(string? existingRequestId, string type, string subjectId, string? subjectSummary, string? handledBy, string actionSummary)
    {
        if (!string.IsNullOrWhiteSpace(existingRequestId))
        {
            var existing = await _store.GetAsync<PrivacyRequestStorage>(RequestCollection, existingRequestId.Trim());
            if (existing is not null)
            {
                existing.Status = PrivacyRequestStatus.Completed;
                existing.CompletedUtc = _clock.UtcNow;
                existing.HandledBy = NormalizeNullable(handledBy) ?? existing.HandledBy;
                existing.ActionSummary = actionSummary;
                await _store.PutAsync(RequestCollection, existingRequestId.Trim(), existing);
                return existingRequestId.Trim();
            }
        }
        return await RecordCompletedActionAsync(type, subjectId, subjectSummary, handledBy, actionSummary);
    }

    private PrivacyRequestLogDto ToRequestDto(string id, PrivacyRequestStorage s, DateOnly asOf)
    {
        var dueDate = s.DueDate == default ? s.RequestedDate.AddMonths(1) : s.DueDate;
        var isOpen = string.Equals(s.Status, PrivacyRequestStatus.Open, StringComparison.OrdinalIgnoreCase);
        var isOverdue = isOpen && asOf > dueDate;
        var daysUntilDue = dueDate.DayNumber - asOf.DayNumber;
        return new PrivacyRequestLogDto(
            Id: id,
            Type: s.Type,
            SubjectId: s.SubjectId,
            SubjectSummary: s.SubjectSummary,
            RequestedDate: s.RequestedDate,
            DueDate: dueDate,
            Status: s.Status,
            IsOverdue: isOverdue,
            DaysUntilDue: daysUntilDue,
            HandledBy: s.HandledBy,
            CreatedUtc: s.CreatedUtc,
            CompletedUtc: s.CompletedUtc,
            ActionSummary: s.ActionSummary,
            Notes: s.Notes);
    }

    private async Task<Dictionary<string, T>> ReadCollectionAsync<T>(string collection) where T : class
    {
        var result = new Dictionary<string, T>(StringComparer.OrdinalIgnoreCase);
        var index = await _store.GetIndexAsync(collection);
        foreach (var id in index.Values.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var item = await _store.GetAsync<T>(collection, id);
            if (item is not null)
                result[id] = item;
        }
        return result;
    }

    private DateOnly TodayUtc() => DateOnly.FromDateTime(_clock.UtcNow);

    private void InvalidateCaches()
    {
        if (_queryCache is not null)
        {
            foreach (var tag in new[] { "clients", "bookings", "cancelled_bookings", "booking_guests", "money_history", "messages",
                BillingService.PayerCollection, BillingService.DocumentCollection, BillingService.DebtorCollection, BillingService.DunningDocumentCollection })
            {
                _queryCache.InvalidateTag(tag);
            }
        }
        _listCache?.Clear();
    }

    private static bool ClientMatchesQuery(string id, ClientStorageModel c, string q)
    {
        if (MatchesToken(id, q)
            || (c.PrivacyErased && AnonymousGuest.MatchesLocalizedSearch(c.LastName, q))
            || MatchesToken(c.FirstName, q)
            || MatchesToken(c.LastName, q)
            || MatchesToken(c.Nickname, q)
            || MatchesToken(FormatClientName(c), q)
            || MatchesToken($"{c.LastName} {c.FirstName}", q)
            || MatchesToken(c.DocumentNumber, q)
            || MatchesToken(c.TaxCode, q)
            || MatchesToken(c.VatNumber, q))
            return true;

        return CollectEmails(c).Any(e => MatchesToken(e, q))
            || CollectPhones(c).Any(p => MatchesToken(p, q));
    }

    private static bool PayerMatchesQuery(string id, BillingPayerStorage p, string q)
        => MatchesToken(id, q)
           || MatchesToken(p.Name, q)
           || MatchesToken(p.VatNumber, q)
           || MatchesToken(p.TaxId, q)
           || MatchesToken(p.CodiceFiscale, q)
           || MatchesToken(p.Pec, q)
           || MatchesToken(p.Nif, q);

    private static bool MatchesToken(string? value, string q)
        => !string.IsNullOrWhiteSpace(value) && value.Contains(q, StringComparison.OrdinalIgnoreCase);

    private static string? FormatClientName(ClientStorageModel c)
    {
        var parts = new[] { c.FirstName, c.LastName }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).ToList();
        return parts.Count == 0 ? null : string.Join(" ", parts);
    }

    private static List<string> CollectEmails(ClientStorageModel c)
    {
        var list = new List<string>();
        if (c.Emails is not null) list.AddRange(c.Emails);
        list.AddRange([c.Email ?? "", c.Email2 ?? "", c.Email3 ?? ""]);
        return NormalizeContactList(list);
    }

    private static List<string> CollectPhones(ClientStorageModel c)
    {
        var list = new List<string>();
        if (c.Phones is not null) list.AddRange(c.Phones);
        list.AddRange([c.Phone ?? "", c.Phone2 ?? "", c.Phone3 ?? ""]);
        return NormalizeContactList(list);
    }

    private static List<string> NormalizeContactList(IEnumerable<string>? items)
    {
        if (items is null) return [];
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var result = new List<string>();
        foreach (var raw in items)
        {
            var trimmed = (raw ?? "").Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
                result.Add(trimmed);
        }
        return result;
    }

    private static PrivacyClientFieldsDto ToClientFields(ClientStorageModel c)
        => new(
            LastName: NonEmpty(c.LastName),
            FirstName: NonEmpty(c.FirstName),
            Nickname: NonEmpty(c.Nickname),
            Gender: NonEmpty(c.Gender),
            Title: NonEmpty(c.Title),
            Language: NonEmpty(c.Language),
            DateOfBirth: c.DateOfBirth,
            BirthCity: NonEmpty(c.BirthCity),
            BirthRegion: NonEmpty(c.BirthRegion),
            BirthNation: NonEmpty(c.BirthNation),
            DocumentNumber: NonEmpty(c.DocumentNumber),
            DocumentExpiry: c.DocumentExpiry,
            DocumentType: NonEmpty(c.DocumentType),
            DocumentCity: NonEmpty(c.DocumentCity),
            DocumentRegion: NonEmpty(c.DocumentRegion),
            DocumentNation: NonEmpty(c.DocumentNation),
            Nationality: NonEmpty(c.Nationality),
            SecondNationality: NonEmpty(c.SecondNationality),
            Nation: NonEmpty(c.Nation),
            Region: NonEmpty(c.Region),
            City: NonEmpty(c.City),
            Street: NonEmpty(c.Street),
            StreetNumber: NonEmpty(c.StreetNumber),
            PostalCode: NonEmpty(c.PostalCode),
            Phones: CollectPhones(c),
            Emails: CollectEmails(c),
            TaxCode: NonEmpty(c.TaxCode),
            VatNumber: NonEmpty(c.VatNumber),
            Notes: NonEmpty(c.Notes),
            ComplianceFields: c.ComplianceFields is { Count: > 0 } ? new Dictionary<string, string>(c.ComplianceFields, StringComparer.OrdinalIgnoreCase) : null);

    private static List<string> CollectClientPersonalFields(ClientStorageModel c)
    {
        var fields = new List<string>();
        void Add(string name, string? val) { if (!string.IsNullOrWhiteSpace(val)) fields.Add(name); }
        Add("firstName", c.FirstName);
        Add("lastName", c.PrivacyErased ? AnonymousGuest.OtherwisePersonal(c.LastName) : c.LastName);
        Add("nickname", c.Nickname);
        Add("gender", c.Gender); Add("title", c.Title);
        if (c.DateOfBirth.HasValue) fields.Add("dateOfBirth");
        Add("birthCity", c.BirthCity); Add("birthRegion", c.BirthRegion); Add("birthNation", c.BirthNation);
        Add("documentNumber", c.DocumentNumber); if (c.DocumentExpiry.HasValue) fields.Add("documentExpiry");
        Add("documentType", c.DocumentType); Add("documentCity", c.DocumentCity); Add("documentRegion", c.DocumentRegion); Add("documentNation", c.DocumentNation);
        Add("nationality", c.Nationality); Add("secondNationality", c.SecondNationality);
        Add("street", c.Street); Add("streetNumber", c.StreetNumber); Add("postalCode", c.PostalCode);
        Add("city", c.City); Add("region", c.Region); Add("nation", c.Nation);
        if (CollectPhones(c).Count > 0) fields.Add("phones");
        if (CollectEmails(c).Count > 0) fields.Add("emails");
        Add("taxCode", c.TaxCode); Add("vatNumber", c.VatNumber); Add("notes", c.Notes);
        if (c.ComplianceFields is { Count: > 0 })
            foreach (var kv in c.ComplianceFields)
                if (!string.IsNullOrWhiteSpace(kv.Value))
                    fields.Add("compliance:" + kv.Key);
        return fields;
    }

    private static string MarkerFor(SubjectBundle bundle)
        => AnonymousGuest.Format(bundle.Client?.AnonymousReference ?? AnonymousGuest.Reference(bundle.ClientId ?? bundle.SubjectId));

    private static void ClearClientPii(ClientStorageModel c, DateTime nowUtc, string id)
    {
        c.AnonymousReference ??= AnonymousGuest.Reference(id);
        c.LastName = AnonymousGuest.Format(c.AnonymousReference); c.FirstName = null; c.Nickname = null; c.Gender = null; c.Title = null;
        c.DateOfBirth = null; c.BirthCity = null; c.BirthRegion = null; c.BirthNation = null;
        c.DocumentNumber = null; c.DocumentExpiry = null; c.DocumentType = null;
        c.DocumentCity = null; c.DocumentRegion = null; c.DocumentNation = null;
        c.Nationality = null; c.SecondNationality = null;
        c.Nation = null; c.Region = null; c.City = null; c.Street = null; c.StreetNumber = null; c.PostalCode = null;
        c.Phones = null; c.Emails = null;
        c.Phone = null; c.Phone2 = null; c.Phone3 = null;
        c.Email = null; c.Email2 = null; c.Email3 = null;
        c.TaxCode = null; c.VatNumber = null; c.Notes = null;
        c.CompanionIds = null; c.DocumentsSent = null;
        c.ComplianceFields = null;
        c.PrivacyErased = true;
        c.PrivacyErasedUtc = nowUtc;
    }

    private static List<string> CollectPayerFields(BillingPayerStorage p)
    {
        var fields = new List<string>();
        void Add(string name, string? val) { if (!string.IsNullOrWhiteSpace(val)) fields.Add(name); }
        Add("name", AnonymousGuest.OtherwisePersonal(p.Name)); Add("street", p.Street); Add("streetNumber", p.StreetNumber);
        Add("postalCode", p.PostalCode); Add("city", p.City); Add("region", p.Region); Add("country", p.Country);
        Add("vatNumber", p.VatNumber); Add("taxId", p.TaxId); Add("codiceFiscale", p.CodiceFiscale);
        Add("sdiCode", p.SdiCode); Add("pec", p.Pec); Add("nif", p.Nif);
        return fields;
    }

    private static List<string> CollectPartySnapshotFields(BillingPartySnapshotStorage? p, string prefix)
    {
        if (p is null) return [];
        var fields = new List<string>();
        void Add(string name, string? val) { if (!string.IsNullOrWhiteSpace(val)) fields.Add(prefix + name); }
        Add("name", AnonymousGuest.OtherwisePersonal(p.Name)); Add("street", p.Street); Add("streetNumber", p.StreetNumber);
        Add("postalCode", p.PostalCode); Add("city", p.City); Add("region", p.Region); Add("country", p.Country);
        Add("vatNumber", p.VatNumber); Add("taxId", p.TaxId); Add("codiceFiscale", p.CodiceFiscale);
        Add("sdiCode", p.SdiCode); Add("pec", p.Pec); Add("nif", p.Nif); Add("email", p.Email);
        return fields;
    }

    private static bool ClearPartySnapshot(BillingPartySnapshotStorage? p, string marker)
    {
        if (p is null) return false;
        if (CollectPartySnapshotFields(p, "").Count == 0) return false;
        p.Name = marker; p.Street = null; p.StreetNumber = null; p.PostalCode = null;
        p.City = null; p.Region = null; p.Country = null; p.VatNumber = null;
        p.TaxId = null; p.CodiceFiscale = null; p.SdiCode = null; p.Pec = null; p.Nif = null; p.Email = null;
        return true;
    }

    private static void TrackChange(List<string> changed, string field, string? before, string? after, Action<string?> apply)
    {
        if (!string.Equals(before ?? "", after ?? "", StringComparison.Ordinal))
        {
            changed.Add(field);
            apply(after);
        }
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
    private static string? NormalizeNullable(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string SanitizeFileName(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' ? ch : '_');
        return sb.ToString();
    }

    private static void AddCsvEntry(ZipArchive archive, string fileName, string[] headers, IEnumerable<string[]> rows)
    {
        var entry = archive.CreateEntry(fileName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.WriteLine(string.Join(",", headers.Select(EscapeCsv)));
        foreach (var row in rows)
            writer.WriteLine(string.Join(",", row.Select(EscapeCsv)));
    }

    private static string EscapeCsv(string? value)
    {
        var s = value ?? "";
        if (s.IndexOfAny([',', '"', '\r', '\n']) < 0)
            return s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
}
