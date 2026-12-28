namespace HotelDruid.Shared;

/// <summary>
/// Where a hotel file sits. An older hotel keeps its files directly in the collection or feed folder.
/// A large hotel keeps them in smaller folders so Windows can create the next file quickly.
/// </summary>
public static class StoreLayout
{
    public const int FeedPage = 10_000;
    public const string IndexFileName = "_index.json";
    public const string CacheFileName = "_cache.json";

    public static bool IsCollectionMetaFile(string? fileName)
        => string.Equals(fileName, IndexFileName, StringComparison.OrdinalIgnoreCase)
           || string.Equals(fileName, CacheFileName, StringComparison.OrdinalIgnoreCase);

    public static string Shard(string id)
    {
        unchecked
        {
            uint hash = 2166136261;
            foreach (var ch in id)
                hash = (hash ^ ch) * 16777619;
            return (hash % 256).ToString("x2");
        }
    }

    public static string DocumentPath(string collectionDirectory, string id)
    {
        var flat = Path.Combine(collectionDirectory, id + ".json");
        if (File.Exists(flat))
            return flat;
        return Path.Combine(collectionDirectory, Shard(id), id + ".json");
    }

    public static string FeedPath(string feedDirectory, long seq)
    {
        var name = seq.ToString("000000000000") + ".json";
        var flat = Path.Combine(feedDirectory, name);
        if (File.Exists(flat))
            return flat;
        var page = (seq / FeedPage).ToString("000000");
        return Path.Combine(feedDirectory, page, name);
    }

    public static string CommitPath(string commitDirectory, string key)
    {
        var flat = Path.Combine(commitDirectory, key + ".json");
        if (File.Exists(flat))
            return flat;
        return Path.Combine(commitDirectory, Shard(key), key + ".json");
    }
}
