using HotelDruid.Pat;
using HotelDruid.Shared;

namespace HotelDruid.Pat.Tests;

public class PatModuleTests
{
    [Fact]
    public void Secret_is_random_and_does_not_contain_an_account()
    {
        var one = PatSecret.Create();
        var two = PatSecret.Create();
        Assert.StartsWith(PatSecret.Prefix, one);
        Assert.NotEqual(one, two);
        Assert.DoesNotContain("clerk", one, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@", one);
        Assert.Equal(64, PatSecret.Hash(one).Length);
        Assert.NotEqual(PatSecret.Hash(one), PatSecret.Hash(two));
    }

    [Fact]
    public void Basic_header_uses_an_empty_username()
    {
        var header = PatCredential.BasicHeader("hdpat_abc");
        Assert.StartsWith("Basic ", header);
        var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..]));
        Assert.Equal(":hdpat_abc", decoded);
    }

    [Fact]
    public void Clerk_may_write_bookings_and_reports_may_only_read_reports()
    {
        var clerk = PatScopes.AllowedFor([DeskAccess.Clerk]);
        Assert.Contains("bookings:write", clerk);
        Assert.Contains("mcp:read", clerk);
        Assert.DoesNotContain("access:write", clerk);

        var reports = PatScopes.AllowedFor([DeskAccess.Reports]);
        Assert.Contains("reports:read", reports);
        Assert.DoesNotContain("reports:write", reports);
        Assert.DoesNotContain("bookings:read", reports);
        Assert.False(PatScopes.Fits(["bookings:read"], [DeskAccess.Reports]));
        Assert.True(PatScopes.Fits(["reports:read"], [DeskAccess.Reports]));
    }

    [Fact]
    public void Read_scope_allows_get_and_refuses_post()
    {
        Assert.True(PatScopes.AllowsRequest(["bookings:read"], "/api/bookings", "GET"));
        Assert.False(PatScopes.AllowsRequest(["bookings:read"], "/api/bookings", "POST"));
        Assert.True(PatScopes.AllowsRequest(["bookings:write"], "/api/bookings", "POST"));
        Assert.True(PatScopes.AllowsRequest(["mcp:read"], "/mcp", "POST"));
    }

    [Fact]
    public async Task Store_keeps_one_file_per_token_and_finds_the_hash()
    {
        var root = Path.Combine(Path.GetTempPath(), "pat-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var store = new PatFileStore(root);
            var secret = PatSecret.Create();
            var record = new PatRecord
            {
                Id = "tok1",
                Hash = PatSecret.Hash(secret),
                OwnerId = "owner",
                Name = "desk",
                Scopes = ["rooms:read"],
                CreatedAt = DateTimeOffset.UtcNow,
                ExpiresAt = DateTimeOffset.UtcNow.AddDays(30)
            };
            await store.SaveAsync(record);
            Assert.True(File.Exists(Path.Combine(root, "collections", "personal_access_tokens", "tok1.json")));
            var found = await store.FindByHashAsync(PatSecret.Hash(secret));
            Assert.NotNull(found);
            Assert.Equal("owner", found!.OwnerId);
            Assert.DoesNotContain(secret, File.ReadAllText(Path.Combine(root, "collections", "personal_access_tokens", "tok1.json")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
