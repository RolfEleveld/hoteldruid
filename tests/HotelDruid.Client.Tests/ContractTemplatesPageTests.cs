using Bunit;
using FluentAssertions;
using HotelDruid.Client.Pages;
using HotelDruid.Client.Services;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Xunit;

namespace HotelDruid.Client.Tests.Integration.Pages;

public class ContractTemplatesPageTests : BunitContext
{
    public ContractTemplatesPageTests()
    {
        Services.AddClientLocalizationTestSupport();
        var letters = new Mock<IContractTemplateApiService>();
        letters.Setup(x => x.GetContractTemplatesAsync(It.IsAny<string?>()))
            .ReturnsAsync(new List<ContractTemplateApiDto>
            {
                new("letter-1", "booking-confirmation", 1, "<p>Hello</p>")
            });
        Services.AddScoped(_ => letters.Object);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void The_letter_screen_uses_the_screen_language()
    {
        var component = Render<ContractTemplates>();

        component.WaitForAssertion(() =>
        {
            component.Markup.Should().Contain("Add letter");
            component.Markup.Should().Contain("Select a letter to see it.");
            component.Markup.Should().Contain("booking-confirmation / #1");
            component.Markup.Should().NotContain("Add Template");
            component.Markup.Should().NotContain("Select a template to view details");
        });
    }
}
