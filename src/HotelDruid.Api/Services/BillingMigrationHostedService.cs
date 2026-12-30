namespace HotelDruid.Api.Services;

/// <summary>Moves printed invoice numbers and the yearly series onto billing documents and locked sequence files.</summary>
public sealed class BillingMigrationHostedService : IHostedService
{
    private readonly BillingService _billing;
    private readonly ILogger<BillingMigrationHostedService> _logger;

    public BillingMigrationHostedService(BillingService billing, ILogger<BillingMigrationHostedService> logger)
    {
        _billing = billing;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _billing.MigrateAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Billing migration did not finish. The next billing read will try the booking again.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
