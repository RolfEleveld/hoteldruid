using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace HotelDruid.Client.Tests;

public sealed class LocalizationCoverageTests
{
    private static readonly string[] ResourceFiles =
    [
        "SharedResource.resx",
        "SharedResource.de.resx",
        "SharedResource.es.resx",
        "SharedResource.it.resx"
    ];

    private static readonly HashSet<string> AllowedLiteralPlaceholders = new(StringComparer.Ordinal)
    {
        "https://hotel.example",
        "http://127.0.0.1:11434",
        "qwen3:4b"
    };

    private static readonly Regex StaticLocalizerKeyRegex = new(
        @"\bL\[\s*""((?:[^""\\]|\\.)*)""\s*(?:,|])",
        RegexOptions.Compiled);

    private static readonly Regex FormatPlaceholderRegex = new(
        @"\{(\d+)(?:[^}]*)\}",
        RegexOptions.Compiled);

    private static readonly Regex LiteralPlaceholderAttrRegex = new(
        @"\bplaceholder\s*=\s*""([^""@]*)""",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [Fact]
    public void AllResourceFiles_HaveIdenticalKeys_NoDuplicates_NoEmptyValues_AndMatchingFormatPlaceholders()
    {
        var repoRoot = FindRepoRoot();
        var localizationDir = Path.Combine(repoRoot, "src", "HotelDruid.Client", "Localization");
        var resources = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        foreach (var file in ResourceFiles)
        {
            var path = Path.Combine(localizationDir, file);
            File.Exists(path).Should().BeTrue($"expected resource file at {path}");

            var doc = XDocument.Load(path);
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            var duplicates = new List<string>();
            var emptyKeys = new List<string>();

            foreach (var data in doc.Root!.Elements("data"))
            {
                var name = data.Attribute("name")?.Value;
                name.Should().NotBeNullOrWhiteSpace($"every <data> entry in {file} must have a name");

                var value = data.Element("value")?.Value ?? string.Empty;
                if (string.IsNullOrWhiteSpace(value))
                {
                    emptyKeys.Add(name!);
                }

                if (!map.TryAdd(name!, value))
                {
                    duplicates.Add(name!);
                }
            }

            duplicates.Should().BeEmpty($"{file} must not contain duplicate keys");
            emptyKeys.Should().BeEmpty($"{file} must not contain empty values");
            resources[file] = map;
        }

        var baseMap = resources["SharedResource.resx"];
        foreach (var file in ResourceFiles.Skip(1))
        {
            var other = resources[file];
            var missing = baseMap.Keys.Except(other.Keys, StringComparer.Ordinal).OrderBy(x => x).ToList();
            var extra = other.Keys.Except(baseMap.Keys, StringComparer.Ordinal).OrderBy(x => x).ToList();

            missing.Should().BeEmpty($"{file} is missing keys present in SharedResource.resx");
            extra.Should().BeEmpty($"{file} has extra keys not present in SharedResource.resx");

            var mismatchedFormats = new List<string>();
            foreach (var (key, baseValue) in baseMap)
            {
                var expectedArgs = ExtractFormatArgs(baseValue);
                var actualArgs = ExtractFormatArgs(other[key]);
                if (!expectedArgs.SequenceEqual(actualArgs))
                {
                    mismatchedFormats.Add($"{key}: en={{{string.Join(",", expectedArgs)}}} vs {file}={{{string.Join(",", actualArgs)}}}");
                }
            }

            mismatchedFormats.Should().BeEmpty($"format placeholders in {file} must match SharedResource.resx");
        }
    }

    [Fact]
    public void AllStaticLocalizerKeysInClientSource_ExistInAllResourceFiles()
    {
        var repoRoot = FindRepoRoot();
        var clientDir = Path.Combine(repoRoot, "src", "HotelDruid.Client");
        var localizationDir = Path.Combine(clientDir, "Localization");

        var resourceKeys = ResourceFiles.ToDictionary(
            file => file,
            file => XDocument.Load(Path.Combine(localizationDir, file))
                .Root!.Elements("data")
                .Select(d => d.Attribute("name")!.Value)
                .ToHashSet(StringComparer.Ordinal),
            StringComparer.Ordinal);

        var sourceFiles = Directory.EnumerateFiles(clientDir, "*.*", SearchOption.AllDirectories)
            .Where(path => (path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase)
                            || path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                           && !IsBuildOutputPath(path));

        var missingUsages = new List<string>();
        foreach (var file in sourceFiles)
        {
            var text = File.ReadAllText(file);
            var relative = Path.GetRelativePath(repoRoot, file);
            foreach (Match match in StaticLocalizerKeyRegex.Matches(text))
            {
                var key = match.Groups[1].Value;
                var missingIn = ResourceFiles
                    .Where(resFile => !resourceKeys[resFile].Contains(key))
                    .ToList();

                if (missingIn.Count > 0)
                {
                    var line = text[..match.Index].Count(c => c == '\n') + 1;
                    missingUsages.Add($"{relative}:{line} key '{key}' missing in [{string.Join(", ", missingIn)}]");
                }
            }
        }

        missingUsages.Should().BeEmpty("every static L[\"...\"] key in src/HotelDruid.Client must exist in all 4 .resx files");
    }

    [Fact]
    public void EveryAccountRole_HasTranslatedNameAndUseText_InAllResourceFiles()
    {
        var repoRoot = FindRepoRoot();
        var chartSource = File.ReadAllText(Path.Combine(repoRoot, "src", "HotelDruid.Shared", "AccountChart.cs"));
        var rolesBlock = Regex.Match(chartSource, @"class AccountRoles\s*\{(?<body>.*?)public static readonly", RegexOptions.Singleline);
        rolesBlock.Success.Should().BeTrue("AccountRoles constants should be readable from AccountChart.cs");
        var roles = Regex.Matches(rolesBlock.Groups["body"].Value, @"public const string \w+ = ""(?<role>[^""]+)"";")
            .Select(m => m.Groups["role"].Value)
            .ToList();
        roles.Should().NotBeEmpty();

        var localizationDir = Path.Combine(repoRoot, "src", "HotelDruid.Client", "Localization");
        var missing = new List<string>();
        foreach (var file in ResourceFiles)
        {
            var keys = XDocument.Load(Path.Combine(localizationDir, file))
                .Root!.Elements("data")
                .Select(d => d.Attribute("name")!.Value)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var role in roles)
            {
                foreach (var key in new[] { $"chart.role.{role}", $"chart.role.{role}.use" })
                {
                    if (!keys.Contains(key))
                    {
                        missing.Add($"{file}: {key}");
                    }
                }
            }
        }

        missing.Should().BeEmpty("every account role slug must have a translated name and use text in all 4 .resx files");
    }

