namespace HotelDruid.Api.Services;

public interface IBillingClock
{
    DateTime UtcNow { get; }
}

public sealed class SystemBillingClock : IBillingClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}

public sealed class FixedBillingClock : IBillingClock
{
    public FixedBillingClock(DateTime utcNow) => UtcNow = DateTime.SpecifyKind(utcNow, DateTimeKind.Utc);

    public DateTime UtcNow { get; }
}
