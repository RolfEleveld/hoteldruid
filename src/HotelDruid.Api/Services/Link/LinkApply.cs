namespace HotelDruid.Api.Services.Link;

/// <summary>
/// While a feed entry is being written into this hotel, the store and the ledger must not queue it again.
/// </summary>
public static class LinkApply
{
    private static readonly AsyncLocal<int> Depth = new();

    public static bool Active => Depth.Value > 0;

    public static IDisposable Enter()
    {
        Depth.Value++;
        return new Pop();
    }

    private sealed class Pop : IDisposable
    {
        public void Dispose() => Depth.Value = Math.Max(0, Depth.Value - 1);
    }
}
