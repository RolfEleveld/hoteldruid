using System.Globalization;
using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services.Link;

/// <summary>
/// The feed, the outbox, and the cursor. One file per sequence so a crash loses at most the record being written.
/// </summary>
public sealed class LinkJournal
{
    private readonly string _dataRoot;
    private readonly string _root;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _head = -1;

    public string DataRoot => _dataRoot;

    public LinkJournal(string dataRoot)
    {
        _dataRoot = dataRoot;
        _root = Path.Combine(dataRoot, "link");
    }

    public async Task<long> HeadAsync()
    {
        await _gate.WaitAsync();
        try
        {
            return EnsureHead();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LinkEnvelope> AppendAsync(LinkEnvelope entry)
    {
        await _gate.WaitAsync();
        try
        {
            var seq = EnsureHead() + 1;
            entry.Seq = seq;
            if (entry.At == default)
                entry.At = DateTimeOffset.UtcNow;
            Directory.CreateDirectory(FeedDir());
            await WriteAtomicAsync(FeedPath(seq), entry);
            var key = CommitKey(entry.Origin, entry.TxId);
            Directory.CreateDirectory(CommitDir());
            await WriteAtomicAsync(CommitPath(key), entry);
            NoteHead(seq);
            return entry;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LinkEnvelope?> FindCommitAsync(string origin, string txId)
    {
        var path = CommitPath(CommitKey(origin, txId));
        if (!File.Exists(path))
            return null;
        return await ReadAsync<LinkEnvelope>(path);
    }

    public async Task<IReadOnlyList<LinkEnvelope>> ReadAfterAsync(long after, int limit)
    {
        await _gate.WaitAsync();
        try
        {
            var head = EnsureHead();
            var found = new List<LinkEnvelope>();
            for (var seq = after + 1; seq <= head && found.Count < limit; seq++)
            {
                var path = FeedPath(seq);
                if (!File.Exists(path))
                    continue;
                var entry = await ReadAsync<LinkEnvelope>(path);
                if (entry is not null)
                    found.Add(entry);
            }

            return found;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveOutboxAsync(LinkOutboxItem item)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(OutboxDir());
            await WriteAtomicAsync(Path.Combine(OutboxDir(), Safe(item.Envelope.TxId) + ".json"), item);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RemoveOutboxAsync(string txId)
    {
        await _gate.WaitAsync();
        try
        {
            var path = Path.Combine(OutboxDir(), Safe(txId) + ".json");
            if (File.Exists(path))
                File.Delete(path);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<LinkOutboxItem>> ListOutboxAsync()
    {
        if (!Directory.Exists(OutboxDir()))
            return new List<LinkOutboxItem>();
        var items = new List<LinkOutboxItem>();
        foreach (var file in Directory.GetFiles(OutboxDir(), "*.json").OrderBy(path => path, StringComparer.Ordinal))
        {
            var item = await ReadAsync<LinkOutboxItem>(file);
            if (item?.Envelope is not null)
                items.Add(item);
        }

        return items
            .OrderBy(item => item.Envelope.At)
            .ThenBy(item => item.Envelope.Kind == "ledger" ? 1 : 0)
            .ToList();
    }

    public async Task<long> ReadCursorAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var path = Path.Combine(_root, "cursor.txt");
            if (!File.Exists(path))
                return 0;
            var text = await File.ReadAllTextAsync(path);
            return long.TryParse(text.Trim(), out var seq) ? seq : 0;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task WriteCursorAsync(long seq)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(_root);
            await WriteAtomicAsync(Path.Combine(_root, "cursor.txt"), seq.ToString());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task TouchPeerAsync(string nodeId, long? sequence = null)
    {
        if (string.IsNullOrWhiteSpace(nodeId))
            return;
        await _gate.WaitAsync();
        try
        {
            var peers = await ReadPeersUnlockedAsync();
            if (!peers.TryGetValue(nodeId, out var mark))
                mark = new LinkPeerMark();
            mark.LastSeen = DateTimeOffset.UtcNow;
            if (sequence is not null)
                mark.Sequence = sequence.Value;
            peers[nodeId] = mark;
            Directory.CreateDirectory(_root);
            await WriteAtomicAsync(Path.Combine(_root, "peers.json"), peers);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<Dictionary<string, LinkPeerMark>> ReadPeersAsync()
    {
        await _gate.WaitAsync();
        try
        {
            return await ReadPeersUnlockedAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<Dictionary<string, LinkPeerMark>> ReadPeersUnlockedAsync()
    {
        var path = Path.Combine(_root, "peers.json");
        if (!File.Exists(path))
            return new Dictionary<string, LinkPeerMark>(StringComparer.Ordinal);
        var json = await File.ReadAllTextAsync(path);
        try
        {
            var peers = JsonSerializer.Deserialize<Dictionary<string, LinkPeerMark>>(json, LinkSettingsStore.Json);
            if (peers is not null)
                return new Dictionary<string, LinkPeerMark>(peers, StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            var earlier = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(json, LinkSettingsStore.Json);
            if (earlier is not null)
            {
                return earlier.ToDictionary(
                    pair => pair.Key,
                    pair => new LinkPeerMark { LastSeen = pair.Value },
                    StringComparer.Ordinal);
            }
        }

        return new Dictionary<string, LinkPeerMark>(StringComparer.Ordinal);
    }

    public async Task NoteDataAsync()
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(_root);
            await WriteAtomicAsync(Path.Combine(_root, "lastdata.txt"), DateTimeOffset.UtcNow.ToString("o"));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task MirrorAsync(LinkEnvelope entry)
    {
        if (entry.Seq <= 0)
            return;
        await _gate.WaitAsync();
        try
        {
            if (_head < 0)
                EnsureHead();
            Directory.CreateDirectory(FeedDir());
            var path = FeedPath(entry.Seq);
            if (!File.Exists(path))
                await WriteAtomicAsync(path, entry);
            if (!string.IsNullOrWhiteSpace(entry.Origin) && !string.IsNullOrWhiteSpace(entry.TxId))
            {
                Directory.CreateDirectory(CommitDir());
                var commit = CommitPath(CommitKey(entry.Origin, entry.TxId));
                if (!File.Exists(commit))
                    await WriteAtomicAsync(commit, entry);
            }

            if (entry.Seq > _head)
                NoteHead(entry.Seq);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task NoteUpstreamAsync(long head)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(_root);
            await WriteAtomicAsync(Path.Combine(_root, "upstream.txt"), head.ToString());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<long> ReadUpstreamAsync()
    {
        var path = Path.Combine(_root, "upstream.txt");
        if (!File.Exists(path))
            return 0;
        var text = await File.ReadAllTextAsync(path);
        return long.TryParse(text.Trim(), out var head) ? head : 0;
    }

    public async Task<DateTimeOffset?> ReadLastDataAsync()
    {
        var path = Path.Combine(_root, "lastdata.txt");
        if (!File.Exists(path))
            return null;
        var text = await File.ReadAllTextAsync(path);
        return DateTimeOffset.TryParse(text.Trim(), out var at) ? at : null;
    }

    public async Task AddConflictAsync(LinkConflict conflict)
    {
        await _gate.WaitAsync();
        try
        {
            var all = await ReadConflictsUnlockedAsync();
            all.RemoveAll(item => item.TxId == conflict.TxId);
            all.Add(conflict);
            if (all.Count > 50)
                all = all.Skip(all.Count - 50).ToList();
            Directory.CreateDirectory(_root);
            await WriteAtomicAsync(Path.Combine(_root, "conflicts.json"), all);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<List<LinkConflict>> ReadConflictsAsync()
    {
        await _gate.WaitAsync();
        try
        {
            return await ReadConflictsUnlockedAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<List<LinkConflict>> ReadConflictsUnlockedAsync()
    {
        var path = Path.Combine(_root, "conflicts.json");
        if (!File.Exists(path))
            return new List<LinkConflict>();
        return await ReadAsync<List<LinkConflict>>(path) ?? new List<LinkConflict>();
    }

    public async Task<LinkViewState> ReadViewAsync()
    {
        var path = Path.Combine(_root, "view.json");
        if (!File.Exists(path))
            return new LinkViewState();
        return await ReadAsync<LinkViewState>(path) ?? new LinkViewState();
    }

    public async Task WriteViewAsync(LinkViewState state)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(_root);
            await WriteAtomicAsync(Path.Combine(_root, "view.json"), state);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ResetViewAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var path = Path.Combine(_root, "view.json");
            if (File.Exists(path))
                File.Delete(path);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LinkHistoryState> ReadHistoryAsync()
    {
        var path = Path.Combine(_root, "history.json");
        if (!File.Exists(path))
            return new LinkHistoryState();
        return await ReadAsync<LinkHistoryState>(path) ?? new LinkHistoryState();
    }

    public async Task WriteHistoryAsync(LinkHistoryState state)
    {
        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(_root);
            await WriteAtomicAsync(Path.Combine(_root, "history.json"), state);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ResetHistoryAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var path = Path.Combine(_root, "history.json");
            if (File.Exists(path))
                File.Delete(path);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task FileSiemAsync(LinkEnvelope entry)
    {
        await _gate.WaitAsync();
        try
        {
            var dir = Path.Combine(_root, "siem");
            Directory.CreateDirectory(dir);
            await WriteAtomicAsync(Path.Combine(dir, entry.Seq.ToString("000000000000") + ".json"), entry);
        }
        finally
        {
            _gate.Release();
        }
    }

    private long EnsureHead()
    {
        if (_head >= 0)
            return _head;
        _head = 0;
        var headFile = Path.Combine(_root, "head.txt");
        if (File.Exists(headFile) && long.TryParse(File.ReadAllText(headFile).Trim(), out var noted))
        {
            _head = noted;
            while (File.Exists(FeedPath(_head + 1)))
                _head++;
            return _head;
        }

        if (!Directory.Exists(FeedDir()))
            return _head;
        foreach (var file in Directory.GetFiles(FeedDir(), "*.json", SearchOption.AllDirectories))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (long.TryParse(name, out var seq) && seq > _head)
                _head = seq;
        }

        return _head;
    }

    private void NoteHead(long seq)
    {
        if (seq > _head)
            _head = seq;
        Directory.CreateDirectory(_root);
        File.WriteAllText(Path.Combine(_root, "head.txt"), _head.ToString(CultureInfo.InvariantCulture));
    }

    private string FeedDir() => Path.Combine(_root, "feed");
    private string CommitDir() => Path.Combine(_root, "commit");
    private string OutboxDir() => Path.Combine(_root, "outbox");
    private string FeedPath(long seq) => StoreLayout.FeedPath(FeedDir(), seq);
    private string CommitPath(string key) => StoreLayout.CommitPath(CommitDir(), key);

    private static string CommitKey(string origin, string txId) => Safe(origin) + "_" + Safe(txId);

    public static string Safe(string value)
    {
        var chars = (value ?? "").Select(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' ? ch : '_').ToArray();
        var text = new string(chars);
        return text.Length == 0 ? "x" : text[..Math.Min(text.Length, 80)];
    }

    private static async Task WriteAtomicAsync<T>(string path, T value)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        var json = value is string text ? text : JsonSerializer.Serialize(value, LinkSettingsStore.Json);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, json);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
    }

    private static async Task<T?> ReadAsync<T>(string path)
    {
        var json = await File.ReadAllTextAsync(path);
        if (typeof(T) == typeof(string))
            return (T)(object)json;
        return JsonSerializer.Deserialize<T>(json, LinkSettingsStore.Json);
    }
}

public sealed class LinkPeerMark
{
    public DateTimeOffset LastSeen { get; set; }
    public long Sequence { get; set; }
}

public sealed class LinkOutboxItem
{
    public LinkEnvelope Envelope { get; set; } = new();
    public DateTimeOffset? LastAttemptAt { get; set; }
}
