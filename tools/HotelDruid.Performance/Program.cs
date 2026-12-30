using System.Diagnostics;
using System.Text.Json;

namespace HotelDruid.Performance;

static class Program
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is "-h" or "--help")
            {
                Console.WriteLine("HotelDruid.Performance measure --out <file> --desk name=url [--desk ...] [--screen name] [--catch-up] [--changes] [--skip-lookup name]");
                Console.WriteLine("HotelDruid.Performance report --hotel <Load-DemoHotel.md> --resort-md <Load-DemoResort.md> --local <file> [--resort <file>] [--generated-belvedere <seconds>] [--generated-resort <seconds>]");
                return args.Length == 0 ? 1 : 0;
            }

            return args[0] switch
            {
                "measure" => await MeasureAsync(args.Skip(1).ToArray()),
                "report" => Report(args.Skip(1).ToArray()),
                _ => throw new InvalidOperationException($"Unknown command {args[0]}.")
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    static async Task<int> MeasureAsync(string[] args)
    {
        string? outPath = null;
        var desks = new List<DeskTarget>();
        var screens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipLookup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var catchUp = false;
        var changes = false;
        var catchUpHours = 24;
        var roomsRepeat = 0;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new InvalidOperationException($"Missing value for {args[i]}");
            switch (args[i])
            {
                case "--out": outPath = Next(); break;
                case "--desk":
                    var pair = Next().Split('=', 2);
                    if (pair.Length != 2 || pair[0].Length == 0 || pair[1].Length == 0)
                        throw new InvalidOperationException("A desk is name=url.");
                    desks.Add(new DeskTarget { Name = pair[0], Url = pair[1].TrimEnd('/') });
                    break;
                case "--screen": screens.Add(Next()); break;
                case "--skip-lookup": skipLookup.Add(Next()); break;
                case "--catch-up": catchUp = true; break;
                case "--changes": changes = true; break;
                case "--catch-up-hours": catchUpHours = int.Parse(Next()); break;
                case "--rooms-repeat": roomsRepeat = int.Parse(Next()); break;
                default: throw new InvalidOperationException($"Unknown argument {args[i]}.");
            }
        }
        if (outPath is null || desks.Count == 0)
            throw new InvalidOperationException("--out and at least one --desk are required.");

        var report = new MeasureReport
        {
            TakenAt = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm"),
            Machine = Environment.MachineName
        };
        using var http = new HttpClient { Timeout = TimeSpan.FromHours(3) };
        try
        {
            if (catchUp && desks.Count > 1)
                report.CatchUpMilliseconds = await WaitUntilCaughtUpAsync(http, desks[0], desks.Skip(1).ToList(), TimeSpan.FromHours(catchUpHours));

            foreach (var desk in desks)
            {
                var measured = new DeskReport { Name = desk.Name, Url = desk.Url };
                try
                {
                    var link = await ApiMeasure.LinkAsync(http, desk.Url);
                    measured.Role = link.Role;
                    measured.Houses = link.Houses;
                }
                catch (Exception ex)
                {
                    measured.Role = "local";
                    report.Checks.Add($"{desk.Name} has no hotel link ({ex.Message}).");
                }

                if (!skipLookup.Contains(desk.Name))
                {
                    Console.WriteLine($"Lookup {desk.Name} {desk.Url}");
                    measured.Lookups = await ApiMeasure.LookupAllAsync(http, desk.Url);
                    Console.WriteLine($"Lookup again {desk.Name}");
                    measured.LookupsAgain = await ApiMeasure.LookupAllAsync(http, desk.Url);
                    if (measured.Lookups.Any(item => item.Error is not null) || measured.LookupsAgain.Any(item => item.Error is not null))
                        report.Passed = false;
                }
                report.Desks.Add(measured);
            }

            if (changes)
                await ChangesAsync(http, desks, report);

            if (roomsRepeat > 0)
            {
                var desk = desks[0];
                Console.WriteLine($"Rooms repeat {desk.Name}");
                var passed = await Screens.RepeatRoomChangeAsync(desk.Url, roomsRepeat);
                if (passed != roomsRepeat)
                {
                    report.Passed = false;
                    report.Checks.Add($"Rooms repeat passed {passed} of {roomsRepeat}.");
                }
            }

            foreach (var desk in desks.Where(desk => screens.Contains(desk.Name)))
            {
                Console.WriteLine($"Screens {desk.Name}");
                var includeLink = !string.Equals(report.Desks.First(item => item.Name == desk.Name).Role, "local", StringComparison.OrdinalIgnoreCase);
                var screenReports = await Screens.RunAsync(desk.Url, includeLink);
                report.Desks.First(item => item.Name == desk.Name).Screens = screenReports;
                if (screenReports.Any(item => item.Error is not null || item.Validated == false))
                    report.Passed = false;
            }

            if (desks.Count > 1)
                await ScopeAsync(http, desks, report);
        }
        catch (Exception ex)
        {
            report.Passed = false;
            report.Checks.Add(ex.Message);
            Console.Error.WriteLine(ex);
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(report, Json));
        Console.WriteLine(report.Passed ? $"Passed. Wrote {outPath}" : $"Failed. Wrote {outPath}");
        return report.Passed ? 0 : 1;
    }

    static async Task ChangesAsync(HttpClient http, List<DeskTarget> desks, MeasureReport report)
    {
        var origin = desks[0];
        var originReport = report.Desks.First(item => item.Name == origin.Name);
        Console.WriteLine($"Change on {origin.Name}");
        var room = await ApiMeasure.ChangeRoomAsync(http, origin.Url, null);
        var guest = await ApiMeasure.ChangeGuestAsync(http, origin.Url);
        var stay = await ApiMeasure.ChangeStayAsync(http, origin.Url, room.House, room.Id);
        if (stay.House is null && stay.RoomId is not null)
        {
            var rooms = await ApiMeasure.RoomsAsync(http, origin.Url);
            stay.House = rooms.FirstOrDefault(item => string.Equals(item["Id"]?.ToString().Trim('"'), stay.RoomId, StringComparison.Ordinal))?["HouseNumber"]?.ToString().Trim('"');
        }
        originReport.Changes.Add(room);
        originReport.Changes.Add(guest);
        originReport.Changes.Add(stay);
        foreach (var change in originReport.Changes)
        {
            report.Checks.Add(change.Validated
                ? $"{origin.Name} saved a {change.Entity.ToLowerInvariant()} and the following read matched."
                : $"{origin.Name} could not confirm the {change.Entity.ToLowerInvariant()} change. {change.Error}");
            if (!change.Validated)
                report.Passed = false;
        }

        if (desks.Count == 1)
            return;

        var others = desks.Skip(1).ToList();
        await PropagateAsync(http, origin, others, report, room, "/api/rooms/", "Comments", room.House, houseScoped: true);
        await PropagateAsync(http, origin, others, report, guest, "/api/clients/", "Notes", null, houseScoped: false);
        await PropagateAsync(http, origin, others, report, stay, "/api/bookings/by-id/", "Notes", stay.House, houseScoped: true);
    }

    static async Task PropagateAsync(HttpClient http, DeskTarget origin, List<DeskTarget> others, MeasureReport report, ChangeReport change, string pathPrefix, string field, string? house, bool houseScoped)
    {
        if (!change.Validated || string.IsNullOrWhiteSpace(change.Id))
        {
            report.Passed = false;
            return;
        }

        foreach (var desk in others)
        {
            var deskReport = report.Desks.First(item => item.Name == desk.Name);
            var keepsHouse = !houseScoped || deskReport.Houses.Count == 0 || (house is not null && deskReport.Houses.Contains(house, StringComparer.OrdinalIgnoreCase));
            if (!keepsHouse)
            {
                var status = await ApiMeasure.GetStatusAsync(http, desk.Url + pathPrefix + Uri.EscapeDataString(change.Id));
                var isolated = status == 404;
                report.Propagations.Add(new PropagationReport
                {
                    Entity = change.Entity,
                    Origin = origin.Name,
                    Destination = desk.Name,
                    Milliseconds = 0,
                    Validated = isolated,
                    Error = isolated ? "This desk does not keep that building." : "HTTP " + status
                });
                report.Checks.Add(isolated
                    ? $"{desk.Name} does not keep the {change.Entity.ToLowerInvariant()} from another building."
                    : $"{desk.Name} returned HTTP {status} for a {change.Entity.ToLowerInvariant()} it should not keep.");
                if (!isolated)
                    report.Passed = false;
                continue;
            }

            var seen = await ApiMeasure.WaitForFieldAsync(
                http, desk.Url, change.Entity, origin.Name, desk.Name,
                pathPrefix + Uri.EscapeDataString(change.Id), field, change.Marker, TimeSpan.FromMinutes(3));
            report.Propagations.Add(seen);
            report.Checks.Add(seen.Validated
                ? $"{desk.Name} showed the {change.Entity.ToLowerInvariant()} change from {origin.Name}."
                : $"{desk.Name} did not show the {change.Entity.ToLowerInvariant()} change. {seen.Error}");
            if (!seen.Validated)
                report.Passed = false;
        }
    }

    static async Task ScopeAsync(HttpClient http, List<DeskTarget> desks, MeasureReport report)
    {
        var publisher = desks[0];
        List<System.Text.Json.Nodes.JsonObject> published;
        try
        {
            published = await ApiMeasure.RoomsAsync(http, publisher.Url);
        }
        catch (Exception ex)
        {
            report.Passed = false;
            report.Checks.Add("The publisher room list could not be read. " + ex.Message);
            return;
        }

        foreach (var desk in desks.Skip(1))
        {
            var info = report.Desks.First(item => item.Name == desk.Name);
            List<System.Text.Json.Nodes.JsonObject> rooms;
            try
            {
                rooms = await ApiMeasure.RoomsAsync(http, desk.Url);
            }
            catch (Exception ex)
            {
                report.Passed = false;
                report.Checks.Add($"{desk.Name} room list failed. {ex.Message}");
                continue;
            }

            if (info.Houses.Count == 0)
            {
                var matched = rooms.Count == published.Count;
                report.Checks.Add(matched
                    ? $"{desk.Name} lists every room ({rooms.Count})."
                    : $"{desk.Name} lists {rooms.Count} rooms and the publisher lists {published.Count}.");
                if (!matched)
                    report.Passed = false;
                continue;
            }

            var foreign = rooms.Count(room =>
            {
                var house = room["HouseNumber"]?.ToString().Trim('"');
                return house is null || !info.Houses.Contains(house, StringComparer.OrdinalIgnoreCase);
            });
            var expected = published.Count(room => info.Houses.Contains(room["HouseNumber"]?.ToString().Trim('"') ?? "", StringComparer.OrdinalIgnoreCase));
            var ok = foreign == 0 && rooms.Count == expected;
            report.Checks.Add(ok
                ? $"{desk.Name} lists only {string.Join(", ", info.Houses)} ({rooms.Count} rooms)."
                : $"{desk.Name} has {foreign} rooms from another building, and {rooms.Count} rooms against {expected} on the publisher.");
            if (!ok)
                report.Passed = false;
        }
    }

    static async Task<long> WaitUntilCaughtUpAsync(HttpClient http, DeskTarget publisher, List<DeskTarget> subscribers, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < timeout)
        {
            var head = (await ApiMeasure.LinkAsync(http, publisher.Url)).Head;
            var quiet = true;
            foreach (var desk in subscribers)
            {
                var cursor = (await ApiMeasure.LinkAsync(http, desk.Url)).Cursor;
                Console.WriteLine($"  {desk.Name} cursor {cursor} of {head}");
                if (cursor < head)
                    quiet = false;
            }
            if (quiet)
            {
                var again = (await ApiMeasure.LinkAsync(http, publisher.Url)).Head;
                if (again == head)
                {
                    Console.WriteLine($"Caught up in {clock.Elapsed}.");
                    return clock.ElapsedMilliseconds;
                }
            }
            await Task.Delay(TimeSpan.FromSeconds(15));
        }

        throw new TimeoutException($"The desks were still copying the publisher after {timeout}.");
    }

    static int Report(string[] args)
    {
        string? hotel = null;
        string? resortMd = null;
        string? local = null;
        var resortParts = new List<string>();
        long belvedereSeconds = -1;
        long resortSeconds = -1;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new InvalidOperationException($"Missing value for {args[i]}");
            switch (args[i])
            {
                case "--hotel": hotel = Next(); break;
                case "--resort-md": resortMd = Next(); break;
                case "--local": local = Next(); break;
                case "--resort": resortParts.Add(Next()); break;
                case "--generated-belvedere": belvedereSeconds = long.Parse(Next()); break;
                case "--generated-resort": resortSeconds = long.Parse(Next()); break;
                default: throw new InvalidOperationException($"Unknown argument {args[i]}.");
            }
        }
        if (hotel is null || local is null)
            throw new InvalidOperationException("--hotel and --local are required.");
        if (resortMd is null && resortParts.Count > 0)
            throw new InvalidOperationException("--resort-md is required when --resort is given.");

        var localReport = JsonSerializer.Deserialize<MeasureReport>(File.ReadAllText(local), Json) ?? new MeasureReport();
        var resortReport = new MeasureReport();
        foreach (var part in resortParts)
        {
            var parsed = JsonSerializer.Deserialize<MeasureReport>(File.ReadAllText(part), Json) ?? new MeasureReport();
            Merge(resortReport, parsed);
        }
        var markdown = ReportWriter.Write(localReport, resortReport, belvedereSeconds, resortSeconds);
        ReportWriter.Replace(hotel, markdown);
        if (resortMd is not null)
        {
            ReportWriter.Replace(resortMd, markdown);
            Console.WriteLine($"Wrote the performance section into {hotel} and {resortMd}");
        }
        else
        {
            Console.WriteLine($"Wrote the performance section into {hotel}");
        }
        return 0;
    }

    static void Merge(MeasureReport into, MeasureReport part)
    {
        if (string.IsNullOrWhiteSpace(into.TakenAt))
            into.TakenAt = part.TakenAt;
        into.Machine = part.Machine;
        into.Passed = into.Passed && part.Passed;
        if (part.CatchUpMilliseconds >= 0)
            into.CatchUpMilliseconds = part.CatchUpMilliseconds;
        into.Checks.AddRange(part.Checks);
        into.Propagations.AddRange(part.Propagations);
        foreach (var desk in part.Desks)
        {
            var existing = into.Desks.FirstOrDefault(item => item.Name == desk.Name);
            if (existing is null)
            {
                into.Desks.Add(desk);
                continue;
            }
            if (desk.Lookups.Count > 0)
                existing.Lookups = desk.Lookups;
            if (desk.LookupsAgain.Count > 0)
                existing.LookupsAgain = desk.LookupsAgain;
            if (desk.Changes.Count > 0)
                existing.Changes = desk.Changes;
            if (desk.Screens.Count > 0)
                existing.Screens = desk.Screens;
            if (desk.Houses.Count > 0)
                existing.Houses = desk.Houses;
            if (!string.IsNullOrWhiteSpace(desk.Role))
                existing.Role = desk.Role;
        }
    }
}
