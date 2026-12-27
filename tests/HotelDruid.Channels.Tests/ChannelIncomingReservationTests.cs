using HotelDruid.Channels;

namespace HotelDruid.Channels.Tests;

public class ChannelIncomingReservationTests
{
    [Fact]
    public void Pick_room_uses_the_requested_room_when_it_is_free()
    {
        var rooms = Rooms();
        var stays = new List<ChannelStayInfo>
        {
            new() { RoomId = "r1", Arrival = new DateOnly(2027, 6, 1), Departure = new DateOnly(2027, 6, 3) }
        };
        var picked = ChannelReservationRules.PickRoom(
            ["r1", "r2"], rooms, stays, new DateOnly(2027, 6, 1), new DateOnly(2027, 6, 3), "r2");
        Assert.Equal("r2", picked);
    }

    [Fact]
    public void Requested_room_that_is_taken_is_a_conflict()
    {
        var rooms = Rooms();
        var stays = new List<ChannelStayInfo>
        {
            new() { RoomId = "r1", Arrival = new DateOnly(2027, 6, 1), Departure = new DateOnly(2027, 6, 4) }
        };
        var picked = ChannelReservationRules.PickRoom(
            ["r1", "r2"], rooms, stays, new DateOnly(2027, 6, 2), new DateOnly(2027, 6, 5), "r1");
        Assert.Null(picked);
    }

    [Fact]
    public void Departure_morning_is_free_for_the_next_arrival()
    {
        var rooms = Rooms();
        var stays = new List<ChannelStayInfo>
        {
            new() { RoomId = "r1", Arrival = new DateOnly(2027, 6, 1), Departure = new DateOnly(2027, 6, 3) }
        };
        Assert.True(ChannelReservationRules.StayFree("r1", rooms, stays, new DateOnly(2027, 6, 3), new DateOnly(2027, 6, 5)));
    }

    [Fact]
    public async Task Tick_assigns_a_free_room_and_leaves_a_reservation_waiting()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            var sink = new MemorySink(catalog);
            var service = await ReadyAsync(root, catalog, sink);
            var offer = await SeedOfferAsync(service);

            var (queued, error) = await service.QueueStandInAsync(new StandInRequest
            {
                LastName = "Rossi",
                Arrival = "2027-06-01",
                Departure = "2027-06-03",
                BookingReference = "SI-200",
                OfferId = offer.Id,
                Kind = ChannelLimits.KindReservation
            });
            Assert.Null(error);
            Assert.Equal("queued", queued!.Status);

            var tick = await service.TickAsync(ChannelLimits.AuthServiceAccount);
            Assert.True(tick.Ok);
            Assert.Equal(1, tick.Deliveries);

            var reservations = await service.ListReservationsAsync();
            Assert.Single(reservations);
            Assert.Equal("SI-200", reservations[0].BookingReference);
            Assert.Equal(ChannelLimits.StatusWaiting, reservations[0].Status);
            Assert.Equal("r1", reservations[0].RoomId);
            Assert.False(string.IsNullOrWhiteSpace(reservations[0].BookingId));
            Assert.False(string.IsNullOrWhiteSpace(reservations[0].ConfirmationCode));
            Assert.Single(sink.Accepted);
            Assert.False(sink.Accepted[0].Confirm);

            var availability = await service.AvailabilityAsync("stand-in", "2027-06-01", "2027-06-03");
            Assert.Null(availability.Error);
            Assert.Equal(1, availability.Result!.Sets[0].Offers[0].Nights[0].FreeRooms);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Instant_booking_is_confirmed_when_the_channel_does_not_need_approval()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            var sink = new MemorySink(catalog);
            var service = await ReadyAsync(root, catalog, sink);
            await service.SaveChannelAsync(new ChannelRecord
            {
                Id = ChannelLimits.StandInChannelId,
                Name = "Stand-in",
                Connector = ChannelLimits.StandInConnector,
                Enabled = true,
                NeedsApproval = false
            });
            var offer = await SeedOfferAsync(service);

