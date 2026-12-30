namespace HotelDruid.Api.Services;

/// <summary>
/// Test coordination for the background invoice migration. Production does not register this.
/// The first numbered stay signals <see cref="Entered"/> and waits until <see cref="Release"/>.
/// </summary>
internal sealed class BillingMigrationCoordinator
{
    private readonly TaskCompletionSource _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _paused;

    public Task Entered => _entered.Task;

    public void Release() => _release.TrySetResult();

    public async Task PauseOnceAsync()
    {
        if (Interlocked.Exchange(ref _paused, 1) != 0)
            return;
        _entered.TrySetResult();
        await _release.Task;
    }
}
