using HotelDruid.Manager;

namespace HotelDruid.Manager.Tests;

public class VersioningTests
{
    [Fact]
    public void Newer_build_is_detected_by_build_number()
    {
        Assert.True(Versioning.IsNewer(411, 412));
        Assert.False(Versioning.IsNewer(412, 412));
        Assert.False(Versioning.IsNewer(413, 412));
    }

    [Fact]
    public void Unknown_installed_build_is_older_than_the_latest()
    {
        Assert.True(Versioning.IsNewer(0, 300));
    }

    [Fact]
    public void No_previous_build_error_is_recognized_with_or_without_the_house_name()
    {
        Assert.True(Versioning.IsNoPreviousBuild(Versioning.NoPreviousBuild));
        Assert.True(Versioning.IsNoPreviousBuild("gamma has no previous build to roll back to."));
        Assert.False(Versioning.IsNoPreviousBuild("The house did not answer."));
    }

    [Fact]
    public void Rollback_derives_the_build_from_the_restored_label_when_previous_build_is_zero()
    {
        Assert.Equal(200, Versioning.RestoredBuild(0, "4.10.9.200"));
        Assert.Equal(200, Versioning.RestoredBuild(200, "4.10.9.300"));
        Assert.Equal(250, Versioning.ParseBuild("4.10.9.250"));
    }

    [Fact]
    public void Hash_matches_the_file()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "hoteldruid");
            var hash = Versioning.Sha256File(path);
            Assert.True(Versioning.HashMatches(path, hash));
            Assert.False(Versioning.HashMatches(path, "00"));
        }
        finally
        {
            File.Delete(path);
        }
    }
}

public class PortTests
{
    [Fact]
    public void Side_port_is_public_port_plus_10000()
    {
        var house = new ManagerHouse { Name = "one", HttpPort = 5000, HttpsPort = 5001 };
        var document = new ManagerDocument { Houses = [house] };
        var port = Ports.ChooseSidePort(document, house);
        Assert.Equal(15001, port);
    }

    [Fact]
    public void Side_port_skips_another_house_public_port()
    {
        var first = new ManagerHouse { Name = "one", HttpPort = 5000, HttpsPort = 5001 };
        var second = new ManagerHouse { Name = "two", HttpPort = 15001, HttpsPort = 0 };
        var document = new ManagerDocument { Houses = [first, second] };
        var port = Ports.ChooseSidePort(document, first);
        Assert.Equal(15002, port);
    }
}

public class CliArgsTests
{
    [Fact]
    public void Root_after_the_command_is_not_treated_as_the_house_name()
    {
        var parsed = CliArgs.Parse(["switch", "--root", "/var/lib/hoteldruid"]);
        Assert.Equal("switch", parsed.Command);
        Assert.Null(parsed.House);
        Assert.Equal("/var/lib/hoteldruid", CliArgs.Option(["switch", "--root", "/var/lib/hoteldruid"], "--root"));
    }

    [Fact]
    public void Root_before_the_command_keeps_the_house_name()
    {
        var parsed = CliArgs.Parse(["--root", "/var/lib/hoteldruid", "retest", "desk"]);
        Assert.Equal("retest", parsed.Command);
        Assert.Equal("desk", parsed.House);
    }
}

public class ResortStatusTests
{
    [Fact]
    public void Retest_does_not_idle_a_house_that_is_behind_the_successful_build()
    {
        var document = MixedResort();
        var beta = document.Houses.Single(house => house.Name == "beta");
        Assert.False(ResortStatus.CanBecomeIdle(document, beta));
        Assert.True(ResortStatus.CanBecomeIdle(document, document.Houses.Single(house => house.Name == "desk")));
    }

    [Fact]
    public void Mixed_state_lists_the_houses_that_are_behind_or_failed()
    {
        var document = MixedResort();
        ResortStatus.RefreshMixed(document);
        Assert.Equal("needs attention", document.MixedState);
        Assert.Equal(["beta"], document.MixedHouses);

        document.Houses.Single(house => house.Name == "beta").State = "idle";
        ResortStatus.RefreshMixed(document);
        Assert.Equal("needs attention", document.MixedState);
        Assert.Equal(["beta"], document.MixedHouses);
    }

    [Fact]
    public void Rollback_clears_mixed_state_when_every_house_is_back_on_the_same_build()
    {
        var document = MixedResort();
        foreach (var house in document.Houses)
        {
            house.InstalledLabel = "4.10.9.200";
            house.InstalledBuild = 200;
            house.State = "idle";
        }
        ResortStatus.RefreshMixed(document);
        Assert.Null(document.MixedState);
        Assert.Empty(document.MixedHouses);
    }

    private static ManagerDocument MixedResort() => new()
    {
        HouseMode = "resort",
        LatestLabel = "4.10.9.300",
        Houses =
        [
            new ManagerHouse { Name = "desk", InstalledLabel = "4.10.9.300", InstalledBuild = 300, State = "idle" },
            new ManagerHouse { Name = "beta", InstalledLabel = "4.10.9.200", InstalledBuild = 200, State = "needs attention" }
        ]
    };
}

public class NetstatTests
{
    [Fact]
    public void Parse_netstat_finds_the_listening_pid_for_the_port()
    {
        const string output = """
              TCP    127.0.0.1:5001         0.0.0.0:0              LISTENING       4242
              TCP    [::1]:5001             [::]:0                 LISTENING       4242
              TCP    [fe80::1]:5001         [::]:0                 LISTENING       4242
              UDP    127.0.0.1:5001         *:*                                    7
              TCP    127.0.0.1:15001        0.0.0.0:0              LISTENING       99
              TCP    127.0.0.1:5001         203.0.113.9:1234       ESTABLISHED     4242
            """;
        Assert.Equal([4242], HouseRuntime.ParseNetstatListeners(output, 5001));
        Assert.Equal([99], HouseRuntime.ParseNetstatListeners(output, 15001));
    }
}

public class StoreTests
{
    [Fact]
    public void Manager_json_round_trips()
    {
        var root = Path.Combine(Path.GetTempPath(), "hd-manager-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ManagerStore(root);
            var document = new ManagerDocument
            {
                HouseMode = "resort",
                AutoUpdate = true,
                Houses = [new ManagerHouse { Name = "belvedere", HttpPort = 8080, DataFolder = "/tmp/hotel" }]
            };
            store.Save(document);
            var loaded = store.Load();
            Assert.Equal("resort", loaded.HouseMode);
            Assert.True(loaded.AutoUpdate);
            Assert.Equal("belvedere", loaded.Houses[0].Name);

            Parallel.For(0, 20, index =>
            {
                var copy = store.Load();
                copy.LastChangedBy = "writer-" + index;
                store.Save(copy);
                var again = store.Load();
                Assert.False(string.IsNullOrWhiteSpace(again.HouseMode));
                Assert.Equal("belvedere", again.Houses[0].Name);
            });
            Assert.True(new FileInfo(store.JsonPath).Length > 0);

            File.WriteAllText(store.JsonPath, "   ");
            var recovered = store.Load();
            Assert.Equal("belvedere", recovered.Houses[0].Name);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
