using Microsoft.JSInterop;

namespace HotelDruid.Client.Services;

public interface IBrowserStorage
{
    Task<string?> GetLocalAsync(string key);
    Task SetLocalAsync(string key, string value);
    Task<string?> GetSessionAsync(string key);
    Task SetSessionAsync(string key, string value);
}

public sealed class BrowserStorage : IBrowserStorage
{
    private readonly IJSRuntime _jsRuntime;

    public BrowserStorage(IJSRuntime jsRuntime)
    {
        _jsRuntime = jsRuntime;
    }

    public Task<string?> GetLocalAsync(string key)
        => ReadAsync("hotelDruidCulture.getStoredCulture", key);

    public Task SetLocalAsync(string key, string value)
        => WriteAsync("hotelDruidCulture.setStoredCulture", key, value);

    public Task<string?> GetSessionAsync(string key)
        => ReadAsync("hotelDruidCulture.getStoredSession", key);

    public Task SetSessionAsync(string key, string value)
        => WriteAsync("hotelDruidCulture.setStoredSession", key, value);

    private async Task<string?> ReadAsync(string method, string key)
    {
        try
        {
            return await _jsRuntime.InvokeAsync<string?>(method, key);
        }
        catch (JSException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private async Task WriteAsync(string method, string key, string value)
    {
        try
        {
            await _jsRuntime.InvokeVoidAsync(method, key, value);
        }
        catch (JSException)
        {
            // The desk keeps working when the browser blocks storage.
        }
        catch (InvalidOperationException)
        {
            // JS interop is unavailable during prerender and in some tests.
        }
    }
}
