namespace HotelDruid.Api.Services.Link;

/// <summary>
/// The subscriber's outbound loop. It does nothing on a publisher and nothing while the link is off.
/// </summary>
public sealed class LinkWorker : BackgroundService
{
    private readonly LinkHub _link;
    private readonly LinkSettingsStore _settings;

    public LinkWorker(LinkHub link, LinkSettingsStore settings)
    {
        _link = link;
        _settings = settings;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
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
                await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, settings.PollSeconds)), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
