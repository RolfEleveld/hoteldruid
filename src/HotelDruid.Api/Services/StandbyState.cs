namespace HotelDruid.Api.Services;

/// <summary>
/// A staged house, or a green container, starts read-only. Activate leaves standby
/// without a restart: caches reload, writes are allowed, and background workers run.
/// </summary>
public sealed class StandbyState
{
    private readonly object _gate = new();
    private bool _standby;
    private TaskCompletionSource _activated = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public StandbyState(IConfiguration? configuration = null)
    {
        _standby = IsRequested()
            || string.Equals(configuration?["Standby"], "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(configuration?["HOTELDRUID_STANDBY"], "true", StringComparison.OrdinalIgnoreCase);
        if (!_standby)
            _activated.TrySetResult();
    }

    public static bool IsRequested()
        => string.Equals(Environment.GetEnvironmentVariable("HOTELDRUID_STANDBY"), "true", StringComparison.OrdinalIgnoreCase);

    public bool IsStandby
    {
        get { lock (_gate) return _standby; }
    }

    public bool AllowsWrites => !IsStandby;

    public bool RecordLastSeen => !IsStandby;

    public Task WaitUntilActiveAsync(CancellationToken cancellationToken)
    {
        Task wait;
        lock (_gate)
            wait = _activated.Task;
        return wait.WaitAsync(cancellationToken);
    }

    public bool TryActivate()
    {
        lock (_gate)
        {
            if (!_standby)
                return false;
            _standby = false;
            _activated.TrySetResult();
            return true;
        }
    }
}
