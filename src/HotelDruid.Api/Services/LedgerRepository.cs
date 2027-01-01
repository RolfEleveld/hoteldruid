using System.Text.Json;
using System.Text.Json.Serialization;
using HotelDruid.Api.Models;

namespace HotelDruid.Api.Services;

/// <summary>
/// File-backed implementation of ILedgerRepository.
///
/// Concurrency: one SemaphoreSlim per date-partition (keyed by "yyyy-MM-dd").
/// Atomicity: writes to a .tmp file then renames over the target (atomic on NTFS/ext4).
///
/// Sequence numbering:
///   Scans existing _seq_*.json files in the partition directory to find the
///   current highest sequence, then increments by 1.  The scan is done while
///   holding the partition lock so no two concurrent callers can pick the same
///   sequence.
/// </summary>
public class LedgerRepository : ILedgerRepository, ILedgerMaintenance, IDisposable
{
    private const string SnapshotFileName = "_snapshot.json";
    private const string SeqFilePrefix = "_seq_";
    private const string SeqFileSuffix = ".json";

    private readonly string _dataRoot;
    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILogger<LedgerRepository> _logger;

    private readonly Dictionary<string, SemaphoreSlim> _partitionLocks = new();
    private readonly object _lockDictionaryLock = new();
    private bool _disposed;

    private readonly HotelDruid.Api.Services.SecurePath.SecurePathService? _secure;
    internal int SequenceFileReads { get; set; }

    public LedgerRepository(string dataRoot, ILogger<LedgerRepository> logger, HotelDruid.Api.Services.SecurePath.SecurePathService? secure = null)
    {
        _dataRoot = dataRoot ?? throw new ArgumentNullException(nameof(dataRoot));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _secure = secure;

        _jsonOptions = new JsonSerializerOptions
        {
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };
    }

    /// <inheritdoc />
    public async Task<LedgerSnapshot?> GetSnapshotAsync(DateTime date)
    {
        var path = GetSnapshotPath(date);
        if (!File.Exists(path))
            return null;

        var json = await File.ReadAllTextAsync(path);
        if (_secure is not null)
            json = _secure.ReadStoredText("ledger", json);
        return JsonSerializer.Deserialize<LedgerSnapshot>(json, _jsonOptions);
    }

