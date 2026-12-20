using System.Text;
using HotelDruid.Api.Services;
using Xunit;

namespace HotelDruid.Api.Tests.Services;

public class ListPayloadCacheTests
{
    [Fact]
    public async Task WarmHit_ReturnsTheSamePayloadUntilTheTagIsInvalidated()
    {
        var cache = new ListPayloadCache();
        var builds = 0;

        var first = await cache.GetOrCreateAsync("clients:list:all", new[] { "clients" }, () =>
        {
            builds++;
            return Task.FromResult(Encoding.UTF8.GetBytes("[1]"));
        });
        var second = await cache.GetOrCreateAsync("clients:list:all", new[] { "clients" }, () =>
        {
            builds++;
            return Task.FromResult(Encoding.UTF8.GetBytes("[2]"));
        });

        Assert.Equal("[1]", Encoding.UTF8.GetString(first));
        Assert.Equal("[1]", Encoding.UTF8.GetString(second));
        Assert.Equal(1, builds);

        cache.InvalidateTag("clients");
        var third = await cache.GetOrCreateAsync("clients:list:all", new[] { "clients" }, () =>
        {
            builds++;
            return Task.FromResult(Encoding.UTF8.GetBytes("[3]"));
        });

        Assert.Equal("[3]", Encoding.UTF8.GetString(third));
        Assert.Equal(2, builds);
    }

    [Fact]
    public async Task InvalidateTag_LeavesUnrelatedPayloadsAlone()
    {
        var cache = new ListPayloadCache();
        await cache.GetOrCreateAsync("clients:list:all", new[] { "clients" }, () => Task.FromResult(Encoding.UTF8.GetBytes("clients")));
        await cache.GetOrCreateAsync("bookings:list:all", new[] { "bookings" }, () => Task.FromResult(Encoding.UTF8.GetBytes("bookings")));

        cache.InvalidateTag("clients");

        var clients = await cache.GetOrCreateAsync("clients:list:all", new[] { "clients" }, () => Task.FromResult(Encoding.UTF8.GetBytes("clients-2")));
        var bookings = await cache.GetOrCreateAsync("bookings:list:all", new[] { "bookings" }, () => Task.FromResult(Encoding.UTF8.GetBytes("bookings-2")));

        Assert.Equal("clients-2", Encoding.UTF8.GetString(clients));
        Assert.Equal("bookings", Encoding.UTF8.GetString(bookings));
    }

    [Fact]
    public async Task ConcurrentReaders_ShareOneFactoryCall()
    {
        var cache = new ListPayloadCache();
        var builds = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<byte[]> Factory()
        {
            Interlocked.Increment(ref builds);
            started.TrySetResult();
            await Task.Delay(40);
            return Encoding.UTF8.GetBytes("shared");
        }

        var first = cache.GetOrCreateAsync("ledger:lines", new[] { "ledger" }, Factory);
        await started.Task;
        var second = cache.GetOrCreateAsync("ledger:lines", new[] { "ledger" }, Factory);
        var payloads = await Task.WhenAll(first, second);

        Assert.Equal("shared", Encoding.UTF8.GetString(payloads[0]));
        Assert.Equal("shared", Encoding.UTF8.GetString(payloads[1]));
        Assert.Equal(1, builds);
    }
}
