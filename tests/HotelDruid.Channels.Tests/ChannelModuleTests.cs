using HotelDruid.Channels;
using HotelDruid.Pat;
using HotelDruid.Shared;

namespace HotelDruid.Channels.Tests;

public class ChannelModuleTests
{
    [Fact]
    public async Task Store_keeps_one_file_per_channel()
    {
        var root = NewRoot();
        try
        {
            var store = new ChannelFileStore(root);
            await store.SaveAsync(ChannelLimits.ChannelsCollection, "stand-in", new ChannelRecord
            {
                Id = "stand-in",
                Name = "Stand-in",
                Connector = ChannelLimits.StandInConnector,
                CreatedAt = DateTimeOffset.UtcNow
            });
            Assert.True(File.Exists(Path.Combine(root, "collections", "channels", "stand-in.json")));
            var loaded = await store.GetAsync<ChannelRecord>(ChannelLimits.ChannelsCollection, "stand-in");
            Assert.Equal("Stand-in", loaded!.Name);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Feature_off_refuses_setup_and_tick()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, allowed: false, patAllowed: false);
            await service.EnsureReadyAsync();
            Assert.False(File.Exists(Path.Combine(root, "collections", "channel_keys", "hotel.json")));
            var tick = await service.TickAsync(ChannelLimits.AuthServiceAccount);
            Assert.False(tick.Ok);
            Assert.Equal("feature-off", tick.Error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Enabling_creates_the_hotel_key_and_the_stand_in_channel()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, allowed: true, patAllowed: false);
            await service.EnsureReadyAsync();
            var key = await service.Store.GetAsync<ChannelHotelKey>(ChannelLimits.KeysCollection, ChannelLimits.HotelKeyId);
            Assert.NotNull(key);
            Assert.Contains("BEGIN PUBLIC KEY", key!.PublicKeyPem);
            Assert.Contains("BEGIN PRIVATE KEY", key.PrivateKeyPem);
            var status = await service.StatusAsync();
            Assert.True(status.Allowed);
            Assert.Contains(status.Channels, row => row.Id == ChannelLimits.StandInChannelId);
            var publicKey = await service.PublicKeyAsync();
            Assert.Equal(key.PublicKeyPem, publicKey!.PublicKeyPem);
            Assert.DoesNotContain("PRIVATE", publicKey.PublicKeyPem);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Stand_in_request_is_delivered_on_tick()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, allowed: true, patAllowed: false);
            var (queued, error) = await service.QueueStandInAsync(new StandInRequest
            {
                LastName = "Rossi",
                Arrival = "2027-06-01",
                Departure = "2027-06-03"
            });
            Assert.Null(error);
            Assert.Equal("queued", queued!.Status);

            var tick = await service.TickAsync(ChannelLimits.AuthServiceAccount);
            Assert.True(tick.Ok);
            Assert.Equal(1, tick.Deliveries);

            var deliveries = await service.ListDeliveriesAsync();
            Assert.Single(deliveries);
            Assert.Equal("Rossi", deliveries[0].LastName);
            Assert.Equal("conflict", deliveries[0].Status);

            var second = await service.TickAsync(ChannelLimits.AuthServiceAccount);
            Assert.True(second.Ok);
            Assert.Equal(0, second.Deliveries);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Pat_mode_is_refused_when_pats_are_off()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, allowed: true, patAllowed: false);
            var (saved, error) = await service.SaveSettingsAsync(new ChannelAgentSettings
            {
                AuthMode = ChannelLimits.AuthPat
            });
            Assert.Null(saved);
            Assert.Equal("pat-off", error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Tick_refuses_the_wrong_auth_mode()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, allowed: true, patAllowed: true);
            var tick = await service.TickAsync(ChannelLimits.AuthPat);
            Assert.False(tick.Ok);
            Assert.Equal("auth-mismatch", tick.Error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Pat_file_is_stored_without_world_read_on_unix()
    {
        var root = NewRoot();
        try
        {
            var store = new ChannelFileStore(root);
            await store.WritePatFileAsync("hdpat_secret");
            Assert.True(store.PatFilePresent(null));
            Assert.Equal("hdpat_secret", await store.ReadPatFileAsync());
            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(store.DefaultPatPath);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Agent_pat_header_uses_an_empty_username()
    {
        var header = ChannelAgentClient.Basic("hdpat_abc");
        Assert.Equal("Basic", header.Scheme);
        var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(header.Parameter!));
        Assert.Equal(":hdpat_abc", decoded);
        Assert.Equal(PatCredential.BasicHeader("hdpat_abc"), "Basic " + header.Parameter);
    }

    [Fact]
    public void Administrator_may_use_channel_scopes_and_clerk_may_not()
    {
        var admin = PatScopes.AllowedFor([DeskAccess.Administrator]);
        Assert.Contains("channels:read", admin);
        Assert.Contains("channels:write", admin);
        var clerk = PatScopes.AllowedFor([DeskAccess.Clerk]);
        Assert.DoesNotContain("channels:read", clerk);
        Assert.True(PatScopes.AllowsRequest(["channels:read"], "/api/channels/status", "GET"));
        Assert.False(PatScopes.AllowsRequest(["channels:read"], "/api/channels/agent/tick", "POST"));
        Assert.True(PatScopes.AllowsRequest(["channels:write"], "/api/channels/agent/tick", "POST"));
        Assert.Equal("channels", PatScopes.AreaOf("/api/channels/agent/tick"));
    }

    [Fact]
    public async Task Known_ota_connectors_are_accepted_and_unknown_connectors_are_refused()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, allowed: true, patAllowed: false);
            var booking = await service.SaveChannelAsync(new ChannelRecord
            {
                Name = "Booking",
                Connector = "booking.com",
                Enabled = true
            });
            Assert.Null(booking.Error);
            Assert.Equal(ChannelLimits.BookingConnector, booking.Channel!.Connector);
            var expedia = await service.SaveChannelAsync(new ChannelRecord
            {
                Name = "Expedia",
                Connector = "expedia",
                Enabled = true
            });
            Assert.Null(expedia.Error);
            Assert.Equal(ChannelLimits.ExpediaConnector, expedia.Channel!.Connector);
            var website = await service.SaveChannelAsync(new ChannelRecord
            {
                Name = "Hotel website",
                Connector = "website",
                Enabled = true
            });
            Assert.Null(website.Error);
            Assert.Equal(ChannelLimits.WebsiteConnector, website.Channel!.Connector);
            var unknown = await service.SaveChannelAsync(new ChannelRecord
            {
                Name = "Other",
                Connector = "not-a-channel",
                Enabled = true
            });
            Assert.Null(unknown.Channel);
            Assert.Equal("connector-unknown", unknown.Error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static ChannelService Service(string root, bool allowed, bool patAllowed)
    {
        var store = new ChannelFileStore(root);
        return new ChannelService(store, new FixedSwitch(allowed), new FixedPatSwitch(patAllowed), new StandInConnector(store), new EmptyChannelHotelCatalog(), NullChannelBookingSink.Instance);
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "channels-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void TryDelete(string root)
    {
        try { Directory.Delete(root, recursive: true); } catch { }
    }

    private sealed class FixedSwitch(bool allowed) : IChannelFeatureSwitch
    {
        public Task<bool> AllowedAsync() => Task.FromResult(allowed);
    }

    private sealed class FixedPatSwitch(bool allowed) : IChannelPatSwitch
    {
        public Task<bool> AllowedAsync() => Task.FromResult(allowed);
    }
}
