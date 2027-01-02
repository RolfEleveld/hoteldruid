using System.Xml.Linq;
using HotelDruid.Api.Services;

namespace HotelDruid.Api.Tests.Services;

public sealed class CountryCompliancePackagingTests
{
    [Fact]
    public void Every_country_pack_is_shipped_beside_the_api_without_being_referenced()
    {
        var api = typeof(CountryComplianceLoader).Assembly;
        var apiDir = Path.GetDirectoryName(api.Location)!;
        var references = api.GetReferencedAssemblies().Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var dir = new DirectoryInfo(apiDir);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HotelDruid.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var project = XDocument.Load(Path.Combine(dir!.FullName, "src", "HotelDruid.Api", "HotelDruid.Api.csproj"));

        foreach (var pack in CountryComplianceLoader.KnownPacks.Values)
        {
            Assert.True(File.Exists(Path.Combine(apiDir, pack.AssemblyName + ".dll")), pack.AssemblyName + " is missing from the API output.");
            Assert.DoesNotContain(pack.AssemblyName, references);
            var reference = Assert.Single(project.Descendants("ProjectReference"),
                e => (string?)e.Attribute("Include") == $@"..\{pack.AssemblyName}\{pack.AssemblyName}.csproj");
            Assert.Equal("false", (string?)reference.Element("ReferenceOutputAssembly"));

            Assert.Contains(project.Descendants("Target"), target =>
                (string?)target.Attribute("AfterTargets") == "Publish"
                && target.Elements("MSBuild").Any(m =>
                    (string?)m.Attribute("Projects") == $@"..\{pack.AssemblyName}\{pack.AssemblyName}.csproj")
                && target.Elements("Copy").Any(c => (string?)c.Attribute("DestinationFolder") == "$(PublishDir)"));
        }
    }
}
