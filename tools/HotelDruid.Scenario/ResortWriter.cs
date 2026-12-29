using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using HotelDruid.Shared;

/// <summary>
/// Demo Beachfront, laid out as the hotel-link test: one publisher, a north desk that keeps every building,
/// and one wing desk per building the way the east wing keeps only East.
/// </summary>
public static class ResortWriter
{
    public const string HotelName = "Demo Beachfront";
    public const string Secret = "demo-beachfront";

    private static readonly Building[] Catalog =
    [
        new("Dune", "Beachfront rooms with a terrace on the sand."),
        new("Palm", "Garden wing, one row back from the beach."),
        new("Reef", "Family wing beside the pool."),
        new("Cove", "Quieter rooms above the cove."),
        new("Pier", "Suites toward the jetty, where the water toys leave.")
    ];

    private static readonly Rental[] Rentals =
    [
        new("Beach chair", 12m, 0.70, false, true),
        new("Terrace chair", 8m, 0.40, false, true),
        new("Beach umbrella", 10m, 0.35, false, true),
        new("Towel", 4m, 0.80, false, true),
        new("Jet ski", 90m, 0.08, true, false),
        new("Paddle board", 25m, 0.15, true, true),
        new("Kayak", 30m, 0.10, true, true),
        new("Snorkel set", 8m, 0.25, true, true),
        new("Cabana", 60m, 0.06, true, true),
        new("Bicycle", 15m, 0.12, false, true)
    ];

