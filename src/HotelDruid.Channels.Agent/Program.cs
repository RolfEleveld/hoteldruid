using System.Net.Security;
using HotelDruid.Channels;

namespace HotelDruid.Channels.Agent;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var dataRoot = ReadOption(args, "--data")
            ?? Environment.GetEnvironmentVariable("HOTELDRUID_DATAROOT")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HotelDruid", "data");
        var command = args.FirstOrDefault(arg => !arg.StartsWith('-')) ?? "tick";
        if (!string.Equals(command, "tick", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(command, "bridge", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine("Usage: HotelDruid.Channels.Agent tick|bridge --data <folder> [--url <hotel>] [--hosted <url>]");
            return 2;
        }

        var store = new ChannelFileStore(dataRoot);
        var settings = await store.GetAsync<ChannelAgentSettings>(ChannelLimits.AgentCollection, ChannelLimits.AgentSettingsKey)
            ?? new ChannelAgentSettings();
        var url = ReadOption(args, "--url");
        if (!string.IsNullOrWhiteSpace(url))
            settings.HotelUrl = url.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(settings.HotelUrl))
            settings.HotelUrl = ChannelLimits.DefaultHotelUrl;
        if (string.IsNullOrWhiteSpace(settings.AuthMode))
            settings.AuthMode = ChannelLimits.AuthServiceAccount;
        var hosted = ReadOption(args, "--hosted")
            ?? Environment.GetEnvironmentVariable("HOTELDRUID_HOSTED_URL")
            ?? settings.HostedUrl;
        if (!string.IsNullOrWhiteSpace(hosted))
            settings.HostedUrl = hosted.Trim().TrimEnd('/');
        var hostedTokenPath = ReadOption(args, "--hosted-token");
        if (!string.IsNullOrWhiteSpace(hostedTokenPath))
            settings.HostedTokenPath = hostedTokenPath;

        using var http = new HttpClient(new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (message, _, _, errors) =>
            {
                if (errors == SslPolicyErrors.None)
                    return true;
                var host = message.RequestUri?.Host;
                return host is "localhost" or "127.0.0.1";
            }
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        var client = new ChannelAgentClient(http, store);

        if (string.Equals(command, "bridge", StringComparison.OrdinalIgnoreCase))
            return await RunBridgeAsync(client, store, settings);

        var result = await client.TickAsync(settings);
        if (result.Ok)
        {
            Console.WriteLine($"Channel agent tick ok. Deliveries: {result.Deliveries}.");
            return 0;
        }

        if (string.Equals(result.Error, "feature-off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(result.Result, "feature-off", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Channel management is off. The agent tick did nothing.");
            return 0;
        }

        Console.Error.WriteLine("Channel agent tick failed: " + (result.Error ?? result.Result));
        return 1;
    }

    private static async Task<int> RunBridgeAsync(ChannelAgentClient client, ChannelFileStore store, ChannelAgentSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.HostedUrl))
        {
            Console.Error.WriteLine("Hosted bridge needs --hosted or HostedUrl. Local tick stays the default.");
            return 2;
        }

        var token = await client.ReadHostedTokenAsync(settings);
        if (string.IsNullOrWhiteSpace(token))
        {
            Console.Error.WriteLine("Hosted hotel token file is missing.");
            return 2;
        }

        Console.WriteLine("Channel agent hosted bridge connecting to " + settings.HostedUrl);
        var bridge = new ChannelHostedBridge(client, store, settings, settings.HostedUrl, token);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, eventArgs) =>
        {
            eventArgs.Cancel = true;
            stop.Cancel();
        };
        await bridge.RunAsync(stop.Token);
        return 0;
    }

    private static string? ReadOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
