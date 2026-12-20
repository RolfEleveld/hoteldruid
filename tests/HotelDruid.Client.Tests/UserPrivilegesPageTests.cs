using Bunit;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace HotelDruid.Client.Tests;

public class UserPrivilegesPageTests : BunitContext
{
    [Fact]
    public void InitialLoad_ShowsExistingPrivilegeRecordsWithoutUserFilter()
    {
        Services.AddClientLocalizationTestSupport();

        var privileges = new Mock<IUserPrivilegeApiService>();
        privileges
            .Setup(x => x.ListAsync(It.IsAny<int?>(), It.IsAny<int?>()))
            .ReturnsAsync(
            [
                new UserPrivilegeDto("priv-1", 12, 2025, BookingInsertPriv: "yes"),
                new UserPrivilegeDto("priv-2", 18, 2026, BookingInsertPriv: "no")
            ]);
        privileges
            .Setup(x => x.GetByUserAsync(It.IsAny<int>(), It.IsAny<int?>()))
            .ReturnsAsync([]);
        Services.AddScoped(_ => privileges.Object);

        var page = Render<UserPrivileges>();

        page.WaitForAssertion(() =>
        {
            Assert.Contains("User 12", page.Markup);
            Assert.Contains("User 18", page.Markup);
            Assert.DoesNotContain("No privilege records", page.Markup);
        });

        privileges.Verify(x => x.ListAsync(null, null), Times.Once);
        privileges.Verify(x => x.GetByUserAsync(It.IsAny<int>(), It.IsAny<int?>()), Times.Never);
    }
}
