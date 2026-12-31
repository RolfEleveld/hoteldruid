using System.Net.Http.Json;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Client.Services;

public interface IBookingFinanceApiService
{
    Task<BookingFinanceSummaryDto?> GetSummaryAsync(int year, string bookingId);
    Task<List<BookingTransactionDto>> ListTransactionsAsync(int year, string bookingId);
    Task<BookingTransactionDto?> AppendTransactionAsync(int year, string bookingId, BookingTransactionWriteDto request);
    Task<List<LedgerLineDto>> ListLedgerLinesAsync(DateOnly from, DateOnly to, string? bookingId = null, bool unassigned = false);
    Task<List<ChartAccountDto>> ListChartOfAccountsAsync();
    string GetDocumentUrl(int year, string bookingId, string documentType, string format = "print");
    Task<bool> TryOpenDocumentAsync(int year, string bookingId, string documentType);
    Task<bool> QueueDocumentAsync(int year, string bookingId, string documentType);
    Task<List<BillingDocumentDto>> ListBillingDocumentsAsync(int year, string bookingId);
    Task<BillingDocumentDto?> CreateBillingDraftAsync(int year, string bookingId);
    Task<BillingDocumentDto?> IssueBillingDocumentAsync(string documentId, string? createdBy = null);
    Task<BookingPartiesDto?> GetBookingPartiesAsync(int year, string bookingId);
    Task<BookingPartiesDto?> SaveBookingPartiesAsync(int year, string bookingId, BookingPartiesDto parties);
    Task<List<BillingPayerDto>> ListBillingPayersAsync();
    Task<GroupFolioDto?> GetGroupFolioAsync(BookingDto booking);
    Task<BillingDocumentDto?> CreateGroupInvoiceAsync(BookingDto booking);
    Task<BillingDocumentDto?> CreateCreditNoteAsync(string invoiceId);
    Task<List<BillingFolioDto>> ListBookingFoliosAsync(int year, string bookingId);
    Task<BillingFolioDto?> CreateFolioAsync(BillingFolioWriteDto request);
    Task<BillingFolioDto?> MoveFolioChargeAsync(string folioId, BillingChargeMoveRequest request);
    Task<BillingDocumentDto?> CreateBillingDraftAsync(int year, string bookingId, string? folioId);
    Task<List<BillingDebtorDto>> ListDebtorsAsync();
    Task<BillingDebtorDto?> GetDebtorAsync(string id);
    Task<List<BillingOpenItemDto>> ListDebtorOpenItemsAsync(string id);
    Task<BillingDebtorPaymentDto?> RecordDebtorPaymentAsync(string debtorId, BillingDebtorPaymentRequest request);
    Task<BillingDebtorPaymentDto?> AllocateDebtorPaymentAsync(string paymentId, BillingAllocateRequest request);
    string GetDebtorStatementUrl(string debtorId, string? language = null);
    Task<List<BillingDunningPreviewItemDto>> PreviewDunningAsync();
    Task<BillingDunningRunResultDto?> RunDunningAsync();
    Task<List<BillingDunningDocumentDto>> ListDunningDocumentsAsync();
    Task<BillingDebtorDto?> PauseDebtorDunningAsync(string debtorId, BillingDunningPauseRequest request);
    Task<BillingOpenItemDto?> PauseOpenItemDunningAsync(string invoiceId, BillingDunningPauseRequest request);
    string GetDunningDocumentRenderUrl(string documentId, string? language = null);
}

