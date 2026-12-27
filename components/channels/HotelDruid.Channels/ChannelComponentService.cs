namespace HotelDruid.Channels;

/// <summary>
/// Adds channel components. A component that is already present is left as it is.
/// </summary>
public sealed class ChannelComponentService
{
    private readonly ChannelFileStore _store;
    private readonly ChannelService _channels;
    private readonly IChannelComponentHost _host;

    public ChannelComponentService(ChannelFileStore store, ChannelService channels, IChannelComponentHost host)
    {
        _store = store;
        _channels = channels;
        _host = host;
    }

    public async Task<ChannelComponentCatalogView> CatalogAsync()
    {
        var installed = await InstalledAsync();
        return new ChannelComponentCatalogView
        {
            Installed = installed,
            Components = ChannelComponentCatalog.All.Select(row => View(row, installed)).ToList(),
            Recipes = ChannelComponentCatalog.Recipes.ToDictionary(
                row => row.Key,
                row => row.Value.ToList(),
                StringComparer.OrdinalIgnoreCase)
        };
    }

    public async Task<(ChannelComponentAddResult? Result, string? Error)> AddAsync(string id)
    {
        var component = ChannelComponentCatalog.Find(id);
        if (component is null)
            return (null, "component-unknown");
        if (!component.HotelInstallable)
            return (null, "component-hotel-owned");

        var added = new List<string>();
        var already = new List<string>();
        await AddTreeAsync(component.Id, added, already);
        if (added.Contains(ChannelComponentIds.Channels, StringComparer.OrdinalIgnoreCase)
            || already.Contains(ChannelComponentIds.Channels, StringComparer.OrdinalIgnoreCase))
            await _host.EnableChannelsAsync();

        return (new ChannelComponentAddResult
        {
            Id = component.Id,
            Added = added,
            AlreadyPresent = already,
            Installed = await InstalledAsync()
        }, null);
    }

    public async Task<(ChannelComponentAddResult? Result, string? Error)> AddRecipeAsync(string recipe)
    {
        if (!ChannelComponentCatalog.Recipes.TryGetValue(recipe.Trim(), out var ids))
            return (null, "recipe-unknown");

        var added = new List<string>();
        var already = new List<string>();
        foreach (var id in ids)
            await AddTreeAsync(id, added, already);

        await _host.EnableChannelsAsync();
        var channel = await EnsureChannelAsync(recipe.Trim());
        return (new ChannelComponentAddResult
        {
            Id = recipe.Trim(),
            Added = added,
            AlreadyPresent = already,
            Installed = await InstalledAsync(),
            Channel = channel
        }, null);
    }

    private async Task AddTreeAsync(string id, List<string> added, List<string> already)
    {
        var component = ChannelComponentCatalog.Find(id);
        if (component is null || !component.HotelInstallable)
            return;

        foreach (var dependency in component.DependsOn)
            await AddTreeAsync(dependency, added, already);

        var installed = await InstalledAsync();
        if (installed.Contains(component.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (!already.Contains(component.Id, StringComparer.OrdinalIgnoreCase))
                already.Add(component.Id);
            return;
        }

        installed.Add(component.Id);
        await SaveInstalledAsync(installed);
        if (!added.Contains(component.Id, StringComparer.OrdinalIgnoreCase))
            added.Add(component.Id);
    }

    private async Task<ChannelRecord?> EnsureChannelAsync(string recipe)
    {
        var connector = recipe.Equals(ChannelComponentRecipes.StandIn, StringComparison.OrdinalIgnoreCase)
            ? ChannelLimits.StandInConnector
            : ChannelHorizonStandards.NormalizeConnector(recipe);
        var id = connector.Equals(ChannelLimits.StandInConnector, StringComparison.OrdinalIgnoreCase)
            ? ChannelLimits.StandInChannelId
            : connector.Equals(ChannelLimits.WebsiteConnector, StringComparison.OrdinalIgnoreCase)
                ? ChannelLimits.WebsiteChannelId
                : connector;
        var existing = await _channels.StatusAsync();
        var found = existing.Channels.FirstOrDefault(row =>
            string.Equals(row.Id, id, StringComparison.OrdinalIgnoreCase)
            || string.Equals(row.Connector, connector, StringComparison.OrdinalIgnoreCase));
        if (found is not null)
            return found;

        var (channel, _) = await _channels.SaveChannelAsync(new ChannelRecord
        {
            Id = id,
            Name = ChannelName(connector),
            Connector = connector,
            Enabled = true,
            NeedsApproval = true
        });
        return channel;
    }

    private async Task<List<string>> InstalledAsync()
    {
        var state = await _store.GetAsync<ChannelComponentState>(ChannelComponentCatalog.Collection, ChannelComponentCatalog.StateKey);
        return state?.Installed
            .Where(id => ChannelComponentCatalog.Find(id) is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList()
            ?? [];
    }

    private Task SaveInstalledAsync(List<string> installed)
        => _store.SaveAsync(ChannelComponentCatalog.Collection, ChannelComponentCatalog.StateKey, new ChannelComponentState
        {
            Id = ChannelComponentCatalog.StateKey,
            Installed = installed,
            UpdatedAt = DateTimeOffset.UtcNow
        });

    private static ChannelComponentView View(ChannelComponent row, List<string> installed) => new()
    {
        Id = row.Id,
        Name = row.Name,
        Role = row.Role,
        Project = row.Project,
        Kind = row.Kind,
        DependsOn = [.. row.DependsOn],
        Installed = installed.Contains(row.Id, StringComparer.OrdinalIgnoreCase),
        HotelInstallable = row.HotelInstallable,
        Tested = row.Tested,
        Notes = row.Notes
    };

    private static string ChannelName(string connector) => connector switch
    {
        ChannelLimits.BookingConnector => "Booking.com",
        ChannelLimits.GoogleConnector => "Google Hotels",
        ChannelLimits.ExpediaConnector => "Expedia",
        ChannelLimits.AirbnbConnector => "Airbnb",
        ChannelLimits.WebsiteConnector => "Hotel website",
        ChannelLimits.CustomConnector => "Custom",
        _ => "Stand-in"
    };
}
