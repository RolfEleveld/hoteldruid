namespace HotelDruid.Channels.Host;

/// <summary>
/// Polls Booking.com, Expedia, and Airbnb for reservations while any target is enabled.
/// A poll interval of 0 turns that partner loop off.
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
        if (_options.BookingPollSeconds <= 0 && _options.ExpediaPollSeconds <= 0 && _options.AirbnbPollSeconds <= 0)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (_options.BookingPollSeconds > 0)
                    await _runtime.PollBookingEnabledAsync();
                if (_options.ExpediaPollSeconds > 0)
                    await _runtime.PollExpediaEnabledAsync();
                if (_options.AirbnbPollSeconds > 0)
                    await _runtime.PollAirbnbEnabledAsync();
            }
            catch (Exception)
            {
            }

            try
            {
                var delays = new[] { _options.BookingPollSeconds, _options.ExpediaPollSeconds, _options.AirbnbPollSeconds }
                    .Where(value => value > 0)
                    .ToArray();
                var delay = delays.Length == 0 ? 60 : delays.Min();
                await Task.Delay(TimeSpan.FromSeconds(delay), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
