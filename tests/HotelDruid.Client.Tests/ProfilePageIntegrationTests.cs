using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Net.Http;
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
        Services.AddScoped(_ => new HttpClient(new ProfileMeHandler()) { BaseAddress = new Uri("http://localhost/") });
    }

    [Fact]
    public void ProfilePage_OpenMode_ShowsTheNameInputWhenMeReturnsAnOpenProfile()
    {
        var component = Render<Profile>();

        component.WaitForAssertion(() =>
        {
            var input = component.Find("[data-testid=profile-desk-name]");
            input.GetAttribute("placeholder").Should().Be("profile.namePlaceholder");
            component.Find("[data-testid=profile-name-required]").TextContent.Should().Contain("profile.nameRequired");
            component.Markup.Should().Contain("administrator");
        });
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

    private sealed class ProfileMeHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.AbsolutePath == "/api/me")
            {
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"enforced":false,"roles":["administrator"],"claims":[],"isAdministrator":true,"pending":false}""",
                        System.Text.Encoding.UTF8,
                        "application/json")
                });
            }

            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }
}
