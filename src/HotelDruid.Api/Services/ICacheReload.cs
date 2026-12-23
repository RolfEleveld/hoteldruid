namespace HotelDruid.Api.Services;

public interface ICacheReload
{
    Task WarmAsync();
    Task ReloadAsync();
}
