using System.Text.Json;
using HotelDruid.Api.Services;

namespace HotelDruid.Api.Tests.Services;

public class ManagerStateFileTests
{
    [Fact]
    public void Save_keeps_package_base_url_and_unknown_fields()
    {
        var root = Path.Combine(Path.GetTempPath(), "hd-manager-state-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "manager"));
        try
        {
            File.WriteAllText(Path.Combine(root, "manager", "manager.json"), """
                {
                  "houseMode": "independent",
                  "packageBaseUrl": "http://127.0.0.1:18080",
                  "customFlag": "keep-me",
                  "houses": []
                }
                """);

            var document = ManagerStateFile.Load(root);
            Assert.Equal("http://127.0.0.1:18080", document.PackageBaseUrl);
            document.LastChangedBy = "admin";
            ManagerStateFile.Save(root, document);

            using var saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "manager", "manager.json")));
            Assert.Equal("http://127.0.0.1:18080", saved.RootElement.GetProperty("packageBaseUrl").GetString());
            Assert.Equal("keep-me", saved.RootElement.GetProperty("customFlag").GetString());

            Parallel.For(0, 20, index =>
            {
                var copy = ManagerStateFile.Load(root);
                copy.LastChangedBy = "writer-" + index;
                ManagerStateFile.Save(root, copy);
                var again = ManagerStateFile.Load(root);
                Assert.Equal("http://127.0.0.1:18080", again.PackageBaseUrl);
                Assert.True(new FileInfo(Path.Combine(root, "manager", "manager.json")).Length > 0);
            });

            File.WriteAllText(Path.Combine(root, "manager", "manager.json"), "");
            var recovered = ManagerStateFile.Load(root);
            Assert.Equal("http://127.0.0.1:18080", recovered.PackageBaseUrl);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
