using System.Net;
using HotelDruid.Api.Services;
using Microsoft.AspNetCore.Http;

namespace HotelDruid.Api.Tests.Services;

public class LoopbackTests
{
    [Fact]
    public void Missing_remote_address_is_treated_as_local()
    {
        var context = new DefaultHttpContext();
        Assert.Null(context.Connection.RemoteIpAddress);
        Assert.True(CertificateBinding.IsLoopback(context));
    }

    [Fact]
    public void Loopback_address_is_local()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        Assert.True(CertificateBinding.IsLoopback(context));
    }

    [Fact]
    public void Remote_address_is_not_local()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        Assert.False(CertificateBinding.IsLoopback(context));
    }

    [Fact]
    public void Forwarded_loopback_does_not_override_the_real_connection()
    {
        var context = new DefaultHttpContext();
        context.Items[CertificateBinding.OriginalRemoteIpItem] = IPAddress.Parse("203.0.113.10");
        context.Connection.RemoteIpAddress = IPAddress.Loopback;
        Assert.False(CertificateBinding.IsLoopback(context));
    }
}