    private static readonly JsonSerializerOptions DocJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions BodyJson = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly JsonSerializerOptions LinkJson = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static void Run(string[] args)
    {
        var request = ResortRequest.Parse(args);
        var result = Write(request);
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true });
        Console.WriteLine(json);
        File.WriteAllText(Path.Combine(request.DemoRoot, "demo-resort.json"), json);
    }

    public static ResortResult Write(ResortRequest request)
    {
        if (request.End <= request.Start)
            throw new ArgumentException("End must be after start.");
        if (request.Buildings is < 1 or > 5)
            throw new ArgumentException("Buildings must be from 1 to 5.");
        if (request.RoomsPerBuilding < 1)
            throw new ArgumentException("Each building needs at least one room.");

        var started = DateTime.UtcNow;
        var scale = Calibrate(request);
        if (request.Replace && Directory.Exists(request.DemoRoot))
            Directory.Delete(request.DemoRoot, recursive: true);
        Directory.CreateDirectory(request.DemoRoot);
        PreparePublisherFolders(request);

        var pass = new Pass(request, scale, write: true);
        pass.Run();
        pass.Store.Flush();
        pass.WriteLedgerSnapshots();
        File.WriteAllText(
            Path.Combine(request.PublisherRoot, "link", "head.txt"),
            pass.FeedHead.ToString(CultureInfo.InvariantCulture));
        WriteLink(request, pass);

        return new ResortResult(
            HotelName,
            Path.GetFullPath(request.DemoRoot),
            Path.GetFullPath(request.PublisherRoot),
            request.Start,
            request.End,
            pass.Buildings.Length,
            request.RoomsPerBuilding,
            request.Occupancy,
            pass.HistorySellable == 0 ? 0 : (double)pass.HistoryOccupied / pass.HistorySellable,
            request.Returning,
            pass.ReturningGuests,
            pass.ReturningStays,
            pass.Stays,
            pass.Guests,
            pass.FeedHead,
            Secret,
            pass.Desks,
            (long)(DateTime.UtcNow - started).TotalMilliseconds);
    }

    private static double Calibrate(ResortRequest request)
    {
        var scale = 1.0;
        for (var attempt = 0; attempt < 6; attempt++)
        {
            var probe = new Pass(request, scale, write: false);
            probe.Run();
            var occupancy = probe.HistorySellable == 0 ? 0 : (double)probe.HistoryOccupied / probe.HistorySellable;
            if (Math.Abs(occupancy - request.Occupancy) < 0.02)
                return scale;
            scale = Math.Clamp(scale * request.Occupancy / Math.Max(0.05, occupancy), 0.15, 3);
        }

        return scale;
    }

    private static void WriteLink(ResortRequest request, Pass pass)
    {
        WriteSettings(request.PublisherRoot, "publisher", "publisher", "", []);
        WriteSettings(DeskRoot(request, "north"), "subscriber", "north", request.PublisherUrl, []);
        foreach (var building in pass.Buildings)
            WriteSettings(DeskRoot(request, building.Name), "subscriber", building.Name.ToLowerInvariant(), request.PublisherUrl, [building.Name]);
    }

    private static void WriteSettings(string root, string role, string nodeId, string publisherUrl, string[] houses)
    {
        Directory.CreateDirectory(Path.Combine(root, "link"));
        var settings = new
        {
            Enabled = true,
            Role = role,
            NodeId = nodeId,
            PublisherUrl = publisherUrl.TrimEnd('/'),
            Token = Secret,
            Houses = houses,
            AckTimeoutSeconds = 20,
            PollSeconds = 5,
            AliveWindowSeconds = 45,
            SendHistory = false,
            View = "full",
            Standby = false
        };
        File.WriteAllText(Path.Combine(root, "link", "settings.json"), JsonSerializer.Serialize(settings, LinkJson));
    }

    private static void PreparePublisherFolders(ResortRequest request)
    {
        foreach (var name in new[] { "rooms", "clients", "bookings", "booking_guests", "booking_costs" })
            CaseSensitiveFolder.Ensure(Path.Combine(request.PublisherRoot, "collections", name));
        CaseSensitiveFolder.Ensure(Path.Combine(request.PublisherRoot, "link", "feed"));
        CaseSensitiveFolder.Ensure(Path.Combine(request.PublisherRoot, "link", "commit"));
    }

    private static string DeskRoot(ResortRequest request, string name) =>
        Path.Combine(request.DemoRoot, name.ToLowerInvariant());

    private sealed class Pass
    {
        private readonly ResortRequest _request;
        private readonly double _scale;
        private readonly bool _write;
        private readonly DateOnly _today = DateOnly.FromDateTime(DateTime.Today);
        private readonly Dictionary<DateOnly, int> _ledgerSeq = new();
        private readonly Dictionary<DateOnly, List<object>> _ledgerDays = new();
        private readonly Dictionary<string, List<string>> _bookingLedger = new(StringComparer.Ordinal);
        private int _ids;

        public Store Store { get; }
        public Building[] Buildings { get; }
        public List<DeskInfo> Desks { get; } = [];
        public int HistoryOccupied { get; private set; }
        public int HistorySellable { get; private set; }
        public int Stays { get; private set; }
        public int Guests { get; private set; }
        public int ReturningGuests { get; private set; }
        public int ReturningStays { get; private set; }
        public long FeedHead { get; private set; }

        public Pass(ResortRequest request, double scale, bool write)
        {
            _request = request;
            _scale = scale;
            _write = write;
            Buildings = Catalog.Take(request.Buildings).ToArray();
            Store = new Store(request.PublisherRoot, write);
        }

        public void Run()
        {
            var rng = new Random(_request.Seed);
            if (_write)
                WriteHotel();

            var cashId = Id();
            if (_write)
            {
                Store.Put("cash_registers", "Beach desk", cashId, new { name = "Beach desk", createdAt = DateTime.UtcNow });
                WriteRentals();
                WriteAssets();
            }

            foreach (var building in Buildings)
            {
                if (_write)
                    Console.Error.WriteLine($"Demo Beachfront: {building.Name}");
                FillBuilding(building, rng, cashId);
            }

            RememberDesk("publisher", "publisher", _request.PublisherRoot, _request.PublisherPort, []);
            RememberDesk("subscriber", "north", DeskRoot(_request, "north"), _request.PublisherPort + 1, []);
            var port = _request.PublisherPort + 2;
            foreach (var building in Buildings)
                RememberDesk("subscriber", building.Name.ToLowerInvariant(), DeskRoot(_request, building.Name), port++, [building.Name]);
        }

        private void WriteHotel()
        {
            Store.Put("system_configuration", "system", Id(), new
            {
                id = "system",
                createdUtc = _request.Start.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc),
                updatedUtc = DateTime.UtcNow,
                defaultCurrency = "EUR",
                defaultYear = _today.Year,
                accountingStandard = "usali",
                accountCodes = new Dictionary<string, string>
                {
                    ["cash"] = "1000",
                    ["guest-ledger"] = "1200",
                    ["guest-deposits"] = "2400",
                    ["room-revenue"] = "4100",
                    ["other-income"] = "4900",
                    ["operating-expense"] = "6100"
                },
                settings = new Dictionary<string, string>
                {
                    ["HotelName"] = HotelName,
                    ["PriceFallback"] = "LatestAvailableYear",
                    ["ScenarioStart"] = _request.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["ScenarioEnd"] = _request.End.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["ScenarioBuildings"] = _request.Buildings.ToString(CultureInfo.InvariantCulture),
                    ["ScenarioRoomsPerBuilding"] = _request.RoomsPerBuilding.ToString(CultureInfo.InvariantCulture),
                    ["ScenarioTargetOccupancy"] = _request.Occupancy.ToString("0.00", CultureInfo.InvariantCulture),
                    ["ScenarioReturningGuests"] = _request.Returning.ToString("0.00", CultureInfo.InvariantCulture)
                }
            });
            Store.Put("tariffs", "rack", Id(), new
            {
                name = "Beach rack",
                description = "The rate card. Each stay keeps the price it was sold at.",
                applicabilityMode = "AnyDay",
                pricePerNight = 140d,
                priority = 1,
                isActive = true,
                targetType = "Room",
                createdAt = DateTime.UtcNow
            });
        }

        private void WriteRentals()
        {
            for (var year = _request.Start.Year; year <= _request.End.Year; year++)
            {
                foreach (var rental in Rentals)
                {
                    Store.Put("extra_costs", $"{year}_{rental.Name}", Id(), new
                    {
                        year,
                        extraCostName = rental.Name,
                        costType = rental.PerDay ? "per-day" : "each",
                        baseValue = (double)rental.Price,
                        category = "rental",
                        validFrom = new DateOnly(year, 1, 1),
                        validUntil = new DateOnly(year, 12, 31)
                    });
                }

                Store.Put("extra_costs", $"{year}_Tourist tax", Id(), new
                {
                    year,
                    extraCostName = "Tourist tax",
                    costType = "per-day",
                    baseValue = 2.5d,
                    category = "tax",
                    validFrom = new DateOnly(year, 1, 1),
                    validUntil = new DateOnly(year, 12, 31)
                });
            }
        }

        private void WriteAssets()
        {
            void Asset(string name, string code, string description) =>
                Store.Put("assets", name, Id(), new { name, code, description, createdAt = DateTime.UtcNow });

            Asset("Beach chair", "BEACH-CHAIR", "Lettino on the sand");
            Asset("Terrace chair", "TERRACE-CHAIR", "Chair on a room terrace");
            Asset("Beach umbrella", "UMBRELLA", "Umbrella for a pair of beach chairs");
            Asset("Towel", "TOWEL", "Beach towel");
            Asset("Jet ski", "JETSKI", "Jet ski hired from the pier");
            Asset("Paddle board", "PADDLE", "Stand-up paddle board");
            Asset("Kayak", "KAYAK", "Sit-on kayak");
            Asset("Snorkel set", "SNORKEL", "Mask, snorkel, and fins");
            Asset("Cabana", "CABANA", "Day bed on the beach");
            Asset("Bicycle", "BICYCLE", "Bicycle for the coast path");

            Store.Put("warehouses", "Beach hut", Id(), new
            {
                name = "Beach hut",
                code = "BEACH",
                description = "Chairs, umbrellas, towels, and cabanas",
                floorNumber = "0",
                houseNumber = "Dune",
                createdAt = DateTime.UtcNow
            });
            Store.Put("warehouses", "Water sports", Id(), new
            {
                name = "Water sports",
                code = "WATER",
                description = "Jet skis, paddle boards, kayaks, and snorkel sets",
                floorNumber = "0",
                houseNumber = "Pier",
                createdAt = DateTime.UtcNow
            });
        }

        private void FillBuilding(Building building, Random rng, string cashId)
        {
            var rooms = BuildRooms(building);
            var days = _request.End.DayNumber - _request.Start.DayNumber;
            var taken = new bool[rooms.Length, days];
            var expectedPerYear = rooms.Length * 365d * _request.Occupancy / 6.9d;
            var poolSize = Math.Max(0, (int)Math.Round(_request.Returning * expectedPerYear));
            var returners = new Returner[poolSize];
            for (var i = 0; i < poolSize; i++)
            {
                var guest = NewGuest(rng, primary: true);
                var companions = PartyCompanions(rng, guest, rooms[i % rooms.Length].Capacity);
                returners[i] = new Returner(guest, companions, AnchorDay(rng), StayLength(rng), i % rooms.Length);
                ReturningGuests++;
                if (_write)
                    WriteGuest(guest, companions);
            }

            for (var year = _request.Start.Year; year <= _request.End.Year; year++)
            {
                foreach (var returner in returners)
                    PlaceReturn(returner, rooms, taken, year, rng, cashId);
            }

            for (var r = 0; r < rooms.Length; r++)
            {
                if (_write)
                {
                    var roomDoc = new
                    {
                        name = rooms[r].Name,
                        capacity = rooms[r].Capacity,
                        floorNumber = rooms[r].Floor,
                        houseNumber = building.Name,
                        priority = r + 1,
                        hasBeds = "S",
                        neighboringRooms = string.Join(",", rooms[r].Neighbors),
                        comments = building.Comment
                    };
                    Store.Put("rooms", rooms[r].Name, rooms[r].Id, roomDoc);
                    Feed("upsert", "rooms", rooms[r].Id, rooms[r].Name, "house", building.Name, roomDoc);
                }

                var d = 0;
                while (d < days)
                {
                    var date = _request.Start.AddDays(d);
                    if (taken[r, d])
                    {
                        d++;
                        continue;
                    }

                    if (rng.NextDouble() > Math.Min(0.995, Season(date) * _scale))
                    {
                        d++;
                        continue;
                    }

                    var length = Math.Min(StayLength(rng), days - d);
                    var end = d;
                    while (end < d + length && !taken[r, end])
                        end++;
                    if (end == d)
                    {
                        d++;
                        continue;
                    }

                    for (var i = d; i < end; i++)
                        taken[r, i] = true;

                    var guest = NewGuest(rng, primary: true);
                    var companions = PartyCompanions(rng, guest, rooms[r].Capacity);
                    if (_write)
                        WriteGuest(guest, companions);
                    WriteStay(rooms[r], guest, companions, _request.Start.AddDays(d), _request.Start.AddDays(end), building.Name, cashId, rng, returning: false);
                    d = end;
                }

                for (var day = 0; day < days; day++)
                {
                    if (_request.Start.AddDays(day) > _today)
                        continue;
                    HistorySellable++;
                    if (taken[r, day])
                        HistoryOccupied++;
                }
            }
        }

        private void PlaceReturn(Returner returner, Room[] rooms, bool[,] taken, int year, Random rng, string cashId)
        {
            var jitter = rng.Next(-3, 4);
            var anchor = Math.Clamp(returner.Anchor + jitter, 1, 365);
            var arrival = new DateOnly(year, 1, 1).AddDays(anchor - 1);
            if (arrival < _request.Start || arrival >= _request.End)
                return;
            var departure = arrival.AddDays(returner.Nights);
            if (departure > _request.End)
                departure = _request.End;
            if (departure <= arrival)
                return;

            var from = arrival.DayNumber - _request.Start.DayNumber;
            var to = departure.DayNumber - _request.Start.DayNumber;
            var room = FreeRoom(rooms, taken, returner.Room, from, to);
            if (room < 0)
                return;
            for (var day = from; day < to; day++)
                taken[room, day] = true;
            ReturningStays++;
            WriteStay(rooms[room], returner.Guest, returner.Companions, arrival, departure, rooms[room].House, cashId, rng, returning: true);
        }

        private static int FreeRoom(Room[] rooms, bool[,] taken, int preferred, int from, int to)
        {
            for (var hop = 0; hop < rooms.Length; hop++)
            {
                var index = (preferred + hop) % rooms.Length;
                var free = true;
                for (var day = from; day < to; day++)
                {
                    if (taken[index, day])
                    {
                        free = false;
                        break;
                    }
                }

                if (free)
                    return index;
            }

            return -1;
        }

        private void WriteStay(Room room, Guest guest, List<Guest> companions, DateOnly arrival, DateOnly departure, string house, string cashId, Random rng, bool returning)
        {
            Stays++;
            var nights = departure.DayNumber - arrival.DayNumber;
            var nightly = 0m;
            for (var n = 0; n < nights; n++)
                nightly += NightPrice(room.Capacity, arrival.AddDays(n));
            var party = 1 + companions.Count;
            var extras = Extras(rng, party, nights, arrival);
            var extraTotal = extras.Sum(extra => extra.Amount);
            var status = departure <= _today ? "CheckedOut" : arrival <= _today ? "CheckedIn" : "Confirmed";
            var prepaid = status != "CheckedOut" && rng.NextDouble() < 0.45
                ? decimal.Round(nightly * 0.30m, 2, MidpointRounding.AwayFromZero)
                : 0m;
            var id = Id();
            var note = returning ? "Returns about the same week each year." : null;
            if (!_write)
                return;

            var indexKey = $"{arrival.Year}_{id}";
            var booking = new
            {
                year = arrival.Year,
                clientId = guest.Id,
                roomId = room.Id,
                arrivalDate = arrival,
                departureDate = departure,
                status,
                notes = note,
                actualArrivalDate = status is "CheckedIn" or "CheckedOut" ? arrival : (DateOnly?)null,
                actualDepartureDate = status == "CheckedOut" ? departure : (DateOnly?)null,
                actualGuestCount = status is "CheckedIn" or "CheckedOut" ? party : (int?)null,
                prepaidAmount = prepaid > 0 ? (double)prepaid : (double?)null,
                prepaidMethod = prepaid > 0 ? "transfer" : null,
                expectedGuestCount = party,
                tariffTotalPrice = (double)nightly
            };
            Store.Put("bookings", indexKey, id, booking);
            Feed("upsert", "bookings", id, indexKey, "house", house, booking);

            var order = 1;
            void GuestOnStay(Guest person, int number)
            {
                var guestId = Id();
                var row = new { year = arrival.Year, bookingId = id, clientId = person.Id, guestNumber = number };
                Store.Put("booking_guests", $"{arrival.Year}_{guestId}", guestId, row);
            }

            GuestOnStay(guest, order);
            foreach (var companion in companions)
                GuestOnStay(companion, ++order);

            foreach (var extra in extras)
            {
                var costId = Id();
                var row = new { year = arrival.Year, bookingId = id, amount = (double)extra.Amount, description = extra.Name };
                Store.Put("booking_costs", $"{arrival.Year}_{costId}", costId, row);
            }

            var who = "Beach desk";
            Post(arrival, "booking_stay_charge", "Room charge", nightly, "1200", "asset", "4100", "revenue", id, cashId, who, "stay_balance", null, house);
            if (extraTotal > 0)
                Post(arrival, "booking_extra_charge", "Rentals", extraTotal, "1200", "asset", "4900", "revenue", id, cashId, who, "extras", null, house);
            if (prepaid > 0)
            {
                var depositDate = arrival.AddDays(-21);
                if (depositDate < _request.Start)
                    depositDate = _request.Start;
                Post(depositDate, "booking_prepaid", "Deposit", prepaid, "1000", "asset", "2400", "liability", id, cashId, who, "deposit", "transfer", house);
            }

            if (status == "CheckedOut")
            {
                var due = nightly + extraTotal;
                if (prepaid > 0)
                {
                    Post(departure, "booking_deposit_application", "Deposit applied", prepaid, "2400", "liability", "1200", "asset", id, cashId, who, "stay_balance", null, house);
                    due -= prepaid;
                }

                if (due > 0)
                    Post(departure, "booking_payment", "Guest settlement", due, "1000", "asset", "1200", "asset", id, cashId, who, "stay_balance", "card", house);
            }
        }

        private void Post(DateOnly date, string type, string notes, decimal amount, string debitAccount, string debitGroup, string creditAccount, string creditGroup, string bookingId, string cashId, string who, string applied, string? method, string house)
        {
            if (amount == 0 || !_write)
                return;
            var journal = Id();
            var when = date.ToDateTime(new TimeOnly(11, 0), DateTimeKind.Utc);
            Line(debitAccount, debitGroup, amount, 0);
            Line(creditAccount, creditGroup, 0, amount);

            void Line(string account, string group, decimal debit, decimal credit)
            {
                if (!_ledgerSeq.TryGetValue(date, out var seq))
                    seq = 0;
                seq++;
                _ledgerSeq[date] = seq;
                var entryId = $"ledger_{date:yyyyMMdd}_{seq:D6}";
                var entry = new
                {
                    id = entryId,
                    sequence = seq,
                    timestamp = when,
                    entryType = type,
                    bookingId,
                    journalId = journal,
                    accountCode = account,
                    accountGroup = group,
                    debit,
                    credit,
                    amount = debit - credit,
                    cashRegisterId = account == "1000" ? cashId : null,
                    sourceType = "booking",
                    sourceId = bookingId,
                    method,
                    status = "posted",
                    createdBy = who,
                    appliedTo = applied,
                    notes
                };
                var dir = Path.Combine(_request.PublisherRoot, "ledger", date.ToString("yyyy", CultureInfo.InvariantCulture), date.ToString("MM", CultureInfo.InvariantCulture), date.ToString("dd", CultureInfo.InvariantCulture));
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, $"_seq_{seq:D6}.json"), JsonSerializer.Serialize(entry, DocJson));
                if (!_ledgerDays.TryGetValue(date, out var day))
                    _ledgerDays[date] = day = [];
                day.Add(entry);
                if (!string.IsNullOrWhiteSpace(bookingId))
                {
                    if (!_bookingLedger.TryGetValue(bookingId, out var ids))
                        _bookingLedger[bookingId] = ids = [];
                    ids.Add(entryId);
                }
                FeedLedger(entryId, date, entry, house);
            }
        }

        private void WriteGuest(Guest guest, List<Guest> companions)
        {
            Store.Put("clients", $"{guest.Last}_{guest.Id}", guest.Id, GuestDocument(guest));
            Feed("upsert", "clients", guest.Id, $"{guest.Last}_{guest.Id}", "shared", null, GuestDocument(guest));
            foreach (var companion in companions)
            {
                Store.Put("clients", $"{companion.Last}_{companion.Id}", companion.Id, GuestDocument(companion));
                Feed("upsert", "clients", companion.Id, $"{companion.Last}_{companion.Id}", "shared", null, GuestDocument(companion));
            }
        }

        private void Feed(string kind, string collection, string id, string indexKey, string scope, string? house, object body)
        {
            if (!_write || !_request.Feed)
                return;
            FeedHead++;
            var tx = Id();
            var entry = new
            {
                TxId = tx,
                Origin = "publisher",
                Seq = FeedHead,
                Kind = kind,
                Collection = collection,
                DocumentId = id,
                Scope = scope,
                House = house,
                Body = JsonSerializer.Serialize(body, BodyJson),
                IndexKey = indexKey,
                At = DateTimeOffset.UtcNow
            };
            WriteFeedFile(entry, tx);
        }

        private void FeedLedger(string entryId, DateOnly date, object body, string house)
        {
            if (!_write || !_request.Feed)
                return;
            FeedHead++;
            var tx = Id();
            var saved = new
            {
                TxId = tx,
                Origin = "publisher",
                Seq = FeedHead,
                Kind = "ledger",
                DocumentId = entryId,
                Scope = "house",
                House = house,
                Body = JsonSerializer.Serialize(body, BodyJson),
                LedgerDate = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                At = DateTimeOffset.UtcNow
            };
            WriteFeedFile(saved, tx);
        }

        private void WriteFeedFile(object entry, string tx)
        {
            var feed = Path.Combine(_request.PublisherRoot, "link", "feed");
            var commit = Path.Combine(_request.PublisherRoot, "link", "commit");
            Directory.CreateDirectory(feed);
            Directory.CreateDirectory(commit);
            var json = JsonSerializer.Serialize(entry, LinkJson);
            var feedFile = StoreLayout.FeedPath(feed, FeedHead);
            CaseSensitiveFolder.Ensure(Path.GetDirectoryName(feedFile)!);
            File.WriteAllText(feedFile, json);
            var commitFile = StoreLayout.CommitPath(commit, "publisher_" + tx);
            CaseSensitiveFolder.Ensure(Path.GetDirectoryName(commitFile)!);
            File.WriteAllText(commitFile, json);
        }

        private Room[] BuildRooms(Building building)
        {
            var rooms = new Room[_request.RoomsPerBuilding];
            for (var i = 0; i < rooms.Length; i++)
            {
                var floor = (i / 50) + 1;
                var n = (i % 50) + 1;
                var number = n % 10 == 0 ? 4 : n % 5 == 0 ? 3 : 2;
                rooms[i] = new Room(Id(), $"{building.Name}-{floor}{n:00}", floor.ToString(CultureInfo.InvariantCulture), number, building.Name);
            }

            for (var i = 0; i < rooms.Length; i++)
            {
                if (i > 0 && rooms[i - 1].Floor == rooms[i].Floor)
                    rooms[i].Neighbors.Add(rooms[i - 1].Name);
                if (i + 1 < rooms.Length && rooms[i + 1].Floor == rooms[i].Floor)
                    rooms[i].Neighbors.Add(rooms[i + 1].Name);
            }

            return rooms;
        }

        private Guest NewGuest(Random rng, bool primary)
        {
            Guests++;
            var place = Places[rng.Next(Places.Length)];
            var female = rng.NextDouble() < 0.48;
            var firsts = female ? Female(place.Language) : Male(place.Language);
            var lasts = Last(place.Language);
            return new Guest(
                Id(),
                firsts[rng.Next(firsts.Length)],
                lasts[rng.Next(lasts.Length)],
                female,
                place,
                rng.Next(1948, 2004),
                rng.Next(1000, 9999),
                primary ? null : "family");
        }

        private List<Guest> PartyCompanions(Random rng, Guest primary, int capacity)
        {
            var party = capacity >= 4
                ? (rng.NextDouble() < 0.5 ? 3 : 4)
                : capacity == 3
                    ? (rng.NextDouble() < 0.4 ? 2 : 3)
                    : 2;
            var companions = new List<Guest>();
            for (var g = 1; g < party; g++)
            {
                var companion = NewGuest(rng, primary: false);
                companions.Add(companion with { Last = rng.NextDouble() < 0.75 ? primary.Last : companion.Last, Place = primary.Place });
            }

            return companions;
        }

        private static List<(string Name, decimal Amount)> Extras(Random rng, int guests, int nights, DateOnly arrival)
        {
            var list = new List<(string, decimal)>();
            var high = arrival.Month is >= 6 and <= 9;
            foreach (var rental in Rentals)
            {
                if (rental.HighSeasonOnly && !high)
                    continue;
                if (rng.NextDouble() > rental.Chance)
                    continue;
                var units = rental.PerDay ? nights : 1 + (rental.Name == "Jet ski" && rng.NextDouble() < 0.25 ? 1 : 0);
                list.Add((rental.Name, decimal.Round(rental.Price * units, 2, MidpointRounding.AwayFromZero)));
            }

            list.Add(("Tourist tax", decimal.Round(2.50m * guests * nights, 2, MidpointRounding.AwayFromZero)));
            if (rng.NextDouble() < 0.45)
                list.Add(("Breakfast", decimal.Round(16m * guests * nights, 2, MidpointRounding.AwayFromZero)));
            return list;
        }

        private static decimal NightPrice(int capacity, DateOnly date)
        {
            var rate = capacity switch
            {
                >= 4 => 210m,
                3 => 168m,
                _ => 140m
            };
            var year = 1m + 0.03m * (date.Year - 2023);
            var weekend = date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday ? 24m : 0m;
            var season = date.Month is >= 6 and <= 9 ? 1.35m : date.Month is 11 or 12 or 1 or 2 or 3 ? 0.82m : 1m;
            return decimal.Round((rate + weekend) * year * season, 2, MidpointRounding.AwayFromZero);
        }

        private static double Season(DateOnly date)
        {
            var shape = date.Month switch
            {
                1 => 0.55,
                2 => 0.58,
                3 => 0.62,
                4 => 0.80,
                5 => 0.88,
                6 => 0.97,
                7 => 0.99,
                8 => 0.99,
                9 => 0.96,
                10 => 0.84,
                11 => 0.60,
                _ => 0.70
            };
            if (date <= DateOnly.FromDateTime(DateTime.Today))
                return shape;
            var ahead = date.DayNumber - DateOnly.FromDateTime(DateTime.Today).DayNumber;
            if (ahead < 30)
                return shape * 0.85;
            if (ahead < 90)
                return shape * 0.55;
            return shape * 0.25;
        }

        private static int StayLength(Random rng)
        {
            var roll = rng.NextDouble();
            if (roll < 0.05) return 2;
            if (roll < 0.15) return 3;
            if (roll < 0.40) return 4;
            if (roll < 0.70) return 7;
            if (roll < 0.90) return 10;
            return 14;
        }

        private static int AnchorDay(Random rng)
        {
            var weights = new[] { 55, 58, 62, 80, 88, 97, 99, 99, 96, 84, 60, 70 };
            var total = weights.Sum();
            var pick = rng.Next(total);
            var month = 1;
            foreach (var weight in weights)
            {
                if (pick < weight)
                    break;
                pick -= weight;
                month++;
            }

            var days = DateTime.DaysInMonth(2024, month);
            return new DateOnly(2024, month, rng.Next(1, days + 1)).DayOfYear;
        }

        private static object GuestDocument(Guest guest) => new
        {
            lastName = guest.Last,
            firstName = guest.First,
            gender = guest.Female ? "F" : "M",
            language = guest.Place.Language,
            dateOfBirth = new DateOnly(guest.BornYear, 6, 15).ToDateTime(TimeOnly.MinValue),
            birthCity = guest.Place.City,
            birthNation = guest.Place.Country,
            nationality = guest.Place.Country,
            nation = guest.Place.Country,
            city = guest.Place.City,
            phone = guest.Place.PhonePrefix + guest.Phone.ToString(CultureInfo.InvariantCulture),
            email = $"{guest.First}.{guest.Last}.{guest.Phone}@example.com".Replace(" ", "", StringComparison.Ordinal).ToLowerInvariant(),
            notes = guest.Note,
            createdAt = DateTime.UtcNow
        };

        private string Id() => "r" + (++_ids).ToString(CultureInfo.InvariantCulture);

        private void RememberDesk(string role, string nodeId, string path, int port, string[] houses) =>
            Desks.Add(new DeskInfo(role, nodeId, Path.GetFullPath(path), $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}", houses));

        public void WriteLedgerSnapshots()
        {
            if (!_write)
                return;

            foreach (var (date, lines) in _ledgerDays)
            {
                var dir = Path.Combine(_request.PublisherRoot, "ledger", date.ToString("yyyy", CultureInfo.InvariantCulture), date.ToString("MM", CultureInfo.InvariantCulture), date.ToString("dd", CultureInfo.InvariantCulture));
                Directory.CreateDirectory(dir);
                var snapshot = new
                {
                    date = date.ToDateTime(TimeOnly.MinValue),
                    timestamp = date.ToDateTime(new TimeOnly(23, 0), DateTimeKind.Utc),
                    entries = lines,
                    totalDayBalance = 0m,
                    sequenceAt = lines.Count
                };
                File.WriteAllText(Path.Combine(dir, "_snapshot.json"), JsonSerializer.Serialize(snapshot, DocJson));
            }

            foreach (var (bookingId, ids) in _bookingLedger)
            {
                var path = Path.Combine(_request.PublisherRoot, "bookings", bookingId, "_ledger_index.json");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(ids, DocJson));
            }
        }
    }

    private sealed class Store
    {
        private readonly Dictionary<string, Dictionary<string, string>> _index = new(StringComparer.Ordinal);
        private readonly bool _write;
        public string Root { get; }

        public Store(string root, bool write)
        {
            Root = root;
            _write = write;
        }

        public void Put(string collection, string name, string id, object document)
        {
            if (!_write)
                return;
            var dir = Path.Combine(Root, "collections", collection);
            var file = StoreLayout.DocumentPath(dir, id);
            CaseSensitiveFolder.Ensure(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(document, DocJson));
            if (!_index.TryGetValue(collection, out var index))
                _index[collection] = index = new Dictionary<string, string>(StringComparer.Ordinal);
            index[name] = id;
        }

        public void Flush()
        {
            if (!_write)
                return;
            AssignBookingConfirmationNumbers();
            foreach (var (collection, index) in _index)
            {
                var withMeta = new Dictionary<string, string>(index, StringComparer.Ordinal)
                {
                    ["_metadata"] = JsonSerializer.Serialize(new
                    {
                        version = "1",
                        lastUpdated = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                        entryCount = index.Count
                    })
                };
                var collectionDir = Path.Combine(Root, "collections", collection);
                File.WriteAllText(Path.Combine(collectionDir, "_index.json"), JsonSerializer.Serialize(withMeta, DocJson));
                WriteReadCache(collectionDir);
            }
        }

        private void AssignBookingConfirmationNumbers()
        {
            var dir = Path.Combine(Root, "collections", "bookings");
            if (!Directory.Exists(dir))
                return;

            var rows = new List<(string Path, string Id, JsonObject Document, DateTime Sort)>();
            foreach (var file in Directory.GetFiles(dir, "*.json", SearchOption.AllDirectories))
            {
                if (StoreLayout.IsCollectionMetaFile(Path.GetFileName(file)))
                    continue;
                var document = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
                rows.Add((file, Path.GetFileNameWithoutExtension(file), document, ConfirmationSortTime(document)));
            }

            rows.Sort((left, right) =>
            {
                var compared = left.Sort.CompareTo(right.Sort);
                return compared != 0 ? compared : string.Compare(left.Id, right.Id, StringComparison.Ordinal);
            });

            long next = 1;
            foreach (var row in rows)
            {
                var current = ReadConfirmationNumber(row.Document);
                if (current > 0)
                {
                    if (current >= next)
                        next = current + 1;
                    continue;
                }

                row.Document["confirmationNumber"] = next++;
                File.WriteAllText(row.Path, row.Document.ToJsonString(DocJson));
            }

            var seqDir = Path.Combine(Root, "collections", "booking_confirmation_seq");
            Directory.CreateDirectory(seqDir);
            const string seqId = "seq";
            File.WriteAllText(Path.Combine(seqDir, seqId + ".json"), JsonSerializer.Serialize(new { next }, DocJson));
            File.WriteAllText(Path.Combine(seqDir, "_index.json"), JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["next"] = seqId,
                ["_metadata"] = JsonSerializer.Serialize(new { version = "1", lastUpdated = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture), entryCount = 1 })
            }, DocJson));
            WriteReadCache(seqDir);
            if (!_index.ContainsKey("booking_confirmation_seq"))
                _index["booking_confirmation_seq"] = new Dictionary<string, string>(StringComparer.Ordinal) { ["next"] = seqId };
        }

        private static DateTime ConfirmationSortTime(JsonObject document)
        {
            if (TryReadDateTime(document, "entryTime", out var entry))
                return entry;
            if (TryReadDateTime(document, "arrivalDate", out var arrival))
                return arrival;
            return DateTime.MinValue;
        }

        private static bool TryReadDateTime(JsonObject document, string name, out DateTime value)
        {
            value = DateTime.MinValue;
            var text = document[name]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(text))
                return false;
            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out value))
                return true;
            if (DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                value = day.ToDateTime(TimeOnly.MinValue);
                return true;
            }

            return false;
        }

        private static long ReadConfirmationNumber(JsonObject document)
        {
            if (!document.TryGetPropertyValue("confirmationNumber", out var node) || node is not JsonValue value)
                return 0;
            if (value.TryGetValue<long>(out var number))
                return number;
            if (value.TryGetValue<int>(out var smaller))
                return smaller;
            return 0;
        }

        private static void WriteReadCache(string collectionDir)
        {
            if (!Directory.Exists(collectionDir))
                return;

            var documents = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            var files = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var file in Directory.GetFiles(collectionDir, "*.json", SearchOption.AllDirectories))
            {
                if (StoreLayout.IsCollectionMetaFile(Path.GetFileName(file)))
                    continue;
                var id = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                documents[id] = JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(file));
                var info = new FileInfo(file);
                files[id] = new { length = info.Length, writeTicks = info.LastWriteTimeUtc.Ticks };
            }

            var payload = new
            {
                version = 2,
                entryCount = documents.Count,
                documents,
                files
            };
            File.WriteAllText(Path.Combine(collectionDir, StoreLayout.CacheFileName), JsonSerializer.Serialize(payload, DocJson));
        }
    }

    private static string[] Female(string language) => language switch
    {
        "de" => ["Anna", "Lena", "Klara", "Mia"],
        "fr" => ["Camille", "Louise", "Chloé", "Inès"],
        "es" => ["Lucía", "Marta", "Sofía", "Elena"],
        "nl" => ["Sanne", "Fleur", "Noor", "Lotte"],
        _ => ["Giulia", "Chiara", "Elena", "Martina"]
    };

    private static string[] Male(string language) => language switch
    {
        "de" => ["Lukas", "Jonas", "Felix", "Paul"],
        "fr" => ["Louis", "Hugo", "Arthur", "Adam"],
        "es" => ["Hugo", "Martín", "Pablo", "Javier"],
        "nl" => ["Daan", "Sem", "Luuk", "Finn"],
        _ => ["Luca", "Marco", "Andrea", "Matteo"]
    };

    private static string[] Last(string language) => language switch
    {
        "de" => ["Keller", "Wagner", "Bauer", "Hofmann"],
        "fr" => ["Laurent", "Moreau", "Bernard", "Petit"],
        "es" => ["García", "López", "Martín", "Navarro"],
        "nl" => ["de Vries", "Jansen", "Bakker", "Visser"],
        _ => ["Rossi", "Bianchi", "Ferrari", "Romano"]
    };

    private static readonly Place[] Places =
    [
        new("Italy", "it", "Verona", "+39"),
        new("Italy", "it", "Bologna", "+39"),
        new("Germany", "de", "München", "+49"),
        new("Germany", "de", "Hamburg", "+49"),
        new("France", "fr", "Lyon", "+33"),
        new("Spain", "es", "Valencia", "+34"),
        new("Netherlands", "nl", "Amsterdam", "+31"),
        new("Austria", "de", "Salzburg", "+43")
    ];

    private sealed record Building(string Name, string Comment);
    private sealed record Rental(string Name, decimal Price, double Chance, bool HighSeasonOnly, bool PerDay);
    private sealed record Place(string Country, string Language, string City, string PhonePrefix);
    private sealed record Guest(string Id, string First, string Last, bool Female, Place Place, int BornYear, int Phone, string? Note);
    private sealed record Returner(Guest Guest, List<Guest> Companions, int Anchor, int Nights, int Room);

    private sealed class Room(string id, string name, string floor, int capacity, string house)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public string Floor { get; } = floor;
        public int Capacity { get; } = capacity;
        public string House { get; } = house;
        public List<string> Neighbors { get; } = [];
    }
}

