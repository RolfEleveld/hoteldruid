using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace HotelDruid.Client.Tests.Integration.Pages;

public class ProfilePageIntegrationTests : BunitContext
{
    private readonly MemoryBrowserStorage storage = new();

    public ProfilePageIntegrationTests()
    {
        Services.AddClientLocalizationTestSupport();
        JSInterop.Mode = JSRuntimeMode.Loose;

        var deskUser = new Mock<IDeskUserService>();
        deskUser.SetupGet(x => x.Name).Returns((string?)null);
        deskUser.SetupGet(x => x.FromIdentity).Returns(false);
        deskUser.Setup(x => x.SetNameAsync(It.IsAny<string?>())).Returns(Task.CompletedTask);
        Services.AddScoped(_ => deskUser.Object);

        var rooms = new Mock<IRoomApiService>();
        rooms.Setup(x => x.GetRoomsAsync()).ReturnsAsync(
        [
            new RoomDto("room-1", "Room 101", 2, 1, "A"),
            new RoomDto("room-2", "Room 102", 2, 1, "B")
        ]);
        Services.AddScoped(_ => rooms.Object);
        Services.AddSingleton<IBrowserStorage>(storage);
        Services.AddScoped<IDeskPreferenceStore, DeskPreferenceStore>();
    }

    [Fact]
    public void ProfilePage_ShouldReadTheSavedDefaultBuildingFromLocalStorage()
    {
        storage.Local["hoteldruid.profile"] = """{"defaultBuilding":"B"}""";

        var component = Render<Profile>();

        component.WaitForAssertion(() =>
        {
            component.Find("#profile-default-building option[selected], #profile-default-building")
                .Should().NotBeNull();
            component.Find("#profile-default-building").InnerHtml.Should().Contain("B");
            component.Markup.Should().Contain("Default building");
            ((AngleSharp.Html.Dom.IHtmlSelectElement)component.Find("#profile-default-building")).Value.Should().Be("B");
        });
    }

    [Fact]
    public void ProfilePage_ShouldSaveTheDefaultBuildingToLocalStorage()
    {
        var component = Render<Profile>();

        component.WaitForAssertion(() =>
        {
            component.Find("#profile-default-building").Should().NotBeNull();
        });

        component.Find("#profile-default-building").Change("B");
        component.Find(".profile-save-building").Click();

        component.WaitForAssertion(() =>
        {
            storage.Local.Should().ContainKey("hoteldruid.profile");
            storage.Local["hoteldruid.profile"].Should().Contain("\"defaultBuilding\":\"B\"");
            component.Markup.Should().Contain("common.saved");
        });
    }
}
