using HotelDruid.Channels;

namespace HotelDruid.Channels.Tests;

public class ChannelRoomTypeTests
{
    [Fact]
    public void Empty_rate_unit_is_daily()
    {
        Assert.True(ChannelOfferRules.IsDaily(null));
        Assert.True(ChannelOfferRules.IsDaily(""));
        Assert.True(ChannelOfferRules.IsDaily("Daily"));
        Assert.False(ChannelOfferRules.IsDaily("Weekly"));
        Assert.False(ChannelOfferRules.IsDaily("Monthly"));
    }

    [Fact]
    public async Task Room_type_is_one_file_and_a_room_belongs_to_one_type()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            var service = Service(root, catalog);
            var first = await service.SaveRoomTypeAsync(new ChannelRoomType
            {
                Name = "Double",
                RoomIds = ["r1", "r2"],
                Enabled = true
            });
            Assert.Null(first.Error);
            Assert.True(File.Exists(Path.Combine(root, "collections", "channel_room_types", first.RoomType!.Id + ".json")));

            var clash = await service.SaveRoomTypeAsync(new ChannelRoomType
            {
                Name = "Twin",
                RoomIds = ["r2"],
                Enabled = true
            });
            Assert.Equal("room-in-other-type", clash.Error);

            var listed = await service.ListRoomTypesAsync();
            Assert.Single(listed);
            Assert.Equal(["r1", "r2"], listed[0].RoomIds);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Missing_room_and_blank_name_are_refused()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, Catalog());
            var blank = await service.SaveRoomTypeAsync(new ChannelRoomType { Name = "  ", RoomIds = ["r1"] });
            Assert.Equal("name-required", blank.Error);

            var missing = await service.SaveRoomTypeAsync(new ChannelRoomType { Name = "Double", RoomIds = ["no-such"] });
            Assert.Equal("room-missing", missing.Error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Offer_requires_a_daily_tariff_assigned_to_every_room()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            var service = Service(root, catalog);
            var type = await service.SaveRoomTypeAsync(new ChannelRoomType
            {
                Name = "Double",
                RoomIds = ["r1", "r2"],
                Enabled = true
            });
            Assert.Null(type.Error);

            var weekly = await service.SaveOfferAsync(new ChannelOffer
            {
                Name = "Week",
                RoomTypeId = type.RoomType!.Id,
                TariffId = "week",
                Enabled = true
            });
            Assert.Equal("tariff-daily-only", weekly.Error);

            var partial = await service.SaveOfferAsync(new ChannelOffer
            {
                Name = "Partial",
                RoomTypeId = type.RoomType.Id,
                TariffId = "partial",
                Enabled = true
            });
            Assert.Equal("tariff-not-on-rooms", partial.Error);

            var saved = await service.SaveOfferAsync(new ChannelOffer
            {
                Name = "Rack",
                RoomTypeId = type.RoomType.Id,
                TariffId = "rack",
                Enabled = true
            });
            Assert.Null(saved.Error);
            Assert.True(File.Exists(Path.Combine(root, "collections", "channel_offers", saved.Offer!.Id + ".json")));

            var blocked = await service.DeleteRoomTypeAsync(type.RoomType.Id);
            Assert.Equal("room-type-in-use", blocked.Error);

            var deleted = await service.DeleteOfferAsync(saved.Offer.Id);
            Assert.True(deleted.Ok);
            var gone = await service.DeleteRoomTypeAsync(type.RoomType.Id);
            Assert.True(gone.Ok);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Inactive_tariff_and_empty_room_type_are_refused()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, Catalog());
            var empty = await service.SaveRoomTypeAsync(new ChannelRoomType
            {
                Name = "Empty",
                RoomIds = [],
                Enabled = true
            });
            Assert.Null(empty.Error);

            var noRooms = await service.SaveOfferAsync(new ChannelOffer
            {
                Name = "Rack",
                RoomTypeId = empty.RoomType!.Id,
                TariffId = "rack"
            });
            Assert.Equal("rooms-required", noRooms.Error);

            var type = await service.SaveRoomTypeAsync(new ChannelRoomType
            {
                Name = "Double",
                RoomIds = ["r1"],
                Enabled = true
            });
            var inactive = await service.SaveOfferAsync(new ChannelOffer
            {
                Name = "Old",
                RoomTypeId = type.RoomType!.Id,
                TariffId = "old"
            });
            Assert.Equal("tariff-inactive", inactive.Error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Feature_off_refuses_room_types_and_offers()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, Catalog(), allowed: false);
            var type = await service.SaveRoomTypeAsync(new ChannelRoomType { Name = "Double", RoomIds = ["r1"] });
            Assert.Equal("feature-off", type.Error);
            var offer = await service.SaveOfferAsync(new ChannelOffer { Name = "Rack", RoomTypeId = "x", TariffId = "rack" });
            Assert.Equal("feature-off", offer.Error);
            Assert.Empty(await service.ListRoomTypesAsync());
            Assert.Empty(await service.ListOffersAsync());
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Rate_plans_per_room_list_assigned_tariffs()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, Catalog());
            var rows = await service.ListRatePlansPerRoomAsync();
            var first = Assert.Single(rows, row => row.RoomId == "r1");
            Assert.Contains(first.Tariffs, tariff => tariff.Id == "rack");
            Assert.Contains(first.Tariffs, tariff => tariff.Id == "partial");
            var second = Assert.Single(rows, row => row.RoomId == "r2");
            Assert.Contains(second.Tariffs, tariff => tariff.Id == "rack");
            Assert.DoesNotContain(second.Tariffs, tariff => tariff.Id == "partial");
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Changing_rooms_on_a_type_keeps_offer_tariffs_on_every_room()
    {
        var root = NewRoot();
        try
        {
            var service = Service(root, Catalog());
            var type = await service.SaveRoomTypeAsync(new ChannelRoomType
            {
                Name = "Double",
                RoomIds = ["r1"],
                Enabled = true
            });
            var offer = await service.SaveOfferAsync(new ChannelOffer
            {
                Name = "Partial",
                RoomTypeId = type.RoomType!.Id,
                TariffId = "partial",
                Enabled = true
            });
            Assert.Null(offer.Error);

            var widened = await service.SaveRoomTypeAsync(new ChannelRoomType
            {
                Id = type.RoomType.Id,
                Name = "Double",
                RoomIds = ["r1", "r2"],
                Enabled = true
            });
            Assert.Equal("tariff-not-on-rooms", widened.Error);
        }
        finally
        {
            TryDelete(root);
        }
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
        catalog.Tariffs.Add(new ChannelTariffInfo { Id = "partial", Name = "Partial", RateUnit = "Daily", IsActive = true });
        catalog.Tariffs.Add(new ChannelTariffInfo { Id = "old", Name = "Old", RateUnit = "Daily", IsActive = false });
        catalog.Assign("rack", "r1");
        catalog.Assign("rack", "r2");
        catalog.Assign("partial", "r1");
        catalog.Assign("week", "r1");
        catalog.Assign("week", "r2");
        catalog.Assign("old", "r1");
        return catalog;
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "channel-types-" + Guid.NewGuid().ToString("N"));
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
            => Task.FromResult<IReadOnlyList<ChannelStayInfo>>([]);
    }
}
