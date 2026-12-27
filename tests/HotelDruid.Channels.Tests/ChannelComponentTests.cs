namespace HotelDruid.Channels.Tests;

public class ChannelComponentTests
{
    [Fact]
    public async Task Adding_booking_com_adds_missing_components_and_skips_ones_already_present()
    {
        var root = Path.Combine(Path.GetTempPath(), "channel-components-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new ChannelFileStore(root);
            var host = new MemoryComponentHost();
            var channels = new ChannelService(
                store,
                new AlwaysOn(),
                new AlwaysOn(),
                new StandInConnector(store),
                new EmptyChannelHotelCatalog(),
                NullChannelBookingSink.Instance);
            var components = new ChannelComponentService(store, channels, host);

            var first = await components.AddRecipeAsync("booking.com");
            Assert.Null(first.Error);
            Assert.Contains("channels", first.Result!.Added);
            Assert.Contains("booking-com", first.Result.Added);
            Assert.Contains("ota-xml", first.Result.Added);
            Assert.Contains("tls", first.Result.Added);
            Assert.Equal("booking.com", first.Result.Channel!.Connector);
            Assert.True(host.Enabled);

            var second = await components.AddRecipeAsync("google");
            Assert.Null(second.Error);
            Assert.Contains("google", second.Result!.Added);
            Assert.Contains("channels", second.Result.AlreadyPresent);
            Assert.Contains("hosted-connectivity", second.Result.AlreadyPresent);
            Assert.DoesNotContain("channels", second.Result.Added);

            var catalog = await components.CatalogAsync();
            Assert.Contains("booking-com", catalog.Installed);
            Assert.Contains("google", catalog.Installed);
            Assert.Contains("tls", first.Result.Added);
            Assert.Contains("secure-storage", first.Result.Added);
            Assert.Contains(catalog.Components, row => row.Id == "tls" && row.Kind == "extension" && row.Tested);

            var website = await components.AddRecipeAsync("website");
            Assert.Null(website.Error);
            Assert.Contains("website", website.Result!.Added);
            Assert.Equal("website", website.Result.Channel!.Connector);
            Assert.Equal("website", website.Result.Channel.Id);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    private sealed class MemoryComponentHost : IChannelComponentHost
    {
        public bool Enabled { get; private set; }
        public Task EnableChannelsAsync()
        {
            Enabled = true;
            return Task.CompletedTask;
        }
    }

    private sealed class AlwaysOn : IChannelFeatureSwitch, IChannelPatSwitch
    {
        public Task<bool> AllowedAsync() => Task.FromResult(true);
    }
}
