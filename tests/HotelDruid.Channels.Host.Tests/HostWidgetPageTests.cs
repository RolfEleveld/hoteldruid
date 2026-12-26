using System.Net;

namespace HotelDruid.Channels.Host.Tests;

public class HostWidgetPageTests
{
    [Fact]
    public async Task Landing_page_prefills_deep_link_values_and_escapes_html()
    {
        await using var host = await HostTestContext.StartAsync();
        using var client = host.Factory.CreateClient();
        var response = await client.GetAsync("/book?checkin=2026-07-01&checkout=2026-07-04&adults=2&roomType=type-1&rate=rack&lang=de&token=%3Cscript%3Ealert(1)%3C%2Fscript%3E");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains("lang=\"de\"", html);
        Assert.Contains("value=\"2026-07-01\"", html);
        Assert.Contains("value=\"2026-07-04\"", html);
        Assert.Contains("value=\"2\"", html);
        Assert.Contains("Aufenthalt buchen", html);
        Assert.Contains("\"roomType\":\"type-1\"", html);
        Assert.Contains("\"offer\":\"rack\"", html);
        Assert.DoesNotContain("<script>alert(1)</script>", html);
        Assert.True(
            html.Contains("\\u003Cscript\\u003Ealert(1)\\u003C/script\\u003E", StringComparison.OrdinalIgnoreCase)
            || html.Contains("\\u003cscript\\u003ealert(1)\\u003c/script\\u003e", StringComparison.OrdinalIgnoreCase),
            html);

        var widget = await client.GetAsync("/widget?arrival=2026-08-10&departure=2026-08-12&guests=3&offer=offer-1&lang=it");
        var page = await widget.Content.ReadAsStringAsync();
        Assert.Contains("value=\"2026-08-10\"", page);
        Assert.Contains("value=\"2026-08-12\"", page);
        Assert.Contains("value=\"3\"", page);
        Assert.Contains("Prenota il soggiorno", page);
        Assert.Contains("\"offer\":\"offer-1\"", page);

        var embed = await client.GetAsync("/widget/embed.js");
        Assert.Equal(HttpStatusCode.OK, embed.StatusCode);
        var script = await embed.Content.ReadAsStringAsync();
        Assert.Contains("data-host", script);
        Assert.Contains("/widget?", script);
        Assert.DoesNotContain("cdn.", script);
    }

    [Fact]
    public async Task Query_injection_in_form_fields_is_escaped()
    {
        await using var host = await HostTestContext.StartAsync();
        using var client = host.Factory.CreateClient();
        var response = await client.GetAsync("/widget?arrival=%22%3E%3Cimg%20src=x%20onerror=alert(1)%3E&lang=en");
        var html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("<img src=x onerror=alert(1)>", html);
        Assert.Contains("&quot;&gt;&lt;img src=x onerror=alert(1)&gt;", html);
    }
}
