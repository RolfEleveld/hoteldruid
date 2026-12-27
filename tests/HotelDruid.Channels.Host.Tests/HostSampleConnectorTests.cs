using System.Net;
using System.Net.Http.Json;
using HotelDruid.Channels.Host;

namespace HotelDruid.Channels.Host.Tests;

public class HostSampleConnectorTests
{
    [Fact]
    public async Task Expedia_airbnb_and_custom_use_the_same_admin_route_and_stay_dry_run()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostSecurePath"] = "true");
        foreach (var name in new[] { "expedia", "airbnb", "custom" })
        {
            var saved = await host.Admin.PutAsJsonAsync($"/api/host/admin/{name}/hotel", new HostSampleOtaTarget
            {
                ChannelId = "stand-in",
                PropertyId = name + "-1",
                Enabled = true
            });
            Assert.True(saved.IsSuccessStatusCode, await saved.Content.ReadAsStringAsync());
            var view = await host.Admin.GetFromJsonAsync<HostSampleOtaView>($"/api/host/admin/{name}/hotel");
            Assert.Equal(name + "-1", view!.Target.PropertyId);
            Assert.True(view.Target.DryRun);
            Assert.Equal("sample-dry-run", view.State.LastResult);

            var deleted = await host.Admin.DeleteAsync($"/api/host/admin/{name}/hotel");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }
    }

    [Fact]
    public async Task Sample_connector_stays_closed_until_the_secure_path_is_on()
    {
        await using var host = await HostTestContext.StartAsync(settings => settings["HostSecurePath"] = "false");
        var saved = await host.Admin.PutAsJsonAsync("/api/host/admin/expedia/hotel", new HostSampleOtaTarget
        {
            ChannelId = "stand-in",
            PropertyId = "exp-1",
            Enabled = true
        });
        Assert.Equal(HttpStatusCode.BadRequest, saved.StatusCode);
        Assert.Contains("secure-path-required", await saved.Content.ReadAsStringAsync());
    }
}
