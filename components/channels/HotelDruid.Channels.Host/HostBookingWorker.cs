namespace HotelDruid.Channels.Host;

/// <summary>
/// Polls Booking.com for reservations while any target is enabled.
/// HostBookingPollSeconds of 0 turns the loop off.
/// </summary>
public sealed class HostBookingWorker : BackgroundService
{
    private readonly HostRuntime _runtime;
    private readonly HostOptions _options;

    public HostBookingWorker(HostRuntime runtime, HostOptions options)
    {
        _runtime = runtime;
        _options = options;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_options.BookingPollSeconds <= 0 && _options.ExpediaPollSeconds <= 0)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_options.BookingPollSeconds > 0)
                    await _runtime.PollBookingEnabledAsync();
                if (_options.ExpediaPollSeconds > 0)
                    await _runtime.PollExpediaEnabledAsync();
            }
            catch (Exception)
            {
            }

            try
            {
                var delay = _options.BookingPollSeconds > 0 ? _options.BookingPollSeconds : _options.ExpediaPollSeconds;
                if (_options.BookingPollSeconds > 0 && _options.ExpediaPollSeconds > 0)
                    delay = Math.Min(_options.BookingPollSeconds, _options.ExpediaPollSeconds);
                await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
