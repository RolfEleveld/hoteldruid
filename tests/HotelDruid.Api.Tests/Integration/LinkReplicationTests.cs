using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using HotelDruid.Api;
using HotelDruid.Api.Services;
using HotelDruid.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;

namespace HotelDruid.Api.Tests.Integration;

[Collection("Sequential")]
public class LinkReplicationTests : IAsyncLifetime
{
    private const string Secret = "test-secret";
    private readonly List<HotelNode> _nodes = new();
    private HotelNode _publisher = null!;
    private HotelNode _north = null!;
    private HotelNode _east = null!;

    public async Task InitializeAsync()
    {
        _publisher = await HotelNode.Start();
        _north = await HotelNode.Start();
        _east = await HotelNode.Start();
        _nodes.Add(_publisher);
        _nodes.Add(_north);
        _nodes.Add(_east);

        await Save(_publisher, Settings("publisher", "publisher", ""));
        await Save(_north, Settings("subscriber", "north", "http://127.0.0.1:9"));
        await Save(_east, Settings("subscriber", "east", _publisher.Url, "East"));
    }

    public async Task DisposeAsync()
    {
        foreach (var node in _nodes)
            await node.DisposeAsync();
    }

    [Fact]
    public async Task Three_desks_share_one_stay_and_refuse_the_overlap()
    {
        var eastQuiet = await Sync(_east);
        Assert.Equal("quiet", eastQuiet.Tone);
        Assert.True(eastQuiet.PublisherReachable);
        Assert.Equal(0, eastQuiet.SentLastMinute);
        Assert.Equal(0, eastQuiet.ReceivedLastMinute);

        var publisherQuiet = await Status(_publisher);
        Assert.Equal("quiet", publisherQuiet.Tone);
        Assert.Contains(publisherQuiet.Subscribers, peer => peer.NodeId == "east" && peer.Alive);
        Assert.Equal(0, publisherQuiet.SentLastMinute);
        Assert.Equal(0, publisherQuiet.ReceivedLastMinute);

        var west = await CreateRoom(_north, "West-1", "West");
        var missed = await _north.Http.PostAsync("/api/link/sync", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, missed.StatusCode);
        var down = await Status(_north);
        Assert.Equal("down", down.Tone);
        Assert.True(down.Pending > 0);

        await Save(_north, Settings("subscriber", "north", _publisher.Url));
        var caughtUp = await Sync(_north);
        Assert.Equal(0, caughtUp.Pending);
        var westOnPublisher = await Rooms(_publisher);
        Assert.Single(westOnPublisher, room => room.Name == "West-1");

        var eastRoom = await CreateRoom(_north, "East-1", "East");
        var guest = await CreateClient(_north, "Rossi");
        await Sync(_north);
        await Sync(_east);

        var eastRooms = await Rooms(_east);
        Assert.Contains(eastRooms, room => room.Name == "East-1" && room.House == "East");
        Assert.DoesNotContain(eastRooms, room => room.Name == "West-1");
        Assert.Contains(await Clients(_east), client => client.Id == guest);

        await Save(_east, Settings("subscriber", "east", "http://127.0.0.1:9", "East"));
        var stay = await CreateStay(_north, eastRoom, guest);
        await Sync(_north);

        var publisherBookings = await Bookings(_publisher);
        Assert.Contains(publisherBookings, booking => booking.Id == stay);

        var loser = await CreateStay(_east, eastRoom, guest);
        await Save(_east, Settings("subscriber", "east", _publisher.Url, "East"));
        var refused = await Sync(_east);
        await Sync(_east);
        var eastBookings = await Bookings(_east);
        Assert.Contains(eastBookings, booking => booking.Id == stay);

        var winnerLines = await Ledger(_publisher, stay);
        Assert.NotEmpty(winnerLines);
        var eastLines = await Ledger(_east, stay);
        Assert.Equal(winnerLines.Select(line => line.Id).OrderBy(id => id), eastLines.Select(line => line.Id).OrderBy(id => id));

        var deskOverlap = await _east.Http.PostAsJsonAsync("/api/bookings", new
        {
            Year = 2026,
            ClientId = guest,
            RoomId = eastRoom,
            Status = "Confirmed",
            ArrivalDate = "2026-12-12",
            DepartureDate = "2026-12-15",
            PrepaidAmount = 100
        });
        Assert.Equal(HttpStatusCode.Conflict, deskOverlap.StatusCode);

        Assert.Contains(refused.Conflicts, conflict => conflict.Reason == "booking-overlap" && conflict.WinnerId == stay);
        Assert.Contains(refused.Conflicts, conflict => conflict.Reason == "booking-rejected");
        Assert.DoesNotContain(await Bookings(_publisher), booking => booking.Id == loser);
        Assert.DoesNotContain(await Bookings(_north), booking => booking.Id == loser);
        Assert.Contains(await Bookings(_east), booking => booking.Id == loser);
        Assert.Empty(await Ledger(_publisher, loser));

        var head = (await Status(_publisher)).Head;
        await Sync(_east);
        Assert.Equal(head, (await Status(_publisher)).Head);

        using var logRequest = new HttpRequestMessage(HttpMethod.Post, "/api/link/log");
        logRequest.Headers.TryAddWithoutValidation("X-HotelDruid-Link", Secret);
        logRequest.Content = JsonContent.Create(new LinkLogLine { Source = "desk", Text = "night audit started" });
        using var log = await _north.Http.SendAsync(logRequest);
        Assert.Equal(HttpStatusCode.Accepted, log.StatusCode);
        await Sync(_north);
        await Sync(_east);
        Assert.True(Directory.Exists(Path.Combine(_east.Root, "link", "siem")));
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(_east.Root, "link", "siem")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disconnecting_discards_an_open_feed_poll(bool disable)
    {
        var room = await CreateRoom(_publisher, "Late-room", "East");
        using var feedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/link/feed?after=0");
        feedRequest.Headers.TryAddWithoutValidation("X-HotelDruid-Link", Secret);
        using var feedResponse = await _publisher.Http.SendAsync(feedRequest);
        feedResponse.EnsureSuccessStatusCode();
        var feed = await feedResponse.Content.ReadAsStringAsync();

        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var proxy = builder.Build();
        proxy.Run(async context =>
        {
            context.Response.ContentType = "application/json";
            if (context.Request.Path == "/api/link/feed")
            {
                entered.TrySetResult(true);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
                try
                {
                    await release.Task.WaitAsync(linked.Token);
                    await context.Response.WriteAsync(feed);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                }
                return;
            }

            var body = context.Request.Path == "/api/link/push" ? "[]" : "{}";
            await context.Response.WriteAsync(body);
        });

        await proxy.StartAsync();
        Task<HttpResponseMessage>? pending = null;
        try
        {
            var proxyUrl = proxy.Urls.Single().TrimEnd('/');
            await Save(_north, Settings("subscriber", "north", proxyUrl));
            pending = _north.Http.PostAsync("/api/link/sync", JsonContent.Create(new { }));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));

            var disconnected = disable
                ? Settings("off", "north", proxyUrl)
                : Settings("subscriber", "north", "http://127.0.0.1:9");
            disconnected.Enabled = !disable;
            await Save(_north, disconnected);
            release.TrySetResult(true);

            using var completed = await pending.WaitAsync(TimeSpan.FromSeconds(15));

            // Synchronizing while offline waits for any remaining earlier cycle.
            await Save(_north, Settings("subscriber", "north", "http://127.0.0.1:9"));
            using var offline = await _north.Http.PostAsync("/api/link/sync", JsonContent.Create(new { }));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, offline.StatusCode);
            Assert.DoesNotContain(await Rooms(_north), item => item.Id == room);
            var status = await Status(_north);
            Assert.Equal(0, status.Cursor);

