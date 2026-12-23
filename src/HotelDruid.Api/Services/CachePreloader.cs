namespace HotelDruid.Api.Services;

/// <summary>
/// Warms the in-memory indexes a desk uses after the first read.
/// A staged house retries a failed preload; staging still succeeds when health answers.
/// </summary>
public sealed class CachePreloader
{
    private readonly IKeyValueStore _store;
    private readonly ILedgerRepository _ledger;
    private readonly IListPayloadCache _payloads;
    private readonly ILogger<CachePreloader> _logger;

    public CachePreloader(
        IKeyValueStore store,
        ILedgerRepository ledger,
        IListPayloadCache payloads,
        ILogger<CachePreloader> logger)
    {
        _store = store;
        _ledger = ledger;
        _payloads = payloads;
        _logger = logger;
    }

    public string? LastError { get; private set; }

    public bool LastSucceeded { get; private set; }

    public async Task PreloadAsync(CancellationToken cancellationToken = default)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await WarmOnceAsync();
                LastSucceeded = true;
                LastError = null;
                return;
            }
            catch (Exception ex)
            {
                last = ex;
                _logger.LogWarning(ex, "Cache preload attempt {Attempt} failed", attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt), cancellationToken);
            }
        }

        LastSucceeded = false;
        LastError = last?.Message;
    }

    public async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        _payloads.Clear();
        if (_store is ICacheReload storeReload)
            await storeReload.ReloadAsync();
        if (_ledger is ICacheReload ledgerReload)
            await ledgerReload.ReloadAsync();
        await PreloadAsync(cancellationToken);
    }

    private async Task WarmOnceAsync()
    {
        if (_store is ICacheReload storeReload)
            await storeReload.WarmAsync();
        if (_ledger is ICacheReload ledgerReload)
            await ledgerReload.WarmAsync();
    }
}

public sealed class CachePreloadHostedService : IHostedService
{
    private readonly CachePreloader _preloader;
    private readonly StandbyState _standby;

    public CachePreloadHostedService(CachePreloader preloader, StandbyState standby)
    {
        _preloader = preloader;
        _standby = standby;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (!_standby.IsStandby)
            return Task.CompletedTask;
        return _preloader.PreloadAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
