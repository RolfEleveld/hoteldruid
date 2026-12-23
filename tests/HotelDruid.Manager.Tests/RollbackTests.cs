using HotelDruid.Manager;

namespace HotelDruid.Manager.Tests;

public class RollbackTests
{
    [Fact]
    public async Task Rollback_all_leaves_a_house_with_no_previous_build_running()
    {
        var root = NewRoot();
        try
        {
            var store = new ManagerStore(root);
            store.Save(new ManagerDocument
            {
                Houses =
                [
                    new ManagerHouse
                    {
                        Name = "gamma",
                        HttpPort = 18080,
                        DataFolder = Path.Combine(root, "gamma"),
                        InstalledLabel = "4.10.9.300",
                        InstalledBuild = 300,
                        PreviousLabel = "previous",
                        PreviousBuild = 0,
                        State = "idle"
                    },
                    new ManagerHouse
                    {
                        Name = "theta",
                        HttpPort = 18081,
                        DataFolder = Path.Combine(root, "theta"),
                        InstalledLabel = null,
                        InstalledBuild = 0,
                        StagedLabel = "4.10.9.300",
                        StagedBuild = 300,
                        State = "staged"
                    }
                ]
            });

            var engine = new Engine(store, new HouseRuntime(store, new HttpClient()), new HttpClient());
            await engine.RollbackAllAsync(CancellationToken.None);

            var saved = store.Load();
            var gamma = saved.Houses.Single(house => house.Name == "gamma");
            Assert.Equal("idle", gamma.State);
            Assert.Equal("4.10.9.300", gamma.InstalledLabel);
            Assert.Equal(Versioning.NoPreviousBuild, gamma.LastError);

            var theta = saved.Houses.Single(house => house.Name == "theta");
            Assert.Equal("staged", theta.State);
            Assert.Equal("4.10.9.300", theta.StagedLabel);
            Assert.Null(theta.LastError);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Rollback_all_leaves_an_unswitched_staged_house_staged()
    {
        var root = NewRoot();
        try
        {
            var store = new ManagerStore(root);
            store.Save(new ManagerDocument
            {
                Houses =
                [
                    new ManagerHouse
                    {
                        Name = "theta",
                        HttpPort = 18082,
                        DataFolder = Path.Combine(root, "theta"),
                        InstalledLabel = null,
                        InstalledBuild = 0,
                        StagedLabel = "4.10.9.300",
                        StagedBuild = 300,
                        State = "staged"
                    }
                ]
            });

            var engine = new Engine(store, new HouseRuntime(store, new HttpClient()), new HttpClient());
            await engine.RollbackAllAsync(CancellationToken.None);

            var theta = store.Load().Houses.Single();
            Assert.Equal("staged", theta.State);
            Assert.Equal("4.10.9.300", theta.StagedLabel);
            Assert.Null(theta.LastError);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Successful_check_clears_a_stale_no_previous_build_error()
    {
        var root = NewRoot();
        var listener = new System.Net.HttpListener();
        var port = FreePort();
        listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        listener.Start();
        var serve = Task.Run(async () =>
        {
            var context = await listener.GetContextAsync();
            var json = """{"version":"4.10.9","build":300,"label":"4.10.9.300","commit":"test","publishedUtc":"2026-12-23T00:00:00Z","packages":{},"container":{"image":"hoteldruid:local","digest":""}}""";
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(bytes);
            context.Response.Close();
        });
        try
        {
            var store = new ManagerStore(root);
            var versionDir = Path.Combine(root, "versions", "4.10.9.300");
            Directory.CreateDirectory(versionDir);
            var exe = Path.Combine(versionDir, OperatingSystem.IsWindows() ? "HotelDruid.Api.exe" : "HotelDruid.Api");
            await File.WriteAllTextAsync(exe, OperatingSystem.IsWindows() ? "" : "#!/bin/sh\nexit 0\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            store.Save(new ManagerDocument
            {
                VersionUrl = $"http://127.0.0.1:{port}/version.json",
                Houses =
                [
                    new ManagerHouse
                    {
                        Name = "gamma",
                        HttpPort = 18083,
                        DataFolder = Path.Combine(root, "gamma"),
                        InstalledLabel = "4.10.9.300",
                        InstalledBuild = 300,
                        State = "idle",
                        LastError = Versioning.NoPreviousBuild
                    }
                ]
            });

            var engine = new Engine(store, new HouseRuntime(store, new HttpClient()), new HttpClient());
            await engine.CheckAsync(stageOnly: true, CancellationToken.None);

            Assert.Null(store.Load().Houses.Single().LastError);
            await serve;
        }
        finally
        {
            listener.Stop();
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Failed_first_switch_needs_attention_instead_of_rolled_back()
    {
        var root = NewRoot();
        try
        {
            var store = new ManagerStore(root);
            Directory.CreateDirectory(Path.Combine(root, "gamma"));
            store.Save(new ManagerDocument
            {
                HouseMode = "independent",
                Houses =
                [
                    new ManagerHouse
                    {
                        Name = "gamma",
                        HttpPort = 18084,
                        DataFolder = Path.Combine(root, "gamma"),
                        InstalledLabel = null,
                        InstalledBuild = 0,
                        StagedLabel = "4.10.9.300",
                        StagedBuild = 300,
                        State = "staged"
                    }
                ]
            });

            var engine = new Engine(store, new HouseRuntime(store, new HttpClient()), new HttpClient());
            await engine.SwitchAsync("gamma", CancellationToken.None);

            var gamma = store.Load().Houses.Single();
            Assert.Equal("needs attention", gamma.State);
            Assert.NotEqual("rolled back", gamma.State);
            Assert.False(string.IsNullOrWhiteSpace(gamma.LastError));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Rollback_all_clears_the_staged_label_when_a_previous_build_exists()
    {
        var root = NewRoot();
        try
        {
            var store = new ManagerStore(root);
            var versionDir = Path.Combine(root, "versions", "4.10.9.200");
            Directory.CreateDirectory(versionDir);
            Directory.CreateDirectory(Path.Combine(root, "desk"));
            var exe = Path.Combine(versionDir, OperatingSystem.IsWindows() ? "HotelDruid.Api.exe" : "HotelDruid.Api");
            await File.WriteAllTextAsync(exe, OperatingSystem.IsWindows() ? "" : "#!/bin/sh\nexit 0\n");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(exe, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            store.Save(new ManagerDocument
            {
                Houses =
                [
                    new ManagerHouse
                    {
                        Name = "desk",
                        HttpPort = 18085,
                        DataFolder = Path.Combine(root, "desk"),
                        InstalledLabel = "4.10.9.300",
                        InstalledBuild = 300,
                        PreviousLabel = "4.10.9.200",
                        PreviousBuild = 200,
                        StagedLabel = "4.10.9.400",
                        StagedBuild = 400,
                        State = "staged"
                    }
                ]
            });

            var engine = new Engine(store, new HouseRuntime(store, new HttpClient()), new HttpClient());
            await engine.RollbackAllAsync(CancellationToken.None);

            var desk = store.Load().Houses.Single();
            Assert.Null(desk.StagedLabel);
            Assert.Equal(0, desk.StagedBuild);
            Assert.Equal("4.10.9.200", desk.InstalledLabel);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    private static string NewRoot()
        => Path.Combine(Path.GetTempPath(), "hd-rollback-" + Guid.NewGuid().ToString("N"));

    private static int FreePort()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
