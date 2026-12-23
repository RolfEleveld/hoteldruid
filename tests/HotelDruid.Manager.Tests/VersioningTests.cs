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
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
