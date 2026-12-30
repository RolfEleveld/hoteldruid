using System.Text.RegularExpressions;
using HotelDruid.Api.Services;
using Microsoft.Extensions.Logging;

namespace HotelDruid.Api.Tests.Services;

public sealed class DailyFileLoggerTests
{
    private static readonly Regex Line = new(
        @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d+[\+\-]\d{2}:\d{2} Information HotelDruid\.Api\.Services\.DailyFileLoggerTests line \d+ from \d+$",
        RegexOptions.CultureInvariant);

    [Fact]
    public void Concurrent_writes_keep_every_line_complete()
    {
        var root = Path.Combine(Path.GetTempPath(), "daily-log-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            const int threads = 12;
            const int perThread = 40;
            using (var provider = new DailyFileLoggerProvider(root))
            {
                Parallel.For(0, threads, thread =>
                {
                    var logger = provider.CreateLogger("HotelDruid.Api.Services.DailyFileLoggerTests");
                    for (var i = 0; i < perThread; i++)
                        logger.LogInformation("line {Line} from {Thread}", i, thread);
                });
            }

            var path = Directory.GetFiles(root, "api-*.log").Single();
            var lines = File.ReadAllLines(path);
            Assert.Equal(threads * perThread, lines.Length);
            Assert.All(lines, line => Assert.Matches(Line, line));
            Assert.Equal(threads * perThread, lines.Distinct(StringComparer.Ordinal).Count());
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
