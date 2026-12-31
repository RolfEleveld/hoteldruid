namespace HotelDruid.Api.Services;

/// <summary>
/// Moves printed invoice numbers and the yearly series onto billing documents and locked sequence files.
/// Runs after the hotel is listening so a large stay list cannot hold the desk closed.
/// </summary>
public sealed class BillingMigrationHostedService : BackgroundService
{
    private readonly BillingService _billing;
    private readonly IServiceProvider _services;
    private readonly ILogger<BillingMigrationHostedService> _logger;

    public BillingMigrationHostedService(BillingService billing, IServiceProvider services, ILogger<BillingMigrationHostedService> logger)
    {
        _billing = billing;
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            var coordinator = _services.GetService<BillingMigrationCoordinator>();
            if (coordinator is not null)
                _billing.MigrationEntered = _ => coordinator.PauseOnceAsync();
            await _billing.RecoverWriteAheadAsync();
            await _billing.RunBackgroundMigrationAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Billing migration did not finish. The next billing read will try the booking again.");
        }
    }
}