            await Save(_north, Settings("subscriber", "north", _publisher.Url));
            await Sync(_north);
            Assert.Contains(await Rooms(_north), item => item.Id == room);
        }
        finally
        {
            release.TrySetResult(true);
        }
    }

    private async Task<LinkStatus> Sync(HotelNode node)
    {
        var response = await node.Http.PostAsync("/api/link/sync", JsonContent.Create(new { }));
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonSerializer.Deserialize<LinkStatus>(body, Json)!;
    }

    private async Task<LinkStatus> Status(HotelNode node)
        => (await node.Http.GetFromJsonAsync<LinkStatus>("/api/link/status", Json))!;

    private async Task Save(HotelNode node, LinkSettings settings)
    {
        var response = await node.Http.PutAsJsonAsync("/api/link/settings", settings, Json);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
    }

    private static LinkSettings Settings(string role, string nodeId, string publisherUrl, string? house = null) => new()
    {
        Enabled = true,
        Role = role,
        NodeId = nodeId,
        PublisherUrl = publisherUrl,
        Token = Secret,
        Houses = string.IsNullOrWhiteSpace(house) ? new List<string>() : new List<string> { house },
        AckTimeoutSeconds = 5,
        PollSeconds = 3600,
        AliveWindowSeconds = 60
    };

    private async Task<string> CreateRoom(HotelNode node, string name, string house)
    {
        var response = await node.Http.PostAsJsonAsync("/api/rooms", new { Name = name, Capacity = 2, HouseNumber = house });
        return await Id(response);
    }

    private async Task<string> CreateClient(HotelNode node, string lastName)
    {
        var response = await node.Http.PostAsJsonAsync("/api/clients", new { LastName = lastName });
        return await Id(response);
    }

    private async Task<string> CreateStay(HotelNode node, string roomId, string clientId)
    {
        var response = await node.Http.PostAsJsonAsync("/api/bookings", new
        {
            Year = 2026,
            ClientId = clientId,
            RoomId = roomId,
            Status = "Confirmed",
            ArrivalDate = "2026-12-12",
            DepartureDate = "2026-12-15",
            PrepaidAmount = 100
        });
        return await Id(response);
    }

    private async Task<List<RoomRow>> Rooms(HotelNode node)
    {
        var rows = await node.Http.GetFromJsonAsync<List<RoomRow>>("/api/rooms", Json);
        return rows ?? new List<RoomRow>();
    }

    private async Task<List<IdRow>> Clients(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/clients", Json) ?? new List<IdRow>();

    private async Task<List<IdRow>> Bookings(HotelNode node)
        => await node.Http.GetFromJsonAsync<List<IdRow>>("/api/bookings?year=2026", Json) ?? new List<IdRow>();

    private async Task<List<LedgerRow>> Ledger(HotelNode node, string bookingId)
        => await node.Http.GetFromJsonAsync<List<LedgerRow>>($"/api/ledger/lines?from=2020-01-01&to=2030-01-01&bookingId={bookingId}", Json)
            ?? new List<LedgerRow>();

    private static async Task<string> Id(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        return json.RootElement.GetProperty("Id").GetString()!;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed class RoomRow
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? HouseNumber { get; set; }
        public string? House => HouseNumber;
    }

    private sealed class IdRow
    {
        public string? Id { get; set; }
    }

    private sealed class LedgerRow
    {
        public string? Id { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
    }
}

public sealed class HotelNode : IAsyncDisposable
{
    public string Root { get; }
    public string Url { get; }
    public HttpClient Http { get; }
    private readonly Process _process;
    private readonly StringBuilder _log = new();

    private HotelNode(string root, string url, Process process)
    {
        Root = root;
        Url = url;
        _process = process;
        Http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromSeconds(30) };
    }

    public static Task<HotelNode> Start() => Start(FreePort());

    public static async Task<HotelNode> Start(int port)
    {
        Exception? last = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var chosen = port == 0 ? FreePort() : port;
            try
            {
                return await StartOnce(chosen);
            }
            catch (Exception ex) when (port == 0)
            {
                last = ex;
            }
        }

        throw new InvalidOperationException("The hotel did not start on a free loopback port.", last);
    }

    private static async Task<HotelNode> StartOnce(int port)
    {
        var root = Path.Combine(Path.GetTempPath(), "hoteldruid-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dll = typeof(FileKeyValueStore).Assembly.Location;
        var start = new ProcessStartInfo("dotnet", $"exec \"{dll}\"")
        {
            WorkingDirectory = Path.GetDirectoryName(dll)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["HOTELDRUID_DATAROOT"] = root;
        start.Environment["ASPNETCORE_URLS"] = $"http://127.0.0.1:{port}";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
        start.Environment["HOTELDRUID_CACHE"] = "false";
        var process = Process.Start(start) ?? throw new InvalidOperationException("The hotel process did not start.");
        var node = new HotelNode(root, $"http://127.0.0.1:{port}", process);
        process.OutputDataReceived += (_, args) => node.Remember(args.Data);
        process.ErrorDataReceived += (_, args) => node.Remember(args.Data);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await node.WaitUntilReady();
            return node;
        }
        catch
        {
            await node.DisposeAsync();
            throw;
        }
    }

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        if (!_process.HasExited)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync();
        }

        _process.Dispose();
        try
        {
            if (Directory.Exists(Root))
                Directory.Delete(Root, true);
        }
        catch
        {
        }
    }

    private async Task WaitUntilReady()
    {
        var deadline = DateTime.UtcNow.AddSeconds(40);
        while (DateTime.UtcNow < deadline)
        {
            if (_process.HasExited)
                throw new InvalidOperationException($"Hotel on {Url} exited {_process.ExitCode}. {Tail()}");
            try
            {
                var response = await Http.GetAsync("/api/status");
                if (response.IsSuccessStatusCode)
                    return;
            }
            catch
            {
            }

            await Task.Delay(250);
        }

        throw new TimeoutException($"Hotel on {Url} did not answer. {Tail()}");
    }

    private void Remember(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return;
        lock (_log)
        {
            if (_log.Length > 8000)
                _log.Remove(0, 2000);
            _log.AppendLine(line);
        }
    }

    private string Tail()
    {
        lock (_log)
            return _log.ToString();
    }
}

[Collection("Sequential")]
public class LinkOffTests : IAsyncLifetime
{
    private WebApplicationFactory<Program> _factory = null!;
    private HttpClient _client = null!;
    private string _root = null!;

    public Task InitializeAsync()
    {
        _root = Path.Combine(Path.GetTempPath(), "hoteldruid-link-off-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder.UseSetting("DataRoot", _root));
        _client = _factory.CreateClient();
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }
        catch
        {
        }
    }

    [Fact]
    public async Task A_single_hotel_writes_no_link_folder()
    {
        var response = await _client.PostAsJsonAsync("/api/rooms", new { Name = "Only", Capacity = 1, HouseNumber = "Main" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.False(Directory.Exists(Path.Combine(_root, "link")));
        var rooms = await _client.GetFromJsonAsync<JsonElement>("/api/rooms");
        Assert.Equal(1, rooms.GetArrayLength());
    }
}
