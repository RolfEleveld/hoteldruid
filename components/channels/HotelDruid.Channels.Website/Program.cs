using System.Net.Security;
using System.Text.Json;
using HotelDruid.Channels;
using HotelDruid.Channels.Host;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HotelDruid.Channels.Website;

public partial class WebsiteProgram
{
    public static async Task<int> Main(string[] args)
    {
        var command = args.FirstOrDefault(arg => !arg.StartsWith('-')) ?? "serve";
        if (string.Equals(command, "serve", StringComparison.OrdinalIgnoreCase))
            return await ServeAsync(args);
        if (string.Equals(command, "tick", StringComparison.OrdinalIgnoreCase)
            || string.Equals(command, "bridge", StringComparison.OrdinalIgnoreCase))
            return await RunAgentAsync(args, command);
        if (string.Equals(command, "quote", StringComparison.OrdinalIgnoreCase)
            || string.Equals(command, "request", StringComparison.OrdinalIgnoreCase))
            return await PostAsync(args, command);

        Console.Error.WriteLine("Usage: HotelDruid.Channels.Website serve|tick|bridge|quote|request --hosted <url> [--token <web-form>] [--data <folder>] [--url <hotel>]");
        return 2;
    }

    public static WebsiteServeOptions ReadServeOptions(string[] args, IConfiguration? configuration = null)
    {
        var hosted = ReadOption(args, "--hosted")
            ?? Environment.GetEnvironmentVariable("HOTELDRUID_HOSTED_URL")
            ?? configuration?["HostedUrl"]
            ?? "";
        var token = ReadOption(args, "--token")
            ?? Environment.GetEnvironmentVariable("HOTELDRUID_WEBSITE_TOKEN")
            ?? configuration?["WebsiteToken"]
            ?? "";
        var urls = ReadOption(args, "--urls")
            ?? Environment.GetEnvironmentVariable("HOTELDRUID_WEBSITE_URLS")
            ?? configuration?["Urls"]
            ?? "http://127.0.0.1:5088";
        return new WebsiteServeOptions
        {
            HostedUrl = hosted.Trim().TrimEnd('/'),
            Token = token.Trim(),
            Urls = urls.Trim()
        };
    }

    private static async Task<int> ServeAsync(string[] args)
    {
        var app = WebsiteApp.Build(args);
        var options = app.Services.GetRequiredService<WebsiteServeOptions>();
        if (string.IsNullOrWhiteSpace(options.HostedUrl) && options.Handler is null)
        {
            Console.Error.WriteLine("The website widget needs --hosted or HOTELDRUID_HOSTED_URL so it can post to the hosted agent.");
            await app.DisposeAsync();
            return 2;
        }

        if (!string.IsNullOrWhiteSpace(options.Urls))
        {
            foreach (var url in options.Urls.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                app.Urls.Add(url);
        }

        Console.WriteLine("Hotel website widget serving on " + options.Urls + " and posting to " + options.HostedUrl);
        await app.RunAsync();
        return 0;
    }

    private static async Task<int> RunAgentAsync(string[] args, string command)
    {
        var dataRoot = ReadOption(args, "--data")
            ?? Environment.GetEnvironmentVariable("HOTELDRUID_DATAROOT")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "HotelDruid", "data");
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
            Console.WriteLine($"Website widget agent tick ok. Deliveries: {result.Deliveries}.");
            return 0;
        }

        if (string.Equals(result.Error, "feature-off", StringComparison.OrdinalIgnoreCase)
            || string.Equals(result.Result, "feature-off", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("Channel management is off. The website widget tick did nothing.");
            return 0;
        }

        Console.Error.WriteLine("Website widget agent tick failed: " + (result.Error ?? result.Result));
        return 1;
    }

    private static async Task<int> RunBridgeAsync(ChannelAgentClient client, ChannelFileStore store, ChannelAgentSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.HostedUrl))
        {
            Console.Error.WriteLine("Hosted bridge needs --hosted or HostedUrl. Local tick stays available.");
            return 2;
        }

        var token = await client.ReadHostedTokenAsync(settings);
        if (string.IsNullOrWhiteSpace(token))
        {
            Console.Error.WriteLine("Hosted hotel token file is missing.");
            return 2;
        }

        Console.WriteLine("Website widget hosted bridge connecting to " + settings.HostedUrl);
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

    private static async Task<int> PostAsync(string[] args, string command)
    {
        var options = ReadServeOptions(args);
        if (string.IsNullOrWhiteSpace(options.HostedUrl))
        {
            Console.Error.WriteLine("Posting to the hosted agent needs --hosted or HOTELDRUID_HOSTED_URL.");
            return 2;
        }

        using var client = new WebsiteHostClient(options);
        if (string.Equals(command, "quote", StringComparison.OrdinalIgnoreCase))
        {
            var arrival = ReadOption(args, "--arrival") ?? ReadOption(args, "--checkin") ?? "";
            var departure = ReadOption(args, "--departure") ?? ReadOption(args, "--checkout") ?? "";
            var guests = ReadOption(args, "--guests") ?? ReadOption(args, "--adults") ?? "1";
            var query = $"arrival={Uri.EscapeDataString(arrival)}&departure={Uri.EscapeDataString(departure)}&guests={Uri.EscapeDataString(guests)}";
            var offer = ReadOption(args, "--offer");
            if (!string.IsNullOrWhiteSpace(offer))
                query += "&offerId=" + Uri.EscapeDataString(offer);
            var (status, body, _) = await client.QuoteAsync(query, null);
            Console.WriteLine(body);
            return status is >= 200 and < 300 ? 0 : 1;
        }

        var payloadPath = ReadOption(args, "--body");
        string json;
        if (!string.IsNullOrWhiteSpace(payloadPath))
            json = await File.ReadAllTextAsync(payloadPath);
        else
            json = await Console.In.ReadToEndAsync();
        if (string.IsNullOrWhiteSpace(json))
        {
            Console.Error.WriteLine("A stay request needs JSON on stdin or --body <file>.");
            return 2;
        }

        try
        {
            JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            Console.Error.WriteLine("The stay request body is not JSON.");
            return 2;
        }

        var posted = await client.RequestAsync(json, null);
        Console.WriteLine(posted.Body);
        return posted.Status is >= 200 and < 300 ? 0 : 1;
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
