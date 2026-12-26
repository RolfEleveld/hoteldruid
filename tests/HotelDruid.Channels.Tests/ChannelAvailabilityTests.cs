using HotelDruid.Channels;

namespace HotelDruid.Channels.Tests;

public class ChannelAvailabilityTests
{
    [Fact]
    public void Departure_morning_is_free_and_blocked_rooms_are_not_sold()
    {
        var stay = new ChannelStayInfo
        {
            RoomId = "r1",
            Arrival = new DateOnly(2027, 6, 1),
            Departure = new DateOnly(2027, 6, 3)
        };
        Assert.True(ChannelAvailability.OccupiesNight(stay, new DateOnly(2027, 6, 1)));
        Assert.True(ChannelAvailability.OccupiesNight(stay, new DateOnly(2027, 6, 2)));
        Assert.False(ChannelAvailability.OccupiesNight(stay, new DateOnly(2027, 6, 3)));

        Assert.True(ChannelAvailability.RoomSellable(new ChannelRoomInfo { Id = "r1", Condition = "clean" }));
        Assert.False(ChannelAvailability.RoomSellable(new ChannelRoomInfo { Id = "r1", Condition = "maintenance" }));
        Assert.False(ChannelAvailability.RoomSellable(new ChannelRoomInfo { Id = "r1", Condition = "blocked" }));
        Assert.Equal(0, ChannelAvailability.Published(2, closed: true, allotment: null));
        Assert.Equal(1, ChannelAvailability.Published(2, closed: false, allotment: 1));
        Assert.Equal(2, ChannelAvailability.Published(2, closed: false, allotment: null));
    }

    [Fact]
    public async Task Set_is_one_file_and_refuses_a_weekly_offer_path()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            var service = await ReadyAsync(root, catalog);
            var offer = await DailyOfferAsync(service);

            var weekly = await service.SaveOfferAsync(new ChannelOffer
            {
                Name = "Week",
                RoomTypeId = offer.RoomTypeId,
                TariffId = "week",
                Enabled = true
            });
            Assert.Equal("tariff-daily-only", weekly.Error);

            var saved = await service.SaveSetAsync(new ChannelSet
            {
                Name = "Stand-in rack",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [offer.Id],
                Enabled = true
            });
            Assert.Null(saved.Error);
            Assert.True(File.Exists(Path.Combine(root, "collections", "channel_sets", saved.Set!.Id + ".json")));

