using System.Collections.Concurrent;
using HotelDruid.Api.Models;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Gap-free billing numbers. One locked file per document type, property, and fiscal year.
/// A crash after a number is taken is recovered by reading issued snapshots and never skipping ahead of them without cause.
/// </summary>
public sealed class BillingSequenceStore
{
    public const string Collection = "billing_sequences";

    private readonly IKeyValueStore _store;
    private readonly ISystemConfigurationStore _configStore;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);

    public BillingSequenceStore(IKeyValueStore store, ISystemConfigurationStore configStore)
    {
        _store = store;
        _configStore = configStore;
    }

    public static string Key(string propertyId, string documentType, int fiscalYear)
        => $"{Sanitize(propertyId)}|{documentType}|{fiscalYear}";

    public async Task<(int Sequence, string Number)> AllocateAsync(
        string propertyId,
        string documentType,
        int fiscalYear,
        string? prefix,
        string? format)
    {
        var key = Key(propertyId, documentType, fiscalYear);
        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            var stored = await ReadAsync(key) ?? new BillingSequenceStorage
            {
                PropertyId = Sanitize(propertyId),
                DocumentType = documentType,
                FiscalYear = fiscalYear
            };

            var recovered = await HighestIssuedAsync(propertyId, documentType, fiscalYear);
            var config = await _configStore.GetAsync() ?? new SystemConfiguration();
            var fromConfig = 0;
            if (string.Equals(documentType, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && string.Equals(Sanitize(propertyId), "hotel", StringComparison.OrdinalIgnoreCase))
            {
                config.InvoiceSequence?.TryGetValue(fiscalYear.ToString(), out fromConfig);
            }

            var last = Math.Max(stored.Last, Math.Max(recovered, fromConfig));
            var next = last + 1;
            stored.Last = next;
            stored.Prefix = prefix ?? stored.Prefix;
            stored.Format = format ?? stored.Format;
            stored.PropertyId = Sanitize(propertyId);
            stored.DocumentType = documentType;
            stored.FiscalYear = fiscalYear;
            await WriteAsync(key, stored);

            var number = string.Equals(documentType, BillingDocumentType.Invoice, StringComparison.OrdinalIgnoreCase)
                && string.IsNullOrWhiteSpace(format)
                && string.IsNullOrWhiteSpace(prefix)
                    ? InvoiceSeries.Format(fiscalYear, next, receipt: false)
                    : InvoiceSeries.FormatDocument(format, prefix, fiscalYear, next, documentType, Sanitize(propertyId));
            return (next, number);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task EnsureAtLeastAsync(string propertyId, string documentType, int fiscalYear, int last)
    {
        if (last <= 0)
            return;
        var key = Key(propertyId, documentType, fiscalYear);
        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            var stored = await ReadAsync(key) ?? new BillingSequenceStorage
            {
                PropertyId = Sanitize(propertyId),
                DocumentType = documentType,
                FiscalYear = fiscalYear
            };
            if (stored.Last >= last)
                return;
            stored.Last = last;
            await WriteAsync(key, stored);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<int> PeekLastAsync(string propertyId, string documentType, int fiscalYear)
    {
        var stored = await ReadAsync(Key(propertyId, documentType, fiscalYear));
        return stored?.Last ?? 0;
    }

    private async Task<int> HighestIssuedAsync(string propertyId, string documentType, int fiscalYear)
    {
        var highest = 0;
        foreach (var snapshot in await _store.ListAsync<BillingIssuedSnapshotStorage>("billing_issued"))
        {
            if (!string.Equals(snapshot.PropertyId ?? "hotel", Sanitize(propertyId), StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.Equals(snapshot.Type, documentType, StringComparison.OrdinalIgnoreCase))
                continue;
            if (snapshot.FiscalYear != fiscalYear)
                continue;
            var sequence = ParseSequence(snapshot.Number);
            if (sequence > highest)
                highest = sequence;
        }

        return highest;
    }

    public static int ParseSequence(string? number)
    {
        if (string.IsNullOrWhiteSpace(number))
            return 0;
        var digits = new string(number.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
        return int.TryParse(digits, out var value) ? value : 0;
    }

    private async Task<BillingSequenceStorage?> ReadAsync(string key)
    {
        var index = await _store.GetIndexAsync(Collection);
        if (!index.TryGetValue(key, out var id))
            return null;
        return await _store.GetAsync<BillingSequenceStorage>(Collection, id);
    }

    private async Task WriteAsync(string key, BillingSequenceStorage stored)
    {
        var index = await _store.GetIndexAsync(Collection);
        if (!index.TryGetValue(key, out var id))
            await _store.CreateAsync(Collection, key, stored);
        else
            await _store.UpdateAsync(Collection, id, stored);
    }

    public static string Sanitize(string? propertyId)
    {
        var value = string.IsNullOrWhiteSpace(propertyId) ? "hotel" : propertyId.Trim();
        var chars = value.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray();
        var cleaned = new string(chars).Trim('-');
        return string.IsNullOrWhiteSpace(cleaned) ? "hotel" : cleaned;
    }
}
