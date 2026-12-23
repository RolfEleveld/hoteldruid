using System.Text.Json;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services.Link;

public sealed class LinkSettingsStore
{
    private readonly string _path;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private LinkSettings? _cache;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    public LinkSettingsStore(string dataRoot)
    {
        _path = Path.Combine(dataRoot, "link", "settings.json");
    }

    public async Task<LinkSettings> ReadAsync()
    {
        if (_cache is not null)
            return Clone(_cache);

        await _gate.WaitAsync();
        try
        {
            if (_cache is not null)
                return Clone(_cache);
            if (!File.Exists(_path))
            {
                _cache = new LinkSettings();
                return Clone(_cache);
            }

            var json = await File.ReadAllTextAsync(_path);
            _cache = JsonSerializer.Deserialize<LinkSettings>(json, Json) ?? new LinkSettings();
            Normalize(_cache);
            return Clone(_cache);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LinkSettings> WriteAsync(LinkSettings settings)
    {
        Normalize(settings);
        if (settings.Enabled)
        {
            if (settings.Role is not ("publisher" or "subscriber"))
                throw new InvalidOperationException("Choose publisher or subscriber.");
            if (string.IsNullOrWhiteSpace(settings.Token))
                throw new InvalidOperationException("The link needs a shared secret.");
            if (settings.Role == "subscriber" && string.IsNullOrWhiteSpace(settings.PublisherUrl))
                throw new InvalidOperationException("A subscriber needs the publisher address.");
        }

        if (string.IsNullOrWhiteSpace(settings.NodeId))
            settings.NodeId = Guid.NewGuid().ToString("N");

        await _gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var json = JsonSerializer.Serialize(settings, Json);
            var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, json);
                File.Move(temp, _path, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            _cache = Clone(settings);
            return Clone(_cache);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static void Normalize(LinkSettings settings)
    {
        settings.Role = (settings.Role ?? "off").Trim().ToLowerInvariant();
        if (settings.Role is not ("off" or "publisher" or "subscriber"))
            settings.Role = "off";
        settings.NodeId = (settings.NodeId ?? "").Trim();
        settings.PublisherUrl = (settings.PublisherUrl ?? "").Trim().TrimEnd('/');
        settings.Token ??= "";
        settings.Houses = (settings.Houses ?? new List<string>())
            .Select(house => house.Trim())
            .Where(house => house.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        settings.AckTimeoutSeconds = Math.Clamp(settings.AckTimeoutSeconds, 1, 3600);
        settings.PollSeconds = Math.Clamp(settings.PollSeconds, 1, 3600);
        settings.AliveWindowSeconds = Math.Clamp(settings.AliveWindowSeconds, 5, 86400);
        if (settings.Role != "subscriber")
        {
            settings.SendHistory = false;
            settings.Standby = false;
            settings.View = "full";
        }
        else if (settings.Standby)
        {
            settings.SendHistory = false;
            settings.View = "full";
            settings.Houses = new List<string>();
        }
        settings.View = (settings.View ?? "full").Trim().ToLowerInvariant();
        if (settings.View is not ("full" or "phone"))
            settings.View = "full";
    }

    private static LinkSettings Clone(LinkSettings settings) => new()
    {
        Enabled = settings.Enabled,
        Role = settings.Role,
        NodeId = settings.NodeId,
        PublisherUrl = settings.PublisherUrl,
        Token = settings.Token,
        Houses = settings.Houses.ToList(),
        AckTimeoutSeconds = settings.AckTimeoutSeconds,
        PollSeconds = settings.PollSeconds,
        AliveWindowSeconds = settings.AliveWindowSeconds,
        SendHistory = settings.SendHistory,
        View = settings.View,
        Standby = settings.Standby
    };
}