            var listed = await service.ListSetsAsync();
            Assert.Single(listed);
            Assert.Equal([offer.Id], listed[0].OfferIds);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Set_requires_a_channel_and_daily_offers()
    {
        var root = NewRoot();
        try
        {
            var service = await ReadyAsync(root, Catalog());
            var blank = await service.SaveSetAsync(new ChannelSet { Name = "  ", ChannelId = ChannelLimits.StandInChannelId, OfferIds = ["x"] });
            Assert.Equal("name-required", blank.Error);

            var missingChannel = await service.SaveSetAsync(new ChannelSet { Name = "Set", ChannelId = "no-such", OfferIds = ["x"] });
            Assert.Equal("channel-missing", missingChannel.Error);

            var noOffers = await service.SaveSetAsync(new ChannelSet { Name = "Set", ChannelId = ChannelLimits.StandInChannelId });
            Assert.Equal("offers-required", noOffers.Error);

            var missingOffer = await service.SaveSetAsync(new ChannelSet
            {
                Name = "Set",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = ["no-such"]
            });
            Assert.Equal("offer-missing", missingOffer.Error);

            var badAllotment = await service.SaveSetAsync(new ChannelSet
            {
                Name = "Set",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [(await DailyOfferAsync(service)).Id],
                Allotment = 0
            });
            Assert.Equal("allotment-invalid", badAllotment.Error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Offer_in_a_set_cannot_be_deleted()
    {
        var root = NewRoot();
        try
        {
            var service = await ReadyAsync(root, Catalog());
            var offer = await DailyOfferAsync(service);
            var set = await service.SaveSetAsync(new ChannelSet
            {
                Name = "Stand-in rack",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [offer.Id],
                Enabled = true
            });
            Assert.Null(set.Error);

            var deleted = await service.DeleteOfferAsync(offer.Id);
            Assert.Equal("offer-in-use", deleted.Error);

            var removed = await service.DeleteSetAsync(set.Set!.Id);
            Assert.True(removed.Ok);
            deleted = await service.DeleteOfferAsync(offer.Id);
            Assert.True(deleted.Ok);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Availability_counts_free_rooms_and_applies_allotment_and_stop_sell()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            catalog.Stays.Add(new ChannelStayInfo
            {
                RoomId = "r1",
                Arrival = new DateOnly(2027, 6, 1),
                Departure = new DateOnly(2027, 6, 3)
            });
            var service = await ReadyAsync(root, catalog);
            var offer = await DailyOfferAsync(service);
            var set = await service.SaveSetAsync(new ChannelSet
            {
                Name = "Stand-in rack",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [offer.Id],
                Enabled = true,
                Allotment = 1
            });
            Assert.Null(set.Error);

            var open = await service.AvailabilityAsync(ChannelLimits.StandInChannelId, "2027-06-01", "2027-06-04");
            Assert.Null(open.Error);
            var nights = open.Result!.Sets.Single().Offers.Single().Nights;
            Assert.Equal(3, nights.Count);
            Assert.Equal(1, nights[0].FreeRooms);
            Assert.Equal(1, nights[0].Published);
            Assert.Equal(1, nights[1].FreeRooms);
            Assert.Equal(2, nights[2].FreeRooms);
            Assert.Equal(1, nights[2].Published);

            var closed = await service.SaveSetAsync(new ChannelSet
            {
                Id = set.Set!.Id,
                Name = "Stand-in rack",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [offer.Id],
                Enabled = true,
                Closed = true,
                Allotment = 1
            });
            Assert.Null(closed.Error);
            var stopped = await service.AvailabilityAsync(ChannelLimits.StandInChannelId, "2027-06-03", "2027-06-04");
            Assert.Equal(0, stopped.Result!.Sets.Single().Offers.Single().Nights.Single().Published);
            Assert.Equal(2, stopped.Result.Sets.Single().Offers.Single().Nights.Single().FreeRooms);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Maintenance_and_disabled_sets_drop_out_of_availability()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            catalog.Rooms[0].Condition = "maintenance";
            var service = await ReadyAsync(root, catalog);
            var offer = await DailyOfferAsync(service);
            await service.SaveSetAsync(new ChannelSet
            {
                Name = "Open",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [offer.Id],
                Enabled = true
            });
            await service.SaveSetAsync(new ChannelSet
            {
                Name = "Off",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [offer.Id],
                Enabled = false
            });

            var result = await service.AvailabilityAsync(null, "2027-06-01", "2027-06-02");
            Assert.Null(result.Error);
            Assert.Single(result.Result!.Sets);
            Assert.Equal(1, result.Result.Sets[0].Offers.Single().Nights.Single().FreeRooms);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Feature_off_and_bad_dates_refuse_availability()
    {
        var root = NewRoot();
        try
        {
            var off = Service(root, Catalog(), allowed: false);
            var refused = await off.AvailabilityAsync(null, "2027-06-01", "2027-06-02");
            Assert.Equal("feature-off", refused.Error);
            var sets = await off.ListSetsAsync();
            Assert.Empty(sets);

            var service = await ReadyAsync(root, Catalog());
            Assert.Equal("dates-required", (await service.AvailabilityAsync(null, null, "2027-06-02")).Error);
            Assert.Equal("dates-invalid", (await service.AvailabilityAsync(null, "2027-06-02", "2027-06-02")).Error);
            Assert.Equal("dates-too-long", (await service.AvailabilityAsync(null, "2027-01-01", "2029-01-03")).Error);
            var year = await service.AvailabilityAsync(null, "2027-01-01", "2028-01-02");
            Assert.Null(year.Error);
            Assert.Equal("channel-missing", (await service.AvailabilityAsync("no-such", "2027-06-01", "2027-06-02")).Error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Tick_writes_an_availability_snapshot_per_channel()
    {
        var root = NewRoot();
        try
        {
            var service = await ReadyAsync(root, Catalog());
            var offer = await DailyOfferAsync(service);
            await service.SaveSetAsync(new ChannelSet
            {
                Name = "Stand-in rack",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [offer.Id],
                Enabled = true
            });

            var tick = await service.TickAsync(ChannelLimits.AuthServiceAccount);
            Assert.True(tick.Ok);
            Assert.True(File.Exists(Path.Combine(root, "collections", "channel_availability", ChannelLimits.StandInChannelId + ".json")));

            var snapshots = await service.ListAvailabilitySnapshotsAsync();
            Assert.Single(snapshots);
            Assert.Equal(ChannelLimits.StandInChannelId, snapshots[0].ChannelId);
            Assert.NotEmpty(snapshots[0].Sets);

            var work = await service.WorkAsync();
            Assert.Single(work.Sets);
            Assert.Single(work.Availability);
            Assert.NotEmpty(work.Availability[0].Sets);
            Assert.False(string.IsNullOrWhiteSpace(snapshots[0].Hash));
            var firstHash = snapshots[0].Hash;
            var firstVersion = snapshots[0].Version;
            var again = await service.TickAsync(ChannelLimits.AuthServiceAccount);
            Assert.True(again.Ok);
            var unchanged = await service.ListAvailabilitySnapshotsAsync();
            Assert.Equal(firstHash, unchanged[0].Hash);
            Assert.Equal(firstVersion, unchanged[0].Version);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Availability_horizon_defaults_to_90_and_accepts_365()
    {
        var root = NewRoot();
        try
        {
            var service = await ReadyAsync(root, Catalog());
            var offer = await DailyOfferAsync(service);
            await service.SaveSetAsync(new ChannelSet
            {
                Name = "Stand-in rack",
                ChannelId = ChannelLimits.StandInChannelId,
                OfferIds = [offer.Id],
                Enabled = true
            });

            Assert.True((await service.TickAsync(ChannelLimits.AuthServiceAccount)).Ok);
            var snapshot = (await service.ListAvailabilitySnapshotsAsync()).Single();
            var from = DateOnly.Parse(snapshot.From);
            var to = DateOnly.Parse(snapshot.To);
            Assert.Equal(ChannelLimits.AvailabilityHorizonDays, to.DayNumber - from.DayNumber);

            var saved = await service.SaveSettingsAsync(new ChannelAgentSettings
            {
                AuthMode = ChannelLimits.AuthServiceAccount,
                HotelUrl = ChannelLimits.DefaultHotelUrl,
                AvailabilityHorizonDays = 365
            });
            Assert.Null(saved.Error);
            Assert.Equal(365, saved.Settings!.AvailabilityHorizonDays);
            Assert.True((await service.TickAsync(ChannelLimits.AuthServiceAccount)).Ok);
            snapshot = (await service.ListAvailabilitySnapshotsAsync()).Single();
            from = DateOnly.Parse(snapshot.From);
            to = DateOnly.Parse(snapshot.To);
            Assert.Equal(365, to.DayNumber - from.DayNumber);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Booking_and_google_channels_publish_370_nights_while_stand_in_stays_90()
    {
        var root = NewRoot();
        try
        {
            var service = await ReadyAsync(root, Catalog());
            var offer = await DailyOfferAsync(service);
            var booking = await service.SaveChannelAsync(new ChannelRecord
            {
                Id = "booking",
                Name = "Booking.com",
                Connector = ChannelLimits.BookingConnector,
                Enabled = true
            });
            Assert.Null(booking.Error);
            Assert.Equal(ChannelHorizonStandards.DefaultDays, booking.Channel!.AvailabilityHorizonDays);
            var google = await service.SaveChannelAsync(new ChannelRecord
            {
                Id = "google",
                Name = "Google",
                Connector = ChannelLimits.GoogleConnector,
                Enabled = true
            });
            Assert.Null(google.Error);
            var raised = await service.SaveChannelAsync(new ChannelRecord
            {
                Id = "booking",
                Name = "Booking.com",
                Connector = ChannelLimits.BookingConnector,
                AvailabilityHorizonDays = 200,
                Enabled = true
            });
            Assert.Equal(ChannelHorizonStandards.MinimumDays, raised.Channel!.AvailabilityHorizonDays);

            foreach (var channelId in new[] { ChannelLimits.StandInChannelId, "booking", "google" })
            {
                await service.SaveSetAsync(new ChannelSet
                {
                    Name = channelId + " rack",
                    ChannelId = channelId,
                    OfferIds = [offer.Id],
                    Enabled = true
                });
            }

            Assert.True((await service.TickAsync(ChannelLimits.AuthServiceAccount)).Ok);
            var snapshots = (await service.ListAvailabilitySnapshotsAsync()).ToDictionary(row => row.ChannelId, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(90, Span(snapshots[ChannelLimits.StandInChannelId]));
            Assert.Equal(ChannelHorizonStandards.MinimumDays, Span(snapshots["booking"]));
            Assert.Equal(ChannelHorizonStandards.DefaultDays, Span(snapshots["google"]));
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static int Span(ChannelAvailabilitySnapshot snapshot)
        => DateOnly.Parse(snapshot.To).DayNumber - DateOnly.Parse(snapshot.From).DayNumber;

    private static async Task<ChannelService> ReadyAsync(string root, MemoryCatalog catalog)
    {
        var service = Service(root, catalog);
        await service.EnsureReadyAsync();
        return service;
    }

    private static async Task<ChannelOffer> DailyOfferAsync(ChannelService service)
    {
        var type = await service.SaveRoomTypeAsync(new ChannelRoomType
        {
            Name = "Double",
            RoomIds = ["r1", "r2"],
            Enabled = true
        });
        Assert.Null(type.Error);
        var offer = await service.SaveOfferAsync(new ChannelOffer
        {
            Name = "Rack double",
            RoomTypeId = type.RoomType!.Id,
            TariffId = "rack",
            Enabled = true
        });
        Assert.Null(offer.Error);
        return offer.Offer!;
    }

    private static ChannelService Service(string root, MemoryCatalog catalog, bool allowed = true)
    {
        var store = new ChannelFileStore(root);
        return new ChannelService(store, new FixedSwitch(allowed), new FixedPatSwitch(false), new StandInConnector(store), catalog, NullChannelBookingSink.Instance);
    }

    private static MemoryCatalog Catalog()
    {
        var catalog = new MemoryCatalog();
        catalog.Rooms.Add(new ChannelRoomInfo { Id = "r1", Name = "101", Capacity = 2 });
        catalog.Rooms.Add(new ChannelRoomInfo { Id = "r2", Name = "102", Capacity = 2 });
        catalog.Tariffs.Add(new ChannelTariffInfo { Id = "rack", Name = "Rack", RateUnit = "Daily", IsActive = true });
        catalog.Tariffs.Add(new ChannelTariffInfo { Id = "week", Name = "Week", RateUnit = "Weekly", IsActive = true });
        catalog.Assign("rack", "r1");
        catalog.Assign("rack", "r2");
        catalog.Assign("week", "r1");
        catalog.Assign("week", "r2");
        return catalog;
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "channel-avail-" + Guid.NewGuid().ToString("N"));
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

    private sealed class MemoryCatalog : IChannelHotelCatalog
    {
        public List<ChannelRoomInfo> Rooms { get; } = [];
        public List<ChannelTariffInfo> Tariffs { get; } = [];
        public List<ChannelStayInfo> Stays { get; } = [];
        private readonly HashSet<string> _assigned = new(StringComparer.OrdinalIgnoreCase);

        public void Assign(string tariffId, string roomId) => _assigned.Add(tariffId + "/" + roomId);

        public Task<IReadOnlyList<ChannelRoomInfo>> ListRoomsAsync()
            => Task.FromResult<IReadOnlyList<ChannelRoomInfo>>(Rooms);

        public Task<ChannelRoomInfo?> GetRoomAsync(string id)
            => Task.FromResult(Rooms.FirstOrDefault(row => string.Equals(row.Id, id, StringComparison.OrdinalIgnoreCase)));

        public Task<ChannelTariffInfo?> GetTariffAsync(string id)
            => Task.FromResult(Tariffs.FirstOrDefault(row => string.Equals(row.Id, id, StringComparison.OrdinalIgnoreCase)));

        public Task<IReadOnlyList<ChannelTariffInfo>> ListTariffsAsync()
            => Task.FromResult<IReadOnlyList<ChannelTariffInfo>>(Tariffs);

        public Task<bool> TariffAssignedToRoomAsync(string tariffId, string roomId)
            => Task.FromResult(_assigned.Contains(tariffId + "/" + roomId));

        public Task<IReadOnlyList<ChannelStayInfo>> ListOccupyingStaysAsync()
            => Task.FromResult<IReadOnlyList<ChannelStayInfo>>(Stays);
    }
}