            var (saved, error) = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                ChannelId = ChannelLimits.StandInChannelId,
                BookingReference = "BK-1",
                LastName = "Bianchi",
                Arrival = "2027-07-10",
                Departure = "2027-07-12",
                OfferId = offer.Id,
                Kind = ChannelLimits.KindBooking
            });
            Assert.Null(error);
            Assert.Equal(ChannelLimits.StatusConfirmed, saved!.Status);
            Assert.Equal("r1", saved.RoomId);
            Assert.True(sink.Accepted[0].Confirm);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Conflict_goes_to_the_waiting_list_without_a_room()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            catalog.Stays.Add(new ChannelStayInfo { RoomId = "r1", Arrival = new DateOnly(2027, 8, 1), Departure = new DateOnly(2027, 8, 4) });
            catalog.Stays.Add(new ChannelStayInfo { RoomId = "r2", Arrival = new DateOnly(2027, 8, 1), Departure = new DateOnly(2027, 8, 4) });
            var sink = new MemorySink(catalog);
            var service = await ReadyAsync(root, catalog, sink);
            var offer = await SeedOfferAsync(service);

            var (saved, error) = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                BookingReference = "CF-1",
                LastName = "Neri",
                Arrival = "2027-08-02",
                Departure = "2027-08-03",
                OfferId = offer.Id
            });
            Assert.Null(error);
            Assert.Equal(ChannelLimits.StatusConflict, saved!.Status);
            Assert.True(string.IsNullOrWhiteSpace(saved.RoomId));
            Assert.False(string.IsNullOrWhiteSpace(saved.BookingId));
            Assert.Null(sink.Accepted[0].RoomId);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Same_channel_and_reference_is_stored_once()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            var sink = new MemorySink(catalog);
            var service = await ReadyAsync(root, catalog, sink);
            var offer = await SeedOfferAsync(service);
            var request = new ChannelIncomingReservation
            {
                BookingReference = "DUP-1",
                LastName = "Gialli",
                Arrival = "2027-09-01",
                Departure = "2027-09-03",
                OfferId = offer.Id
            };

            var first = await service.AcceptReservationAsync(request);
            var second = await service.AcceptReservationAsync(request);
            Assert.Null(first.Error);
            Assert.Null(second.Error);
            Assert.Equal(first.Delivery!.BookingId, second.Delivery!.BookingId);
            Assert.True(second.Delivery.Duplicate);
            Assert.Single(sink.Accepted);

            var queued = await service.QueueStandInAsync(new StandInRequest
            {
                BookingReference = "DUP-1",
                Arrival = "2027-09-01",
                Departure = "2027-09-03",
                OfferId = offer.Id
            });
            Assert.Null(queued.Error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Modification_updates_the_existing_stay_and_cancellation_releases_it()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            var sink = new MemorySink(catalog);
            var service = await ReadyAsync(root, catalog, sink);
            var offer = await SeedOfferAsync(service);

            var created = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                Id = "new-1",
                BookingReference = "MOD-1",
                LastName = "Gialli",
                Arrival = "2027-09-01",
                Departure = "2027-09-03",
                OfferId = offer.Id
            });
            Assert.Null(created.Error);
            Assert.Equal("b1", created.Delivery!.BookingId);
            Assert.Equal("2027-09-01", created.Delivery.Arrival);

            var modified = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                Id = "mod-1",
                BookingReference = "MOD-1",
                LastName = "Gialli",
                Arrival = "2027-09-02",
                Departure = "2027-09-05",
                OfferId = offer.Id,
                Event = ChannelLimits.EventModified
            });
            Assert.Null(modified.Error);
            Assert.Equal("b1", modified.Delivery!.BookingId);
            Assert.Equal("2027-09-02", modified.Delivery.Arrival);
            Assert.Equal("2027-09-05", modified.Delivery.Departure);
            Assert.Equal(ChannelLimits.EventModified, modified.Delivery.Event);
            Assert.Single(sink.Accepted);
            Assert.Single(sink.Updated);
            Assert.Equal(new DateOnly(2027, 9, 2), catalog.Stays[0].Arrival);
            Assert.Equal(new DateOnly(2027, 9, 5), catalog.Stays[0].Departure);

            var cancelled = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                Id = "can-1",
                BookingReference = "MOD-1",
                LastName = "Gialli",
                Arrival = "2027-09-02",
                Departure = "2027-09-05",
                OfferId = offer.Id,
                Event = ChannelLimits.EventCancelled
            });
            Assert.Null(cancelled.Error);
            Assert.Equal(ChannelLimits.StatusCancelled, cancelled.Delivery!.Status);
            Assert.Equal("b1", cancelled.Delivery.BookingId);
            Assert.Empty(catalog.Stays);
            Assert.Single(sink.Cancelled);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Closed_set_and_allotment_leave_the_reservation_waiting()
    {
        var root = NewRoot();
        try
        {
            var catalog = Catalog();
            var sink = new MemorySink(catalog);
            var service = await ReadyAsync(root, catalog, sink);
            var offer = await SeedOfferAsync(service, allotment: 1);

            var first = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                BookingReference = "AL-1",
                LastName = "Uno",
                Arrival = "2027-10-01",
                Departure = "2027-10-03",
                OfferId = offer.Id
            });
            Assert.Equal(ChannelLimits.StatusWaiting, first.Delivery!.Status);
            Assert.Equal("r1", first.Delivery.RoomId);

            var second = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                BookingReference = "AL-2",
                LastName = "Due",
                Arrival = "2027-10-01",
                Departure = "2027-10-03",
                OfferId = offer.Id
            });
            Assert.Equal(ChannelLimits.StatusConflict, second.Delivery!.Status);
            Assert.True(string.IsNullOrWhiteSpace(second.Delivery.RoomId));

            var sets = await service.ListSetsAsync();
            var set = sets[0];
            set.Closed = true;
            await service.SaveSetAsync(set);
            var closed = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                BookingReference = "CL-1",
                LastName = "Tre",
                Arrival = "2027-11-01",
                Departure = "2027-11-03",
                OfferId = offer.Id
            });
            Assert.Equal(ChannelLimits.StatusConflict, closed.Delivery!.Status);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public async Task Feature_off_refuses_an_incoming_reservation()
    {
        var root = NewRoot();
        try
        {
            var service = new ChannelService(
                new ChannelFileStore(root),
                new FixedSwitch(false),
                new FixedPatSwitch(false),
                new StandInConnector(new ChannelFileStore(root)),
                Catalog(),
                new MemorySink(Catalog()));
            var (saved, error) = await service.AcceptReservationAsync(new ChannelIncomingReservation
            {
                Arrival = "2027-06-01",
                Departure = "2027-06-03",
                BookingReference = "OFF-1"
            });
            Assert.Null(saved);
            Assert.Equal("feature-off", error);
        }
        finally
        {
            TryDelete(root);
        }
    }

    private static async Task<ChannelService> ReadyAsync(string root, MemoryCatalog catalog, MemorySink sink)
    {
        var store = new ChannelFileStore(root);
        var service = new ChannelService(store, new FixedSwitch(true), new FixedPatSwitch(false), new StandInConnector(store), catalog, sink);
        await service.EnsureReadyAsync();
        return service;
    }

    private static async Task<ChannelOffer> SeedOfferAsync(ChannelService service, int? allotment = null)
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
        var set = await service.SaveSetAsync(new ChannelSet
        {
            Name = "Stand-in rack",
            ChannelId = ChannelLimits.StandInChannelId,
            OfferIds = [offer.Offer!.Id],
            Enabled = true,
            Allotment = allotment
        });
        Assert.Null(set.Error);
        return offer.Offer;
    }

    private static Dictionary<string, ChannelRoomInfo> Rooms() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["r1"] = new ChannelRoomInfo { Id = "r1", Name = "101", Capacity = 2 },
        ["r2"] = new ChannelRoomInfo { Id = "r2", Name = "102", Capacity = 2 }
    };

    private static MemoryCatalog Catalog()
    {
        var catalog = new MemoryCatalog();
        catalog.Rooms.Add(new ChannelRoomInfo { Id = "r1", Name = "101", Capacity = 2 });
        catalog.Rooms.Add(new ChannelRoomInfo { Id = "r2", Name = "102", Capacity = 2 });
        catalog.Tariffs.Add(new ChannelTariffInfo { Id = "rack", Name = "Rack", RateUnit = "Daily", IsActive = true });
        catalog.Assign("rack", "r1");
        catalog.Assign("rack", "r2");
        return catalog;
    }

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "channel-in-" + Guid.NewGuid().ToString("N"));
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

    private sealed class MemorySink(MemoryCatalog catalog) : IChannelBookingSink
    {
        public List<ChannelBookingAcceptRequest> Accepted { get; } = [];
        public List<ChannelBookingAcceptRequest> Updated { get; } = [];
        public List<string> Cancelled { get; } = [];
        private readonly Dictionary<string, ChannelBookingAcceptResult> _byReference = new(StringComparer.OrdinalIgnoreCase);
        private int _next = 1;

        public Task<ChannelBookingAcceptResult?> FindExistingAsync(string channelId, string bookingReference)
        {
            _byReference.TryGetValue(channelId + "/" + bookingReference, out var found);
            return Task.FromResult(found);
        }

        public Task<ChannelBookingAcceptResult> AcceptAsync(ChannelBookingAcceptRequest request)
        {
            Accepted.Add(request);
            var result = new ChannelBookingAcceptResult
            {
                BookingId = "b" + _next,
                ConfirmationCode = "AAA-00" + _next,
                RoomId = request.RoomId,
                Status = request.Confirm
                    ? ChannelLimits.StatusConfirmed
                    : string.IsNullOrWhiteSpace(request.RoomId) ? ChannelLimits.StatusConflict : ChannelLimits.StatusWaiting,
                Note = request.Note
            };
            _next++;
            _byReference[request.ChannelId + "/" + request.BookingReference] = result;
            if (!string.IsNullOrWhiteSpace(request.RoomId))
            {
                catalog.Stays.Add(new ChannelStayInfo
                {
                    BookingId = result.BookingId,
                    RoomId = request.RoomId,
                    Arrival = request.Arrival,
                    Departure = request.Departure
                });
            }

            return Task.FromResult(result);
        }

        public Task<ChannelBookingAcceptResult> UpdateAsync(ChannelBookingAcceptRequest request)
        {
            Updated.Add(request);
            var key = request.ChannelId + "/" + request.BookingReference;
            if (!_byReference.TryGetValue(key, out var existing) || string.IsNullOrWhiteSpace(existing.BookingId))
                return AcceptAsync(request);

            catalog.Stays.RemoveAll(stay => string.Equals(stay.BookingId, existing.BookingId, StringComparison.OrdinalIgnoreCase));
            existing.RoomId = request.RoomId;
            existing.Status = string.IsNullOrWhiteSpace(request.RoomId)
                ? ChannelLimits.StatusConflict
                : request.Confirm ? ChannelLimits.StatusConfirmed : ChannelLimits.StatusWaiting;
            existing.Note = request.Note;
            existing.Duplicate = false;
            if (!string.IsNullOrWhiteSpace(request.RoomId))
            {
                catalog.Stays.Add(new ChannelStayInfo
                {
                    BookingId = existing.BookingId,
                    RoomId = request.RoomId,
                    Arrival = request.Arrival,
                    Departure = request.Departure
                });
            }

            return Task.FromResult(existing);
        }

        public Task<ChannelBookingAcceptResult> CancelAsync(string channelId, string bookingReference, string? note)
        {
            Cancelled.Add(bookingReference);
            var key = channelId + "/" + bookingReference;
            _byReference.TryGetValue(key, out var existing);
            if (!string.IsNullOrWhiteSpace(existing?.BookingId))
                catalog.Stays.RemoveAll(stay => string.Equals(stay.BookingId, existing.BookingId, StringComparison.OrdinalIgnoreCase));
            _byReference.Remove(key);
            return Task.FromResult(new ChannelBookingAcceptResult
            {
                BookingId = existing?.BookingId,
                ConfirmationCode = existing?.ConfirmationCode,
                RoomId = existing?.RoomId,
                Status = ChannelLimits.StatusCancelled,
                Note = note
            });
        }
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
