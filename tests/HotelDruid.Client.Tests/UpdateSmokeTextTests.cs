using System.Xml.Linq;
using FluentAssertions;
using HotelDruid.Client.Services;
using Xunit;

namespace HotelDruid.Client.Tests;

public sealed class UpdateSmokeTextTests
{
    public static TheoryData<string> ResourceFiles =>
    [
        "SharedResource.resx",
        "SharedResource.de.resx",
        "SharedResource.es.resx",
        "SharedResource.it.resx"
    ];

    [Theory]
    [MemberData(nameof(ResourceFiles))]
    public void Formats_all_four_smoke_details_without_repeating_the_english_phrase(string file)
    {
        var resources = Load(file);
        var healthOk = UpdateSmokeText.Format(
            "health ok, build 4.10.9.300",
            resources["setup.updatesSmokeHealthOk"],
            resources["setup.updatesSmokeStatusMismatch"],
            resources["setup.updatesSmokeHealthStatus"],
            resources["setup.updatesSmokeNoAnswer"],
            resources["setup.updatesNoPreviousBuild"]);
        healthOk.Should().Be(string.Format(resources["setup.updatesSmokeHealthOk"], "4.10.9.300"));
        healthOk.Should().Contain("4.10.9.300");
        healthOk.Should().NotContain("Health ok, build Health");
        healthOk.Should().NotContain("health ok, build Health");

        var mismatch = UpdateSmokeText.Format(
            "/api/status reported 4.10.9.200, expected 4.10.9.250",
            resources["setup.updatesSmokeHealthOk"],
            resources["setup.updatesSmokeStatusMismatch"],
            resources["setup.updatesSmokeHealthStatus"],
            resources["setup.updatesSmokeNoAnswer"],
            resources["setup.updatesNoPreviousBuild"]);
        mismatch.Should().Be(string.Format(resources["setup.updatesSmokeStatusMismatch"], "4.10.9.200", "4.10.9.250"));
        mismatch.Should().Contain("4.10.9.200");
        mismatch.Should().Contain("4.10.9.250");

        var healthStatus = UpdateSmokeText.Format(
            "/health returned 503",
            resources["setup.updatesSmokeHealthOk"],
            resources["setup.updatesSmokeStatusMismatch"],
            resources["setup.updatesSmokeHealthStatus"],
            resources["setup.updatesSmokeNoAnswer"],
            resources["setup.updatesNoPreviousBuild"]);
        healthStatus.Should().Be(string.Format(resources["setup.updatesSmokeHealthStatus"], "503"));
        healthStatus.Should().Contain("503");
        healthStatus.Should().NotContain("/health returned 503 /health");

        var noAnswer = UpdateSmokeText.Format(
            "The house did not answer.",
            resources["setup.updatesSmokeHealthOk"],
            resources["setup.updatesSmokeStatusMismatch"],
            resources["setup.updatesSmokeHealthStatus"],
            resources["setup.updatesSmokeNoAnswer"],
            resources["setup.updatesNoPreviousBuild"]);
        noAnswer.Should().Be(resources["setup.updatesSmokeNoAnswer"]);

        var noPrevious = UpdateSmokeText.Format(
            "gamma has no previous build to roll back to.",
            resources["setup.updatesSmokeHealthOk"],
            resources["setup.updatesSmokeStatusMismatch"],
            resources["setup.updatesSmokeHealthStatus"],
            resources["setup.updatesSmokeNoAnswer"],
            resources["setup.updatesNoPreviousBuild"]);
        noPrevious.Should().Be(resources["setup.updatesNoPreviousBuild"]);
        noPrevious.Should().NotBe("gamma has no previous build to roll back to.");
    }

    [Fact]
    public void Unexpected_detail_is_returned_and_a_bad_format_does_not_throw()
    {
        UpdateSmokeText.Format("disk full", "Health ok, build {0}", "/api/status reported {0}, expected {1}", "/health returned {0}", "The house did not answer.", "This house has no previous build to roll back to.")
            .Should().Be("disk full");
        UpdateSmokeText.Format("health ok, build 4.10.9.300", "Health ok, build {1}", "/api/status reported {0}, expected {1}", "/health returned {0}", "The house did not answer.", "This house has no previous build to roll back to.")
            .Should().Be("health ok, build 4.10.9.300");
        UpdateSmokeText.Format("/api/status reported 4.10.9.200, expected 4.10.9.250", "Health ok, build {0}", "/api/status reported {0}", "/health returned {0}", "The house did not answer.", "This house has no previous build to roll back to.")
            .Should().Be("/api/status reported 4.10.9.200, expected 4.10.9.250");
        UpdateSmokeText.Format("This house has no previous build to roll back to.", "Health ok, build {0}", "/api/status reported {0}, expected {1}", "/health returned {0}", "The house did not answer.", "Esta casa no tiene una versión anterior a la que revertir.")
            .Should().Be("Esta casa no tiene una versión anterior a la que revertir.");
    }

    private static Dictionary<string, string> Load(string file)
    {
        var repoRoot = FindRepoRoot();
        var path = Path.Combine(repoRoot, "src", "HotelDruid.Client", "Localization", file);
        return XDocument.Load(path)
            .Root!.Elements("data")
            .ToDictionary(
                data => data.Attribute("name")!.Value,
                data => data.Element("value")?.Value ?? "",
                StringComparer.Ordinal);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "HotelDruid.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing HotelDruid.slnx.");
    }
}
