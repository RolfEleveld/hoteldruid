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
        if (_options.BookingPollSeconds <= 0)
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await _runtime.PollBookingEnabledAsync();
            }
            catch (Exception)
            {
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_options.BookingPollSeconds), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