public sealed record ResortRequest(
    string DemoRoot,
    DateOnly Start,
    DateOnly End,
    int Buildings,
    int RoomsPerBuilding,
    double Occupancy,
    double Returning,
    int Seed,
    bool Replace,
    bool Feed,
    int PublisherPort)
{
    public string PublisherRoot => Path.Combine(DemoRoot, "publisher");
    public string PublisherUrl => "http://127.0.0.1:" + PublisherPort.ToString(CultureInfo.InvariantCulture);

    public static ResortRequest Parse(string[] args)
    {
        string? root = null;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var start = today.AddYears(-10);
        var end = today.AddMonths(6);
        var buildings = 5;
        var rooms = 100;
        var occupancy = 0.78;
        var returning = 0.20;
        var seed = 20261213;
        var replace = false;
        var feed = true;
        var port = 5080;
        var startSet = false;
        var endSet = false;

        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new InvalidOperationException($"Missing value for {args[i]}");
            switch (args[i])
            {
                case "--resort": break;
                case "--data-root": root = Next(); break;
                case "--start": start = DateOnly.Parse(Next()); startSet = true; break;
                case "--end": end = DateOnly.Parse(Next()); endSet = true; break;
                case "--buildings": buildings = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--rooms-per-building": rooms = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--occupancy": occupancy = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--returning": returning = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--years":
                    var years = int.Parse(Next(), CultureInfo.InvariantCulture);
                    if (!startSet)
                        start = today.AddYears(-years);
                    break;
                case "--ahead-months":
                    if (!endSet)
                        end = today.AddMonths(int.Parse(Next(), CultureInfo.InvariantCulture));
                    else
                        Next();
                    break;
                case "--seed": seed = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--port": port = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--replace": replace = true; break;
                case "--skip-feed": feed = false; break;
                default: throw new InvalidOperationException($"Unknown argument {args[i]}");
            }
        }

        if (string.IsNullOrWhiteSpace(root))
            throw new InvalidOperationException("Pass --data-root.");
        return new ResortRequest(root, start, end, buildings, rooms, occupancy, returning, seed, replace, feed, port);
    }
}

public sealed record ResortResult(
    string HotelName,
    string DemoRoot,
    string PublisherRoot,
    DateOnly Start,
    DateOnly End,
    int Buildings,
    int RoomsPerBuilding,
    double TargetOccupancy,
    double HistoryOccupancy,
    double ReturningGuests,
    int ReturningGuestCards,
    int ReturningStays,
    int Stays,
    int Guests,
    long FeedHead,
    string Secret,
    List<DeskInfo> Desks,
    long WriteMilliseconds);

public sealed record DeskInfo(string Role, string NodeId, string DataRoot, string Url, string[] Houses);
