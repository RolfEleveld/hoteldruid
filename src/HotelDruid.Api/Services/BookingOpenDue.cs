using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HotelDruid.Api.Models;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

/// <summary>
/// The amount still to collect for a stay, kept on disk so a restart does not read every ledger day again.
/// The figure is reused until the stay's ledger index changes, which is when money is posted on that stay.
/// </summary>
public sealed class BookingOpenDue
{
    private readonly ILedgerRepository _ledger;
    private readonly IBookingLedgerIndexRepository _index;
    private readonly IAccountChart _charts;
    private readonly string _dataRoot;
    private readonly ILogger<BookingOpenDue> _logger;
    private readonly ConcurrentDictionary<string, Held> _memory = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public BookingOpenDue(
        ILedgerRepository ledger,
        IBookingLedgerIndexRepository index,
        IAccountChart charts,
        string dataRoot,
        ILogger<BookingOpenDue> logger)
    {
        _ledger = ledger;
        _index = index;
        _charts = charts;
        _dataRoot = dataRoot;
        _logger = logger;
    }

    public async Task<List<BookingDto>> StampAsync(IReadOnlyList<BookingDto> bookings)
    {
        var chart = await _charts.CurrentAsync();
        var stamped = new List<BookingDto>(bookings.Count);
        foreach (var booking in bookings)
        {
            if (string.IsNullOrWhiteSpace(booking.Id))
            {
                stamped.Add(booking);
                continue;
            }

            stamped.Add(booking with { OpenDue = await AmountAsync(booking.Id, chart) });
        }

        return stamped;
    }

    public async Task<decimal> AmountAsync(string bookingId, AccountChart chart)
    {
        var gate = _gates.GetOrAdd(bookingId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync();
        try
        {
            var indexed = await _index.ReadIfPresentAsync(bookingId);
            if (indexed is not null && TryHeld(bookingId, indexed, chart, out var held))
                return held;

            var lines = await LinesAsync(bookingId, indexed);
            var due = BookingLedgerTotals.From(lines, chart).OpenDue;
            var ids = await _index.ReadIfPresentAsync(bookingId) ?? IdsOf(lines);
            Remember(bookingId, ids, chart, due);
            return due;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<List<LedgerEntry>> LinesAsync(string bookingId, List<string>? indexed)
    {
        if (indexed is not null)
        {
            var byId = await _ledger.GetEntriesByIdsAsync(indexed);
            if (byId.Count == indexed.Count)
                return byId;

            var walked = await BookingTransactionProjection.LoadAsync(_ledger, _index, bookingId, DateTime.MinValue, DateTime.MaxValue);
            await _index.ReplaceAsync(bookingId, IdsOf(walked));
            return walked;
        }

        return await BookingTransactionProjection.LoadAsync(_ledger, _index, bookingId, DateTime.MinValue, DateTime.MaxValue);
    }

    private bool TryHeld(string bookingId, IReadOnlyList<string> ids, AccountChart chart, out decimal openDue)
    {
        var fingerprint = Fingerprint(ids);
        if (_memory.TryGetValue(bookingId, out var cached)
            && cached.Matches(fingerprint, chart))
        {
            openDue = cached.OpenDue;
            return true;
        }

        var path = PathFor(bookingId);
        if (!File.Exists(path))
        {
            openDue = 0;
            return false;
        }

        try
        {
            var stored = JsonSerializer.Deserialize<HeldFile>(File.ReadAllText(path), Json);
            if (stored is not null
                && stored.Fingerprint == fingerprint
                && stored.GuestLedger == chart.GuestLedger
                && stored.GuestDeposits == chart.GuestDeposits)
            {
                _memory[bookingId] = new Held(fingerprint, chart.GuestLedger, chart.GuestDeposits, stored.OpenDue);
                openDue = stored.OpenDue;
                return true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Open due file for {BookingId} could not be read and will be counted again", bookingId);
        }

        openDue = 0;
        return false;
    }

    private void Remember(string bookingId, IReadOnlyList<string> ids, AccountChart chart, decimal openDue)
    {
        var fingerprint = Fingerprint(ids);
        _memory[bookingId] = new Held(fingerprint, chart.GuestLedger, chart.GuestDeposits, openDue);
        var path = PathFor(bookingId);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var json = JsonSerializer.Serialize(new HeldFile
        {
            OpenDue = openDue,
            Fingerprint = fingerprint,
            GuestLedger = chart.GuestLedger,
            GuestDeposits = chart.GuestDeposits
        }, Json);
        var temp = path + ".tmp";
        File.WriteAllText(temp, json);
        File.Move(temp, path, overwrite: true);
        _logger.LogDebug("Stored open due {OpenDue} for {BookingId}", openDue, bookingId);
    }

    public void Clear() => _memory.Clear();

    private string PathFor(string bookingId)
        => Path.Combine(_dataRoot, "bookings", bookingId, "_open_due.json");

    private static List<string> IdsOf(IEnumerable<LedgerEntry> lines)
        => lines.Select(line => line.Id).Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id!).Distinct(StringComparer.Ordinal).ToList();

    private static string Fingerprint(IReadOnlyList<string> ids)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', ids)));
        return Convert.ToHexString(bytes);
    }

    private sealed class HeldFile
    {
        public decimal OpenDue { get; set; }
        public string? Fingerprint { get; set; }
        public string? GuestLedger { get; set; }
        public string? GuestDeposits { get; set; }
    }

    private readonly record struct Held(string Fingerprint, string GuestLedger, string GuestDeposits, decimal OpenDue)
    {
        public bool Matches(string fingerprint, AccountChart chart)
            => Fingerprint == fingerprint && GuestLedger == chart.GuestLedger && GuestDeposits == chart.GuestDeposits;
    }
}
