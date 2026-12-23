namespace HotelDruid.Api.Services.Link;

/// <summary>
/// The subscriber's outbound loop. It does nothing on a publisher and nothing while the link is off.
/// </summary>
public sealed class LinkWorker : BackgroundService
{
    private readonly LinkHub _link;
    private readonly LinkSettingsStore _settings;
    private readonly StandbyState _standby;

    public LinkWorker(LinkHub link, LinkSettingsStore settings, StandbyState standby)
    {
        _link = link;
        _settings = settings;
        _standby = standby;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _standby.WaitUntilActiveAsync(stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var settings = await _settings.ReadAsync();
                if (!settings.Enabled || settings.Role != "subscriber")
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
                    continue;
                }

                await _link.RunSubscriberOnceAsync(stoppingToken);
                var pause = _link.HistoryBusy
                    ? TimeSpan.FromMilliseconds(200)
                    : TimeSpan.FromSeconds(Math.Max(1, settings.PollSeconds));
                await Task.Delay(pause, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