public class BookingFinanceApiService : IBookingFinanceApiService
{
    private readonly HttpClient _httpClient;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public BookingFinanceApiService(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    public async Task<BookingFinanceSummaryDto?> GetSummaryAsync(int year, string bookingId)
    {
        var response = await _httpClient.GetAsync($"/api/bookings/{year}/{Uri.EscapeDataString(bookingId)}/finance");
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BookingFinanceSummaryDto>(JsonOptions);
    }

    public async Task<List<BookingTransactionDto>> ListTransactionsAsync(int year, string bookingId)
    {
        var response = await _httpClient.GetAsync($"/api/bookings/{year}/{Uri.EscapeDataString(bookingId)}/transactions");
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadFromJsonAsync<List<BookingTransactionDto>>(JsonOptions) ?? [];
    }

    public async Task<BookingTransactionDto?> AppendTransactionAsync(int year, string bookingId, BookingTransactionWriteDto request)
    {
        var response = await _httpClient.PostAsJsonAsync($"/api/bookings/{year}/{Uri.EscapeDataString(bookingId)}/transactions", request, JsonOptions);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<BookingTransactionDto>(JsonOptions);
    }

    public async Task<List<LedgerLineDto>> ListLedgerLinesAsync(DateOnly from, DateOnly to, string? bookingId = null, bool unassigned = false)
    {
        var query = $"/api/ledger/lines?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}";
        if (!string.IsNullOrWhiteSpace(bookingId))
            query += $"&bookingId={Uri.EscapeDataString(bookingId)}";
        if (unassigned)
            query += "&unassigned=true";
        var response = await _httpClient.GetAsync(query);
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadFromJsonAsync<List<LedgerLineDto>>(JsonOptions) ?? [];
    }

    public async Task<List<ChartAccountDto>> ListChartOfAccountsAsync()
    {
        var response = await _httpClient.GetAsync("/api/ledger/accounts");
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadFromJsonAsync<List<ChartAccountDto>>(JsonOptions) ?? [];
    }

    public string GetDocumentUrl(int year, string bookingId, string documentType, string format = "print")
    {
        var type = Uri.EscapeDataString(documentType);
        var id = Uri.EscapeDataString(bookingId);
        var requestedFormat = Uri.EscapeDataString(format);
        return $"/api/documents/render/{type}/1?bookingId={id}&year={year}&format={requestedFormat}";
    }

    public async Task<bool> TryOpenDocumentAsync(int year, string bookingId, string documentType)
    {
        try
        {
            var type = Uri.EscapeDataString(documentType);
            var id = Uri.EscapeDataString(bookingId);
            var response = await _httpClient.PostAsync($"/api/documents/open/{type}/1?bookingId={id}&year={year}", null);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> QueueDocumentAsync(int year, string bookingId, string documentType)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync("/api/dispatch/from-document", new
            {
                bookingId,
                year,
                documentType,
                templateNumber = 1
            });
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<BillingDocumentDto>> ListBillingDocumentsAsync(int year, string bookingId)
    {
        var response = await _httpClient.GetAsync($"/api/billing/documents?bookingId={Uri.EscapeDataString(bookingId)}&year={year}");
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadFromJsonAsync<List<BillingDocumentDto>>(JsonOptions) ?? [];
    }

    public Task<BillingDocumentDto?> CreateBillingDraftAsync(int year, string bookingId)
        => CreateBillingDraftAsync(year, bookingId, null);

    public async Task<BillingDocumentDto?> CreateBillingDraftAsync(int year, string bookingId, string? folioId)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/billing/documents/draft", new BillingDraftRequest(bookingId, year, Type: BillingDocumentType.Invoice, FolioId: folioId), JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDocumentDto>(JsonOptions);
    }

    public async Task<BillingDocumentDto?> IssueBillingDocumentAsync(string documentId, string? createdBy = null)
    {
        var response = await _httpClient.PostAsJsonAsync($"/api/billing/documents/{Uri.EscapeDataString(documentId)}/issue", new BillingIssueRequest(documentId, createdBy), JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDocumentDto>(JsonOptions);
    }

    public async Task<BookingPartiesDto?> GetBookingPartiesAsync(int year, string bookingId)
    {
        var response = await _httpClient.GetAsync($"/api/billing/bookings/{year}/{Uri.EscapeDataString(bookingId)}/parties");
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BookingPartiesDto>(JsonOptions);
    }

    public async Task<BookingPartiesDto?> SaveBookingPartiesAsync(int year, string bookingId, BookingPartiesDto parties)
    {
        var response = await _httpClient.PutAsJsonAsync($"/api/billing/bookings/{year}/{Uri.EscapeDataString(bookingId)}/parties", parties, JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BookingPartiesDto>(JsonOptions);
    }

    public async Task<List<BillingPayerDto>> ListBillingPayersAsync()
    {
        var response = await _httpClient.GetAsync("/api/billing/payers");
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadFromJsonAsync<List<BillingPayerDto>>(JsonOptions) ?? [];
    }

    public async Task<GroupFolioDto?> GetGroupFolioAsync(BookingDto booking)
    {
        var key = GroupKey(booking);
        if (key is null) return null;
        var response = await _httpClient.GetAsync("/api/billing/groups/" + Uri.EscapeDataString(key));
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<GroupFolioDto>(JsonOptions);
    }

    public async Task<BillingDocumentDto?> CreateGroupInvoiceAsync(BookingDto booking)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/billing/groups/invoice", new GroupInvoiceRequest(
            GroupCode: booking.GroupCode,
            Channel: booking.Source,
            ExternalReference: booking.ExternalReference,
            Year: booking.Year), JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDocumentDto>(JsonOptions);
    }

    public async Task<BillingDocumentDto?> CreateCreditNoteAsync(string invoiceId)
    {
        var response = await _httpClient.PostAsJsonAsync($"/api/billing/documents/{Uri.EscapeDataString(invoiceId)}/credit", new BillingCreditRequest(Full: true), JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDocumentDto>(JsonOptions);
    }

    public async Task<List<BillingFolioDto>> ListBookingFoliosAsync(int year, string bookingId)
    {
        var response = await _httpClient.GetAsync($"/api/billing/bookings/{year}/{Uri.EscapeDataString(bookingId)}/folios");
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadFromJsonAsync<List<BillingFolioDto>>(JsonOptions) ?? [];
    }

    public async Task<BillingFolioDto?> CreateFolioAsync(BillingFolioWriteDto request)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/billing/folios", request, JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingFolioDto>(JsonOptions);
    }

    public async Task<BillingFolioDto?> MoveFolioChargeAsync(string folioId, BillingChargeMoveRequest request)
    {
        var response = await _httpClient.PostAsJsonAsync($"/api/billing/folios/{Uri.EscapeDataString(folioId)}/move", request, JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingFolioDto>(JsonOptions);
    }

    public async Task<List<BillingDebtorDto>> ListDebtorsAsync()
    {
        var response = await _httpClient.GetAsync("/api/billing/debtors");
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadFromJsonAsync<List<BillingDebtorDto>>(JsonOptions) ?? [];
    }

    public async Task<BillingDebtorDto?> GetDebtorAsync(string id)
    {
        var response = await _httpClient.GetAsync("/api/billing/debtors/" + Uri.EscapeDataString(id));
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDebtorDto>(JsonOptions);
    }

    public async Task<List<BillingOpenItemDto>> ListDebtorOpenItemsAsync(string id)
    {
        var response = await _httpClient.GetAsync("/api/billing/debtors/" + Uri.EscapeDataString(id) + "/open-items");
        if (!response.IsSuccessStatusCode) return [];
        return await response.Content.ReadFromJsonAsync<List<BillingOpenItemDto>>(JsonOptions) ?? [];
    }

    public async Task<BillingDebtorPaymentDto?> RecordDebtorPaymentAsync(string debtorId, BillingDebtorPaymentRequest request)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/billing/debtors/" + Uri.EscapeDataString(debtorId) + "/payments", request, JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDebtorPaymentDto>(JsonOptions);
    }

    public async Task<BillingDebtorPaymentDto?> AllocateDebtorPaymentAsync(string paymentId, BillingAllocateRequest request)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/billing/debtors/payments/" + Uri.EscapeDataString(paymentId) + "/allocate", request, JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDebtorPaymentDto>(JsonOptions);
    }

    public string GetDebtorStatementUrl(string debtorId, string? language = null)
    {
        var url = "/api/billing/debtors/" + Uri.EscapeDataString(debtorId) + "/statement";
        if (!string.IsNullOrWhiteSpace(language))
            url += "?language=" + Uri.EscapeDataString(language);
        return url;
    }

    public async Task<List<BillingDunningPreviewItemDto>> PreviewDunningAsync()
        => await _httpClient.GetFromJsonAsync<List<BillingDunningPreviewItemDto>>("/api/billing/dunning/preview", JsonOptions) ?? [];

    public async Task<BillingDunningRunResultDto?> RunDunningAsync()
    {
        var response = await _httpClient.PostAsync("/api/billing/dunning/run", null);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDunningRunResultDto>(JsonOptions);
    }

    public async Task<List<BillingDunningDocumentDto>> ListDunningDocumentsAsync()
        => await _httpClient.GetFromJsonAsync<List<BillingDunningDocumentDto>>("/api/billing/dunning/documents", JsonOptions) ?? [];

    public async Task<BillingDebtorDto?> PauseDebtorDunningAsync(string debtorId, BillingDunningPauseRequest request)
    {
        var response = await _httpClient.PutAsJsonAsync("/api/billing/debtors/" + Uri.EscapeDataString(debtorId) + "/dunning-pause", request, JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDebtorDto>(JsonOptions);
    }

    public async Task<BillingOpenItemDto?> PauseOpenItemDunningAsync(string invoiceId, BillingDunningPauseRequest request)
    {
        var response = await _httpClient.PutAsJsonAsync("/api/billing/open-items/" + Uri.EscapeDataString(invoiceId) + "/dunning-pause", request, JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingOpenItemDto>(JsonOptions);
    }

    public string GetDunningDocumentRenderUrl(string documentId, string? language = null)
    {
        var url = "/api/billing/dunning/documents/" + Uri.EscapeDataString(documentId) + "/render";
        if (!string.IsNullOrWhiteSpace(language))
            url += "?language=" + Uri.EscapeDataString(language);
        return url;
    }

    private static string? GroupKey(BookingDto booking)
    {
        if (!string.IsNullOrWhiteSpace(booking.GroupCode))
            return "g:" + booking.GroupCode.Trim();
        if (!string.IsNullOrWhiteSpace(booking.Source) && !string.IsNullOrWhiteSpace(booking.ExternalReference))
            return "o:" + booking.Source.Trim() + ":" + booking.ExternalReference.Trim();
        return null;
    }

    public async Task<BillingDunningDocumentDto?> AdvanceOpenItemDunningAsync(string invoiceId)
    {
        var response = await _httpClient.PostAsync("/api/billing/open-items/" + Uri.EscapeDataString(invoiceId) + "/dunning/advance", null);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDunningDocumentDto>(JsonOptions);
    }

    public async Task<BillingDunningDocumentDto?> RecordDunningSentAsync(string documentId, BillingDunningSentRequest request)
    {
        var response = await _httpClient.PostAsJsonAsync("/api/billing/dunning/documents/" + Uri.EscapeDataString(documentId) + "/sent", request, JsonOptions);
        if (!response.IsSuccessStatusCode) return null;
        return await response.Content.ReadFromJsonAsync<BillingDunningDocumentDto>(JsonOptions);
    }
}
