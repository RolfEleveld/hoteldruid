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
            Assert.Equal("gamma has no previous build to roll back to.", gamma.LastError);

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

    private static string NewRoot()
        => Path.Combine(Path.GetTempPath(), "hd-rollback-" + Guid.NewGuid().ToString("N"));
}