    [Fact]
    public void RazorFiles_DoNotContainUnlocalizedLiteralPlaceholders()
    {
        var repoRoot = FindRepoRoot();
        var clientDir = Path.Combine(repoRoot, "src", "HotelDruid.Client");

        var razorFiles = Directory.EnumerateFiles(clientDir, "*.razor", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutputPath(path));

        var violations = new List<string>();
        foreach (var file in razorFiles)
        {
            var text = File.ReadAllText(file);
            var relative = Path.GetRelativePath(repoRoot, file);
            foreach (Match match in LiteralPlaceholderAttrRegex.Matches(text))
            {
                var literal = match.Groups[1].Value.Trim();
                if (string.IsNullOrEmpty(literal) || AllowedLiteralPlaceholders.Contains(literal))
                {
                    continue;
                }

                var line = text[..match.Index].Count(c => c == '\n') + 1;
                violations.Add($"{relative}:{line} has hardcoded placeholder=\"{literal}\"");
            }
        }

        violations.Should().BeEmpty("all UI placeholder attributes in .razor files must be localized via @L[...]");
    }

    private static string[] ExtractFormatArgs(string value)
        => FormatPlaceholderRegex.Matches(value)
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToArray();

    private static bool IsBuildOutputPath(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
           || path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "HotelDruid.slnx")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root containing HotelDruid.slnx.");
    }
}
