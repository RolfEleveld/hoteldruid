using HotelDruid.Channels;
using HotelDruid.Pat;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

public sealed class ChannelFeatureSwitch(ISystemConfigurationStore configuration) : IChannelFeatureSwitch
{
    public async Task<bool> AllowedAsync()
    {
        SystemConfiguration? config = await configuration.GetAsync();
        return config?.ChannelManagementAllowed == true;
    }
}

public sealed class ChannelPatSwitch(ISystemConfigurationStore configuration) : IChannelPatSwitch
{
    public async Task<bool> AllowedAsync()
    {
        SystemConfiguration? config = await configuration.GetAsync();
        return config?.PersonalAccessTokensAllowed == true;
    }
}

public sealed class ChannelComponentHost(
    ISystemConfigurationStore configuration,
    ChannelService channels) : IChannelComponentHost
{
    public async Task EnableChannelsAsync()
    {
        var config = await configuration.GetAsync() ?? new SystemConfiguration { Id = "system" };
        if (!config.ChannelManagementAllowed)
        {
            config.ChannelManagementAllowed = true;
            await configuration.SaveAsync(config);
        }

        await channels.EnsureReadyAsync();
    }
}

public static class ChannelHost
{
    public static void Add(IServiceCollection services, string dataRoot)
    {
        services.AddSingleton(new ChannelFileStore(dataRoot));
        services.AddSingleton<IChannelFeatureSwitch, ChannelFeatureSwitch>();
        services.AddSingleton<IChannelPatSwitch, ChannelPatSwitch>();
        services.AddSingleton<StandInConnector>();
        services.AddSingleton<IChannelHotelCatalog, ChannelHotelCatalog>();
        services.AddSingleton<IChannelBookingSink, ChannelBookingSink>();
        services.AddSingleton<ChannelService>();
        services.AddSingleton<IChannelComponentHost, ChannelComponentHost>();
        services.AddSingleton<ChannelComponentService>();
        services.AddSingleton<IMcpToolContributor, ChannelMcpToolContributor>();
    }

    public static bool UsedPat(HttpContext context)
        => context.Items[PatLimits.UsedItem] is true;
}
