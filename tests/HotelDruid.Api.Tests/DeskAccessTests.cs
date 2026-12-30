using HotelDruid.Shared;

namespace HotelDruid.Api.Tests;

public class DeskAccessTests
{
    [Theory]
    [InlineData("/api/calendar/export/html", "GET", DeskAccess.Clerk, true)]
    [InlineData("/api/calendar/export/html", "GET", DeskAccess.RoomService, true)]
    [InlineData("/api/calendar/export/html", "GET", DeskAccess.Reports, false)]
    [InlineData("/api/reports/calendar-html", "GET", DeskAccess.Reports, true)]
    [InlineData("/api/reports/calendar-html/buildings", "GET", DeskAccess.Reports, true)]
    [InlineData("/api/reports/calendar-html", "GET", DeskAccess.Clerk, true)]
    [InlineData("/api/rooms", "GET", DeskAccess.Reports, false)]
    [InlineData("/api/bookings", "GET", DeskAccess.Clerk, true)]
    [InlineData("/api/bookings/1/2", "POST", DeskAccess.RoomService, false)]
    [InlineData("/api/rooms/r1/condition", "PUT", DeskAccess.RoomService, true)]
    [InlineData("/api/rooms/r1", "PUT", DeskAccess.RoomService, false)]
    [InlineData("/api/system/configuration", "GET", DeskAccess.Clerk, false)]
    [InlineData("/api/users", "DELETE", DeskAccess.Clerk, false)]
    [InlineData("/api/export/create", "POST", DeskAccess.Clerk, false)]
    [InlineData("/api/messages", "POST", DeskAccess.Messages, false)]
    [InlineData("/api/bookings", "GET", DeskAccess.Messages, false)]
    [InlineData("/api/ledger/lines", "GET", DeskAccess.Reports, true)]
    [InlineData("/api/ledger/lines", "POST", DeskAccess.Reports, false)]
    [InlineData("/api/reports/desk/arrivals", "GET", DeskAccess.Reports, true)]
    [InlineData("/api/inventory", "GET", DeskAccess.RoomService, true)]
    [InlineData("/api/rooms", "PUT", DeskAccess.Administrator, true)]
    [InlineData("/api/booking-guests", "GET", DeskAccess.Clerk, true)]
    [InlineData("/api/cancelled-bookings", "DELETE", DeskAccess.RoomService, false)]
    [InlineData("/api/stay-groups", "POST", DeskAccess.Reports, false)]
    [InlineData("/api/money-history", "GET", DeskAccess.Reports, true)]
    [InlineData("/api/money-history", "POST", DeskAccess.Reports, false)]
    [InlineData("/api/guest-files", "GET", DeskAccess.RoomService, true)]
    [InlineData("/api/dispatch", "GET", DeskAccess.Reports, true)]
    [InlineData("/api/dispatch", "POST", DeskAccess.Reports, false)]
    [InlineData("/api/dispatch", "POST", DeskAccess.Messages, true)]
    [InlineData("/api/system/ask", "GET", DeskAccess.Clerk, true)]
    [InlineData("/api/system/ask", "PUT", DeskAccess.Clerk, false)]
    [InlineData("/api/system/ask/query", "POST", DeskAccess.Reports, true)]
    [InlineData("/api/system/ask/test", "POST", DeskAccess.Clerk, false)]
    [InlineData("/api/me", "GET", DeskAccess.Clerk, true)]
    [InlineData("/api/access/principals", "GET", DeskAccess.Clerk, false)]
    [InlineData("/api/access/principals", "GET", DeskAccess.Administrator, true)]
    [InlineData("/api/billing/documents", "GET", DeskAccess.Clerk, false)]
    [InlineData("/api/billing/documents", "POST", DeskAccess.Clerk, false)]
    [InlineData("/api/billing/documents", "GET", DeskAccess.Administrator, true)]
    public void Folder_follows_the_role(string path, string method, string role, bool allowed)
    {
        Assert.Equal(allowed, DeskAccess.Allows(path, method, [role]));
    }

    [Fact]
    public void Page_uses_the_same_folder_as_the_api()
    {
        Assert.True(DeskAccess.AllowsPage("/bookings", [DeskAccess.Clerk]));
        Assert.False(DeskAccess.AllowsPage("/setup", [DeskAccess.Clerk]));
        Assert.True(DeskAccess.AllowsPage("/money-history", [DeskAccess.Reports]));
        Assert.False(DeskAccess.AllowsPage("/", [DeskAccess.Reports]));
        Assert.True(DeskAccess.AllowsPage("/setup", [DeskAccess.Administrator]));
        Assert.True(DeskAccess.Allows("/api/reports/calendar-html", "GET", ["reports"]));
        Assert.True(DeskAccess.AllowsPage("/reports/calendar-html", [DeskAccess.Reports]));
        Assert.True(DeskAccess.AllowsPage("/access", [DeskAccess.Administrator]));
        Assert.False(DeskAccess.AllowsPage("/access", [DeskAccess.Clerk]));
    }

    [Fact]
    public void Health_and_the_identity_front_stay_open()
    {
        Assert.True(DeskAccess.IsOpen("/health"));
        Assert.True(DeskAccess.IsOpen("/api/system/identity-front"));
        Assert.False(DeskAccess.IsGuarded("/health"));
        Assert.True(DeskAccess.IsGuarded("/api/rooms"));
        Assert.True(DeskAccess.IsSelf("/api/me"));
    }

    [Fact]
    public void Role_mask_is_a_single_bitwise_check()
    {
        var clerk = DeskRoleMaskExtensions.ToMask([DeskAccess.Clerk]);
        Assert.True(clerk.Allows(DeskAccess.RequiredMask("/api/bookings", "GET")));
        Assert.False(clerk.Allows(DeskAccess.RequiredMask("/api/users", "GET")));
        var both = DeskRoleMaskExtensions.ToMask([DeskAccess.Reports, DeskAccess.Clerk]);
        Assert.True(both.Allows(DeskAccess.RequiredMask("/api/money-history", "POST")));
        Assert.True(DeskRoleMask.Administrator.Allows(DeskAccess.RequiredMask("/api/export/create", "POST")));
        Assert.True(DeskRoleMask.None.Allows(DeskRoleMask.AnySignedIn));
    }

    [Fact]
    public void HasRole_attribute_keeps_any_listed_role()
    {
        var attribute = new HasRoleAttribute(DeskRole.Administrator, DeskRole.Clerk, DeskRole.Reports);
        Assert.Contains(DeskRole.Clerk, attribute.Roles);
        Assert.True((attribute.Mask & DeskRoleMask.Clerk) != 0);
        Assert.True((attribute.Mask & DeskRoleMask.Reports) != 0);
        Assert.False((attribute.Mask & DeskRoleMask.RoomService) != 0);
    }
}
