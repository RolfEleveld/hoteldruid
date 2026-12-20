using System.Text.Json;

namespace HotelDruid.Client.Services;

public sealed class DeskProfilePreferences
{
    public string? DefaultBuilding { get; set; }
}

public sealed class CalendarSessionPreferences
{
    public int Year { get; set; }
    public int Month { get; set; }
    public List<string> Buildings { get; set; } = new();
}

public interface IDeskPreferenceStore
{
    Task<DeskProfilePreferences> LoadProfileAsync();
    Task SaveProfileAsync(DeskProfilePreferences preferences);
    Task<CalendarSessionPreferences?> LoadCalendarSessionAsync();
    Task SaveCalendarSessionAsync(CalendarSessionPreferences preferences);
}

public sealed class DeskPreferenceStore : IDeskPreferenceStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly IBrowserStorage _storage;
    private readonly IDeskUserService _deskUser;

    public DeskPreferenceStore(IBrowserStorage storage, IDeskUserService deskUser)
    {
        _storage = storage;
        _deskUser = deskUser;
    }

    public async Task<DeskProfilePreferences> LoadProfileAsync()
    {
        var json = await _storage.GetLocalAsync(ProfileKey());
        if (string.IsNullOrWhiteSpace(json))
        {
            return new DeskProfilePreferences();
        }

        try
        {
            return JsonSerializer.Deserialize<DeskProfilePreferences>(json, Json) ?? new DeskProfilePreferences();
        }
        catch (JsonException)
        {
            return new DeskProfilePreferences();
        }
    }

    public Task SaveProfileAsync(DeskProfilePreferences preferences)
        => _storage.SetLocalAsync(ProfileKey(), JsonSerializer.Serialize(preferences, Json));

    public async Task<CalendarSessionPreferences?> LoadCalendarSessionAsync()
    {
        var json = await _storage.GetSessionAsync(CalendarKey());
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<CalendarSessionPreferences>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public Task SaveCalendarSessionAsync(CalendarSessionPreferences preferences)
        => _storage.SetSessionAsync(CalendarKey(), JsonSerializer.Serialize(preferences, Json));

    private string ProfileKey() => ScopedKey("hoteldruid.profile");

    private string CalendarKey() => ScopedKey("hoteldruid.calendar.session");

    private string ScopedKey(string prefix)
    {
        var user = _deskUser.Name?.Trim();
        return string.IsNullOrWhiteSpace(user)
            ? prefix
            : prefix + "." + user.ToLowerInvariant();
    }
}
