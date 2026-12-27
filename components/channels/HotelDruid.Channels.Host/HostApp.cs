namespace HotelDruid.Channels.Host;

public static class HostApp
{
    public static WebApplication Build(string[] args, HostOptions? options = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        options ??= HostOptions.FromEnvironment(
            ReadOption(args, "--data"),
            ReadOption(args, "--admin-token"),
            builder.Configuration);
        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(new HostFileStore(options.DataRoot));
        builder.Services.AddSingleton<HostTokenService>();
        builder.Services.AddHttpClient(HostGoogleAri.ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddHttpClient(HostBookingCom.ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddHttpClient(HostExpedia.ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddHttpClient(HostAirbnb.ClientName, client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        builder.Services.AddSingleton<HostGoogleAri>();
        builder.Services.AddSingleton<HostBookingCom>();
        builder.Services.AddSingleton<HostExpedia>();
        builder.Services.AddSingleton<HostAirbnb>();
        builder.Services.AddSingleton<HostWebsite>();
        builder.Services.AddSingleton<HostCustomApi>();
        builder.Services.AddSingleton<HostRuntime>();
        builder.Services.AddHostedService<HostBookingWorker>();

        var app = builder.Build();
        app.UseWebSockets();
        app.Use(async (context, next) =>
        {
            HostCors.Apply(context, options);
            if (HttpMethods.IsOptions(context.Request.Method))
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }

            await next();
        });
        HostEndpoints.Map(app);
        return app;
    }

    public static string? ReadOption(string[] args, string name)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                return args[i + 1];
        }
        return null;
    }
}