    /// <inheritdoc />
    public async Task SaveSnapshotAsync(DateTime date, LedgerSnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));

        var partitionDir = GetPartitionDir(date);
        Directory.CreateDirectory(partitionDir);

        var sem = GetLock(date);
        await sem.WaitAsync();
        try
        {
            await AtomicWriteAsync(GetSnapshotPath(date), snapshot);
        }
        finally
        {
            sem.Release();
        }
    }

    /// <inheritdoc />
    public async Task<LedgerEntry> AppendEntryAsync(DateTime date, LedgerEntry entry)
    {
        if (entry is null) throw new ArgumentNullException(nameof(entry));

        var partitionDir = GetPartitionDir(date);
        Directory.CreateDirectory(partitionDir);

        var sem = GetLock(date);
        await sem.WaitAsync();
        try
        {
            var nextSeq = GetNextSequenceFromDisk(partitionDir);
            entry.Sequence = nextSeq;

            if (string.IsNullOrEmpty(entry.Id))
                entry.Id = NewEntryId(date, nextSeq);

            if (entry.Timestamp == default)
                entry.Timestamp = DateTime.UtcNow;

            var filePath = GetSeqPath(partitionDir, nextSeq);
            await AtomicWriteAsync(filePath, entry);

            _logger.LogInformation(
                "Ledger entry appended: date={Date} seq={Seq} type={Type}",
                date.ToString("yyyy-MM-dd"), nextSeq, entry.EntryType);

            return entry;
        }
        finally
        {
            sem.Release();
        }
    }

    /// <inheritdoc />
    public async Task<List<LedgerEntry>> GetEntriesSinceSequenceAsync(DateTime date, int fromSequence)
    {
        var partitionDir = GetPartitionDir(date);
        if (!Directory.Exists(partitionDir))
            return new List<LedgerEntry>();

        var entries = new List<LedgerEntry>();
        foreach (var file in GetSortedSeqFiles(partitionDir))
        {
            if (TrySequenceFromFile(file, out var sequence) && sequence <= fromSequence)
                continue;

            var entry = await ReadEntryAsync(file);
            if (entry is not null && entry.Sequence > fromSequence)
                entries.Add(entry);
        }

        return entries;
    }

    /// <inheritdoc />
    public async Task<List<LedgerEntry>> GetEntriesForDateAsync(DateTime date)
    {
        var partitionDir = GetPartitionDir(date);
        if (!Directory.Exists(partitionDir))
            return new List<LedgerEntry>();

        var entries = new List<LedgerEntry>();
        foreach (var file in GetSortedSeqFiles(partitionDir))
        {
            var entry = await ReadEntryAsync(file);
            if (entry is not null)
                entries.Add(entry);
        }

        return entries;
    }

    /// <inheritdoc />
    public async Task<List<LedgerEntry>> GetEntriesForBookingAsync(
        string bookingId, DateTime from, DateTime to)
    {
        if (string.IsNullOrWhiteSpace(bookingId))
            throw new ArgumentException("Booking ID cannot be empty", nameof(bookingId));

        var result = new List<LedgerEntry>();
        var start = from.Date;
        var end = to.Date;
        if (end < start)
            return result;

        // Walk folders that exist. A day-by-day loop from DateTime.MinValue to
        // MaxValue never returns, and that is the fallback when a booking has no index.
        foreach (var date in EnumerateExistingPartitionDates(start, end))
        {
            var consolidated = await GetConsolidatedAsync(date);
            result.AddRange(consolidated.Where(e => e.BookingId == bookingId));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<bool> AnyMatchingAsync(Func<LedgerEntry, bool> predicate)
    {
        if (predicate is null) throw new ArgumentNullException(nameof(predicate));

        foreach (var date in EnumerateExistingPartitionDates(DateTime.MinValue, DateTime.MaxValue))
        {
            var day = await GetConsolidatedAsync(date);
            if (day.Any(predicate))
                return true;
        }

        return false;
    }

    /// <inheritdoc />
    public async Task<List<LedgerEntry>> GetEntriesByIdsAsync(IEnumerable<string> entryIds)
    {
        var result = new List<LedgerEntry>();
        if (entryIds is null) return result;

        var unresolved = new List<string>();
        var dayCache = new Dictionary<DateTime, List<LedgerEntry>>();
        foreach (var id in entryIds.Distinct(StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(id))
                continue;

            if (!TryParseEntryLocation(id, out var date, out var sequence))
            {
                unresolved.Add(id);
                continue;
            }

            var path = GetSeqPath(GetPartitionDir(date), sequence);
            if (File.Exists(path))
            {
                var entry = await ReadEntryAsync(path);
                if (entry is not null && string.Equals(entry.Id, id, StringComparison.Ordinal))
                {
                    result.Add(entry);
                    continue;
                }
            }

            if (!dayCache.TryGetValue(date.Date, out var day))
            {
                day = await GetConsolidatedAsync(date);
                dayCache[date.Date] = day;
            }

            var stored = day.FirstOrDefault(line => string.Equals(line.Id, id, StringComparison.Ordinal));
            if (stored is not null)
                result.Add(stored);
            else
                unresolved.Add(id);
        }

        if (unresolved.Count > 0)
            result.AddRange(await ScanEntriesByIdsAsync(unresolved));

        return result;
    }

    /// <inheritdoc />
    public async Task<LedgerEntry?> RelabelEntryAsync(string currentId, string newId)
    {
        if (string.IsNullOrWhiteSpace(currentId) || string.IsNullOrWhiteSpace(newId))
            return null;
        if (string.Equals(currentId, newId, StringComparison.Ordinal))
        {
            var same = await GetEntriesByIdsAsync(new[] { currentId });
            return same.FirstOrDefault();
        }

        var taken = await GetEntriesByIdsAsync(new[] { newId });
        if (taken.Count > 0)
            throw new InvalidOperationException($"Ledger id {newId} is already stored.");

        var found = await FindStoredAsync(currentId);
        if (found is null)
            return null;

        var (date, path, entry, snapshot) = found.Value;
        var sem = GetLock(date);
        await sem.WaitAsync();
        try
        {
            if (snapshot is not null)
            {
                var line = snapshot.Entries.FirstOrDefault(item =>
                    string.Equals(item.Id, currentId, StringComparison.Ordinal)
                    || string.Equals(item.Id, newId, StringComparison.Ordinal));
                if (line is not null)
                    line.Id = newId;
                await AtomicWriteAsync(GetSnapshotPath(date), snapshot);
            }
            entry.Id = newId;
            if (snapshot is null && path is not null)
                await AtomicWriteAsync(path, entry);

            return entry;
        }
        finally
        {
            sem.Release();
        }
    }

    internal static string NewEntryId(DateTime date, int sequence)
        => $"ledger_{date:yyyyMMdd}_{sequence:D6}_{Guid.NewGuid():N}";

    private async Task<List<LedgerEntry>> ScanEntriesByIdsAsync(IReadOnlyCollection<string> entryIds)
    {
        var result = new List<LedgerEntry>();
        var idSet = new HashSet<string>(entryIds, StringComparer.Ordinal);
        var root = Path.Combine(_dataRoot, "ledger");
        if (!Directory.Exists(root))
            return result;

        foreach (var yearDir in Directory.EnumerateDirectories(root))
        {
            foreach (var monthDir in Directory.EnumerateDirectories(yearDir))
            {
                foreach (var dayDir in Directory.EnumerateDirectories(monthDir))
                {
                    foreach (var file in GetSortedSeqFiles(dayDir))
                    {
                        var entry = await ReadEntryAsync(file);
                        if (entry is not null && entry.Id is not null && idSet.Contains(entry.Id))
                            result.Add(entry);
                    }
                }
            }
        }

        return result;
    }

    private async Task<(DateTime Date, string? Path, LedgerEntry Entry, LedgerSnapshot? Snapshot)?> FindStoredAsync(string id)
    {
        var root = Path.Combine(_dataRoot, "ledger");
        if (!Directory.Exists(root))
            return null;

        foreach (var date in EnumerateExistingPartitionDates(DateTime.MinValue, DateTime.MaxValue))
        {
            var snapshot = await GetSnapshotAsync(date);
            var snapLine = snapshot?.Entries.FirstOrDefault(line => string.Equals(line.Id, id, StringComparison.Ordinal));
            if (snapLine is not null)
                return (date, null, snapLine, snapshot);

            var partitionDir = GetPartitionDir(date);
            if (!Directory.Exists(partitionDir))
                continue;
            foreach (var file in GetSortedSeqFiles(partitionDir))
            {
                var entry = await ReadEntryAsync(file);
                if (entry is not null && string.Equals(entry.Id, id, StringComparison.Ordinal))
                    return (date, file, entry, null);
            }
        }

        return null;
    }

    private static bool TryParseEntryLocation(string id, out DateTime date, out int sequence)
    {
        date = default;
        sequence = 0;
        const string prefix = "ledger_";
        if (!id.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var parts = id.Split('_');
        if (parts.Length != 3)
            return false;

        if (!DateTime.TryParseExact(parts[1], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date))
            return false;

        return int.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out sequence)
            && sequence > 0;
    }

    /// <inheritdoc />
    public async Task<List<LedgerEntry>> GetEntriesWithoutBookingAsync(DateTime from, DateTime to)
    {
        var result = new List<LedgerEntry>();
        foreach (var date in EnumerateExistingPartitionDates(from.Date, to.Date))
        {
            var consolidated = await GetConsolidatedAsync(date);
            result.AddRange(consolidated.Where(entry => string.IsNullOrWhiteSpace(entry.BookingId)));
        }

        return result;
    }

    /// <inheritdoc />
    public async Task<List<LedgerEntry>> ReadAllAsync()
        => await GetEntriesInRangeAsync(DateTime.MinValue, DateTime.MaxValue);

    /// <inheritdoc />
    public async Task<List<LedgerEntry>> GetEntriesInRangeAsync(DateTime from, DateTime to)
    {
        var result = new List<LedgerEntry>();
        foreach (var date in EnumerateExistingPartitionDates(from.Date, to.Date))
            result.AddRange(await GetConsolidatedAsync(date));
        return result;
    }

    public async Task<List<LedgerEntry>> GetConsolidatedAsync(DateTime date)
    {
        var result = new List<LedgerEntry>();

        // 1. Load snapshot entries (if any)
        var snapshot = await GetSnapshotAsync(date);
        if (snapshot is not null)
            result.AddRange(snapshot.Entries);

        // 2. Append incremental entries after the snapshot's sequenceAt
        var snapshotSeq = snapshot?.SequenceAt ?? 0;
        var incremental = await GetEntriesSinceSequenceAsync(date, snapshotSeq);
        result.AddRange(incremental);

        // Return ordered by sequence
        return result.OrderBy(e => e.Sequence).ToList();
    }


    /// <inheritdoc />
    public async Task<int> PurgeEntriesAsync(IReadOnlySet<string> entryIds)
    {
        if (entryIds is null || entryIds.Count == 0)
            return 0;

        var removed = 0;
        foreach (var date in EnumerateExistingPartitionDates(DateTime.MinValue, DateTime.MaxValue).ToList())
        {
            var sem = GetLock(date);
            await sem.WaitAsync();
            try
            {
                var partitionDir = GetPartitionDir(date);
                if (!Directory.Exists(partitionDir))
                    continue;

                var snapshotPath = GetSnapshotPath(date);
                if (File.Exists(snapshotPath))
                {
                    var snapshot = await GetSnapshotAsync(date);
                    if (snapshot is not null && snapshot.Entries.Any(e => !string.IsNullOrWhiteSpace(e.Id) && entryIds.Contains(e.Id!)))
                    {
                        var kept = snapshot.Entries.Where(e => string.IsNullOrWhiteSpace(e.Id) || !entryIds.Contains(e.Id!)).ToList();
                        removed += snapshot.Entries.Count - kept.Count;
                        if (kept.Count == 0)
                        {
                            File.Delete(snapshotPath);
                        }
                        else
                        {
                            snapshot.Entries = kept;
                            snapshot.TotalDayBalance = kept.Sum(e => e.Amount ?? 0m);
                            await AtomicWriteAsync(snapshotPath, snapshot);
                        }
                    }
                }

                foreach (var seqFile in GetSortedSeqFiles(partitionDir).ToList())
                {
                    var entry = await ReadEntryAsync(seqFile);
                    if (entry is not null && !string.IsNullOrWhiteSpace(entry.Id) && entryIds.Contains(entry.Id!))
                    {
                        File.Delete(seqFile);
                        removed++;
                    }
                }

                // Clean up empty partition directories
                if (!Directory.EnumerateFileSystemEntries(partitionDir).Any())
                {
                    Directory.Delete(partitionDir);
                    var monthDir = Path.GetDirectoryName(partitionDir);
                    if (monthDir is not null && Directory.Exists(monthDir) && !Directory.EnumerateFileSystemEntries(monthDir).Any())
                    {
                        Directory.Delete(monthDir);
                        var yearDir = Path.GetDirectoryName(monthDir);
                        if (yearDir is not null && Directory.Exists(yearDir) && !Directory.EnumerateFileSystemEntries(yearDir).Any())
                            Directory.Delete(yearDir);
                    }
                }
            }
            finally
            {
                sem.Release();
            }
        }

        return removed;
    }

    // ─── IDisposable ────────────────────────────────────────────────────────

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_lockDictionaryLock)
        {
            foreach (var sem in _partitionLocks.Values)
                sem.Dispose();
            _partitionLocks.Clear();
        }
    }

    // ─── Private helpers ────────────────────────────────────────────────────

    private IEnumerable<DateTime> EnumerateExistingPartitionDates(DateTime start, DateTime end)
    {
        var root = Path.Combine(_dataRoot, "ledger");
        if (!Directory.Exists(root))
            yield break;

        var dates = new List<DateTime>();
        foreach (var yearDir in Directory.EnumerateDirectories(root))
        {
            if (!int.TryParse(Path.GetFileName(yearDir), out var year))
                continue;

            foreach (var monthDir in Directory.EnumerateDirectories(yearDir))
            {
                if (!int.TryParse(Path.GetFileName(monthDir), out var month) || month is < 1 or > 12)
                    continue;

                foreach (var dayDir in Directory.EnumerateDirectories(monthDir))
                {
                    if (!int.TryParse(Path.GetFileName(dayDir), out var day) || day is < 1 or > 31)
                        continue;

                    DateTime date;
                    try
                    {
                        date = new DateTime(year, month, day);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        continue;
                    }

                    if (date >= start && date <= end)
                        dates.Add(date);
                }
            }
        }

        dates.Sort();
        foreach (var date in dates)
            yield return date;
    }

    private string GetPartitionDir(DateTime date) =>
        Path.Combine(_dataRoot, "ledger",
            date.Year.ToString("D4"),
            date.Month.ToString("D2"),
            date.Day.ToString("D2"));

    private string GetSnapshotPath(DateTime date) =>
        Path.Combine(GetPartitionDir(date), SnapshotFileName);

    private static string GetSeqPath(string partitionDir, int seq) =>
        Path.Combine(partitionDir, $"{SeqFilePrefix}{seq:D6}{SeqFileSuffix}");

    private static IEnumerable<string> GetSortedSeqFiles(string partitionDir) =>
        Directory.EnumerateFiles(partitionDir, $"{SeqFilePrefix}*{SeqFileSuffix}")
                 .OrderBy(f => f);

    private static bool TrySequenceFromFile(string path, out int sequence)
    {
        sequence = 0;
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Length <= SeqFilePrefix.Length || !name.StartsWith(SeqFilePrefix, StringComparison.Ordinal))
            return false;
        return int.TryParse(name[SeqFilePrefix.Length..], out sequence);
    }

    private int GetNextSequenceFromDisk(string partitionDir)
    {
        var highest = SnapshotSequence(partitionDir);
        foreach (var file in Directory.EnumerateFiles(
            partitionDir, $"{SeqFilePrefix}*{SeqFileSuffix}"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var seqStr = name[SeqFilePrefix.Length..];
            if (int.TryParse(seqStr, out var n) && n > highest)
                highest = n;
        }
        return highest + 1;
    }

    /// <summary>
    /// A day that was already consolidated keeps its last sequence on the snapshot.
    /// The next line has to follow that, or the account never sees it.
    /// Encrypted snapshots are decrypted first; otherwise parse fails and the
    /// next append reuses sequence 1, which the day read then hides.
    /// </summary>
    private int SnapshotSequence(string partitionDir)
    {
        var path = Path.Combine(partitionDir, SnapshotFileName);
        if (!File.Exists(path))
            return 0;
        try
        {
            var json = File.ReadAllText(path);
            if (_secure is not null)
                json = _secure.ReadStoredText("ledger", json);

            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (TryReadSequenceAt(root, out var value) && value > 0)
                return value;

            var fromEntries = HighestEntrySequence(root);
            if (fromEntries > 0)
                return fromEntries;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            _logger.LogError(ex, "Failed to read ledger snapshot sequence from {File}", path);
            return 0;
        }

        return 0;
    }

    private static bool TryReadSequenceAt(JsonElement root, out int value)
    {
        value = 0;
        if (root.TryGetProperty("sequenceAt", out var camel) && camel.TryGetInt32(out value))
            return true;
        return root.TryGetProperty("SequenceAt", out var pascal) && pascal.TryGetInt32(out value);
    }

    private static int HighestEntrySequence(JsonElement root)
    {
        JsonElement entries;
        if (!root.TryGetProperty("entries", out entries) && !root.TryGetProperty("Entries", out entries))
            return 0;
        if (entries.ValueKind != JsonValueKind.Array)
            return 0;

        var highest = 0;
        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
                continue;
            if ((entry.TryGetProperty("sequence", out var camel) || entry.TryGetProperty("Sequence", out camel))
                && camel.TryGetInt32(out var sequence)
                && sequence > highest)
            {
                highest = sequence;
            }
        }

        return highest;
    }

    private SemaphoreSlim GetLock(DateTime date)
    {
        var key = date.ToString("yyyy-MM-dd");
        lock (_lockDictionaryLock)
        {
            if (!_partitionLocks.TryGetValue(key, out var sem))
            {
                sem = new SemaphoreSlim(1, 1);
                _partitionLocks[key] = sem;
            }
            return sem;
        }
    }

    private async Task AtomicWriteAsync<T>(string targetPath, T value)
    {
        var tempPath = targetPath + ".tmp";
        var json = JsonSerializer.Serialize(value, _jsonOptions);
        if (_secure is not null)
            json = _secure.WriteStoredText("ledger", json);
        await File.WriteAllTextAsync(tempPath, json);
        File.Move(tempPath, targetPath, overwrite: true);
    }

    private async Task<LedgerEntry?> ReadEntryAsync(string filePath)
    {
        try
        {
            SequenceFileReads++;
            var json = await File.ReadAllTextAsync(filePath);
            if (_secure is not null)
                json = _secure.ReadStoredText("ledger", json);
            return JsonSerializer.Deserialize<LedgerEntry>(json, _jsonOptions);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to read ledger entry from {File}", filePath);
            return null;
        }
    }
}

