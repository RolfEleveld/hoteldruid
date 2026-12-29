using HotelDruid.Client.Services;
using Xunit;

namespace HotelDruid.Client.Tests;

public sealed class DeskNameGateTests
{
    [Fact]
    public void NoName_RequiresAProfileRedirect()
    {
        Assert.True(DeskNameGate.NeedsName(fromIdentity: false, name: null));
        Assert.True(DeskNameGate.NeedsName(fromIdentity: false, name: " "));
        Assert.False(DeskNameGate.IsExempt("/bookings"));
        Assert.Equal("/profile?returnUrl=%2Fbookings", DeskNameGate.ProfileHref("bookings"));
    }

    [Fact]
    public void IdentityName_DoesNotRequireADeskName()
    {
        Assert.False(DeskNameGate.NeedsName(fromIdentity: true, name: "Ada Lovelace"));
        Assert.False(DeskNameGate.NeedsName(fromIdentity: false, name: "Panoramix Desk"));
    }

    [Fact]
    public void ProfileAndSignInCallbacks_AreExempt()
    {
        Assert.True(DeskNameGate.IsExempt("/profile"));
        Assert.True(DeskNameGate.IsExempt("/profile?returnUrl=%2Fledger"));
        Assert.True(DeskNameGate.IsExempt("/authentication/login"));
        Assert.True(DeskNameGate.IsExempt("/not-found"));
        Assert.False(DeskNameGate.IsExempt("/"));
    }

    [Theory]
    [InlineData(null, "/")]
    [InlineData("", "/")]
    [InlineData("/ledger", "/ledger")]
    [InlineData("bookings?selectedId=1", "/bookings?selectedId=1")]
    [InlineData("https://evil.example/phish", "/")]
    [InlineData("//evil.example", "/")]
    [InlineData("/\\evil", "/")]
    [InlineData("/profile", "/")]
    public void ReturnUrl_OnlyAcceptsLocalUrls(string? raw, string expected)
    {
        Assert.Equal(expected, DeskNameGate.LocalReturnUrl(raw));
    }
}
