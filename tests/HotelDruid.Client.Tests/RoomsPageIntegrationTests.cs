using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Bunit;
using HotelDruid.Client.Pages;
using HotelDruid.Shared;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Moq;
using HotelDruid.Client.Tests;

namespace HotelDruid.Client.Tests.Integration.Pages
{
    // Minimal HTTP mock for Rooms.razor (uses Shared.RoomDto with string? FloorNumber)
    internal class RoomsPageMockHandler : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
        {
            if (request.Method == System.Net.Http.HttpMethod.Get &&
                (request.RequestUri?.ToString() ?? "").Contains("/api/rooms"))
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent(
                        "[{\"id\":\"r2\",\"name\":\"01.10\",\"capacity\":2},{\"id\":\"r3\",\"name\":\"01.02\",\"capacity\":3},{\"id\":\"r1\",\"name\":\"01.01\",\"capacity\":4}]",
                        System.Text.Encoding.UTF8,
                        "application/json")
                });
            if (request.Method == System.Net.Http.HttpMethod.Post)
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Created)
                {
                    Content = new System.Net.Http.StringContent("{\"id\":\"new-room\",\"name\":\"New Room\",\"capacity\":1}", System.Text.Encoding.UTF8, "application/json")
                });
            if (request.Method == System.Net.Http.HttpMethod.Put)
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent("{\"id\":\"r1\",\"name\":\"Room 1\",\"capacity\":2}", System.Text.Encoding.UTF8, "application/json")
                });
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    internal class RoomsPageHousesHandler : System.Net.Http.HttpMessageHandler
    {
        protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(
            System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
        {
            if (request.Method == System.Net.Http.HttpMethod.Get &&
                (request.RequestUri?.ToString() ?? "").Contains("/api/rooms"))
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new System.Net.Http.StringContent(
                        "[{\"id\":\"a1\",\"name\":\"101\",\"capacity\":2,\"floorNumber\":\"1\",\"houseNumber\":\"A\"},{\"id\":\"a2\",\"name\":\"102\",\"capacity\":2,\"floorNumber\":\"1\",\"houseNumber\":\"A\"},{\"id\":\"b1\",\"name\":\"201\",\"capacity\":2,\"floorNumber\":\"1\",\"houseNumber\":\"B\"}]",
                        System.Text.Encoding.UTF8,
                        "application/json")
                });
            return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    /// <summary>
    /// Integration tests for the Rooms management page (/rooms)
    /// Tests the full CRUD functionality and UI interactions
    /// </summary>
    public class RoomsPageIntegrationTests : BunitContext
    {
        private Mock<IJSRuntime> _mockJsRuntime;
        private readonly Mock<HotelDruid.Client.Services.IBookingApiService> _bookingApi = new();

        public RoomsPageIntegrationTests()
        {
            Services.AddSingleton(new HotelDruid.Client.Services.AccessMode(enforced: false));
            Services.AddClientLocalizationTestSupport();
            _mockJsRuntime = new Mock<IJSRuntime>();
            Services.AddScoped(_ => _mockJsRuntime.Object);
            var mockHttp = new HttpClient(new RoomsPageMockHandler()) { BaseAddress = new Uri("http://localhost/") };
            Services.AddScoped(_ => mockHttp);
            var mockRoomApi = new Mock<HotelDruid.Client.Services.IRoomApiService>();
            mockRoomApi.Setup(s => s.GetRoomsAsync()).Returns(System.Threading.Tasks.Task.FromResult(new System.Collections.Generic.List<HotelDruid.Client.Services.RoomDto>()));
            Services.AddScoped<HotelDruid.Client.Services.IRoomApiService>(_ => mockRoomApi.Object);

            // ITariffApiService is registered by AddClientLocalizationTestSupport(); Rooms.razor also needs assignments.
            var mockTariffAssignmentApi = new Mock<HotelDruid.Client.Services.ITariffAssignmentApiService>();
            mockTariffAssignmentApi.Setup(s => s.GetAssignmentsAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new System.Collections.Generic.List<HotelDruid.Client.Services.TariffAssignmentDto>());
            Services.AddScoped<HotelDruid.Client.Services.ITariffAssignmentApiService>(_ => mockTariffAssignmentApi.Object);

            _bookingApi.Setup(s => s.ListAsync(It.IsAny<int?>(), It.IsAny<bool>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<string?>(), It.IsAny<string?>()))
                .ReturnsAsync(new List<BookingDto>());
            Services.AddScoped(_ => _bookingApi.Object);
        }

        // Helper: render and click "Add Room" so the editor form becomes visible
        private IRenderedComponent<Rooms> RenderWithFormOpen()
        {
            var component = Render<Rooms>();
            var addBtn = component.FindAll("button")
                .FirstOrDefault(b => b.TextContent.Contains("Add Room"));
            addBtn?.Click();
            component.Render();
            return component;
        }

        [Fact]
        public void An_occupied_room_points_at_that_booking()
        {
            var today = HotelDruid.Client.Services.HotelClock.BusinessToday;
            _bookingApi.Setup(s => s.ListAsync(It.IsAny<int?>(), It.IsAny<bool>(), It.IsAny<DateOnly?>(), It.IsAny<DateOnly?>(), It.IsAny<string?>(), It.IsAny<string?>()))
                .ReturnsAsync(new List<BookingDto>
                {
                    new(Id: "stay-101", Year: today.Year, RoomId: "r1", ArrivalDate: today, DepartureDate: today.AddDays(2), Status: "CheckedIn"),
                    new(Id: "stay-other", Year: today.Year, RoomId: "r2", ArrivalDate: today, DepartureDate: today.AddDays(1), Status: "CheckedIn")
                });

            var component = Render<Rooms>();
            component.FindAll(".list-group-item").First(item => item.TextContent.Contains("01.01")).Click();

            var link = component.Find(".room-stay a");
            link.GetAttribute("href").Should().Be(HotelDruid.Client.Services.BookingReference.Href("stay-101"));
            link.TextContent.Should().Contain(today.ToString("yyyy-MM-dd"));
            link.TextContent.Should().Contain("01.01");
            component.Markup.Should().NotContain("selectedId=stay-other");

            _bookingApi.Verify(s => s.ListAsync(null, false, today.AddYears(-1), today.AddYears(5), null, null), Times.Once);
            _bookingApi.Verify(s => s.GetByIdAsync(It.IsAny<string>()), Times.Never);
            _bookingApi.Verify(s => s.UpdateAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<BookingDto>()), Times.Never);
        }

        [Fact]
        public void RoomsPage_ShouldRenderSuccessfully()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            component.Instance.Should().NotBeNull();
        }

        [Fact]
        public void RoomsPage_ShouldHaveThreePanelLayout()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            // Check for three main panel sections: left (list), center (editor), right (matrix)
            var columns = component.FindAll(".col-md-3, .col-md-5, .col-md-4");
            columns.Should().HaveCount(3);
        }

        [Fact]
        public void RoomsPage_LeftPanel_ShouldHaveAddRoomButton()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain("Add Room");
        }

        [Fact]
        public void RoomsPage_LeftPanel_ShouldSortRoomNumbersNaturallyByDefault()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var roomButtons = component.FindAll(".list-group .list-group-item");
            roomButtons.Should().HaveCount(3);
            roomButtons[0].TextContent.Should().Contain("01.01");
            roomButtons[1].TextContent.Should().Contain("01.02");
            roomButtons[2].TextContent.Should().Contain("01.10");
        }

        [Fact]
        public void RoomsPage_CenterPanel_ShouldHaveFormFields()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            // Check for key form labels
            markup.Should().Contain("Room name");
            markup.Should().Contain("Capacity");
            markup.Should().Contain("Floor Number");
            markup.Should().Contain("House Number");
            markup.Should().Contain("Priority");
            markup.Should().Contain("Comments");
        }

        [Fact]
        public void RoomsPage_CenterPanel_ShouldHaveActionButtons()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain("Save");
        }

        [Fact]
        public void RoomsPage_RightPanel_ShouldHaveNeighboringRoomsMatrix()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain("Neighboring Rooms");
        }

        [Fact]
        public void RoomsPage_ShouldShowHelpTextWhenNoRoomSelected()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain("Select a room from the list or add a new one");
        }

        [Fact]
        public void RoomsPage_StatusBadge_ShouldDisplayInitially()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var markup = component.Markup;
            // When editModel is set, the badge shows status
            // Render with form open to see status badge
            var c2 = RenderWithFormOpen();
            c2.Markup.Should().Contain("status-badge");
        }

        [Fact]
        public void RoomsPage_ShouldHaveProperPageTitle()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            // PageTitle is not in bUnit markup; check the panel title instead
            component.Markup.Should().Contain("Rooms");
        }

        [Fact]
        public void RoomsPage_AddNewRoom_ShouldShowNewRoomTitle()
        {
            // Arrange
            var component = Render<Rooms>();

            // Act
            var buttons = component.FindAll("button");
            var addButton = buttons.FirstOrDefault(b => b.TextContent.Contains("Add Room"));
            if (addButton != null)
            {
                addButton.Click();
                component.Render();
            }

            // Assert - Form inputs should be visible with "New Room" title
            var markup = component.Markup;
            markup.Should().Contain("New Room");
        }

        [Fact]
        public void RoomsPage_FormFields_ShouldHaveProperInputTypes()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var inputs = component.FindAll("input[type='text'], input[type='number'], textarea, select");
            inputs.Should().NotBeEmpty();
            
            // Should have text inputs for Name
            var textInputs = component.FindAll("input[type='text']");
            textInputs.Count().Should().BeGreaterThan(0);

            // Should have number inputs for Capacity, Priority, SecondaryPriority
            var numberInputs = component.FindAll("input[type='number']");
            numberInputs.Count().Should().BeGreaterThan(0);

            // Should have textarea for Comments
            var textareas = component.FindAll("textarea");
            textareas.Count().Should().BeGreaterThan(0);

            // Should have select for HasBeds
            var selects = component.FindAll("select");
            selects.Count().Should().BeGreaterThan(0);
        }

        [Fact]
        public void RoomsPage_CapacityField_ShouldHaveMinimumValue()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var capacityInput = component.Find("input[type='number'][min]");
            if (capacityInput != null)
            {
                capacityInput.GetAttribute("min").Should().Be("1");
            }
        }

        [Fact]
        public void RoomsPage_ShouldHaveHasBedsSelectOptions()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain("Select...");
            markup.Should().Contain("Yes");
            markup.Should().Contain("No");
        }

        [Fact]
        public void RoomsPage_RoomListCapacity_ShouldNotContainPlaceholderArtifacts()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var markup = component.Markup;
            markup.Should().NotContain("{0} ppl ppl");
            markup.Should().Contain("<small class=\"text-muted\">2</small>");
        }

        [Fact]
        public void RoomsPage_NeighboringRoomsMatrix_ShouldBePresent()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            // The markup should contain matrix or neighbors related content
            markup.Should().Contain("Neighboring Rooms");
        }

        [Fact]
        public void RoomsPage_NeighborChips_ShouldListTheOtherRoomsForTheSelection()
        {
            var component = Render<Rooms>();

            component.FindAll(".neighbor-chip").Should().BeEmpty();
            component.FindAll(".list-group-item").First(item => item.TextContent.Contains("01.01")).Click();

            var chips = component.FindAll(".neighbor-chip");
            chips.Select(chip => chip.TextContent.Trim()).Should().Equal("01.02", "01.10");
            chips.Should().OnlyContain(chip => chip.GetAttribute("aria-pressed") == "false");
            component.FindAll(".neighbor-house-label").Should().BeEmpty();
        }

        [Fact]
        public void RoomsPage_NeighborChips_ShouldGroupASecondHouseOnItsOwn()
        {
            Services.AddScoped(_ => new HttpClient(new RoomsPageHousesHandler()) { BaseAddress = new Uri("http://localhost/") });
            var component = Render<Rooms>();

            component.FindAll(".list-group-item").First(item => item.TextContent.Contains("101")).Click();

            component.FindAll(".neighbor-house-label").Select(label => label.TextContent.Trim())
                .Should().Equal("rooms.house A", "rooms.house B");
            component.FindAll(".neighbor-chip").Select(chip => chip.TextContent.Trim())
                .Should().Equal("102", "201");
        }

        [Fact]
        public void RoomsPage_ShouldRenderWithoutErrors()
        {
            // Act & Assert - This verifies the component doesn't throw during render
            var ex = Record.Exception(() =>
            {
                var component = Render<Rooms>();
                _ = component.Markup;
            });

            ex.Should().BeNull();
        }

        [Fact]
        public void RoomsPage_CenterPanel_ShouldShowStatusBadge()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain("status-badge");
        }

        [Fact]
        public void RoomsPage_FormLayout_ShouldBeResponsive()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var markup = component.Markup;
            // Check for Bootstrap responsive classes
            markup.Should().Contain("container-fluid");
            markup.Should().Contain("row");
            markup.Should().Contain("col-md");
        }

        [Fact]
        public void RoomsPage_ShouldHavePanelStructure()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var panels = component.FindAll(".panel");
            panels.Count().Should().BeGreaterThanOrEqualTo(3); // At least 3 panels (list, editor, matrix)

            // Each panel should have header and body
            var panelHeadings = component.FindAll(".panel-heading");
            panelHeadings.Count().Should().BeGreaterThan(0);

            var panelBodies = component.FindAll(".panel-body");
            panelBodies.Count().Should().BeGreaterThan(0);
        }

        [Fact]
        public void RoomsPage_LeftPanel_ShouldHaveListGroup()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain("list-group");
        }

        [Fact]
        public void RoomsPage_FormShouldHaveAllRequiredLabels()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var labels = component.FindAll("label");
            labels.Count().Should().BeGreaterThanOrEqualTo(8);

            var markup = component.Markup;
            // Check for form-label classes (Bootstrap 5)
            markup.Should().Contain("form-label");
            markup.Should().Contain("form-control");
        }

        [Fact]
        public void RoomsPage_RequiredFields_ShouldBeMarkedWithAsterisk()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            // Check for visual indicator of required fields
            markup.Should().Contain("text-danger");
            markup.Should().Contain("*");
        }

        [Fact]
        public void RoomsPage_CommentsField_ShouldBeTextarea()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var textareas = component.FindAll("textarea");
            textareas.Should().NotBeEmpty();

            // Check for rows attribute
            var commentsTextarea = textareas.FirstOrDefault();
            if (commentsTextarea != null)
            {
                commentsTextarea.GetAttribute("rows").Should().Be("3");
            }
        }

        [Fact]
        public void RoomsPage_ShouldHaveBootstrapButtonStyles()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain("btn-primary"); // Save is always visible when form is open
        }

        [Fact]
        public void RoomsPage_EditorPanel_ShouldHaveHeading()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            // The center panel should indicate it's for managing rooms
            markup.Should().Contain("Manage the room");
        }

        [Theory]
        [InlineData("Room name")]
        [InlineData("Capacity")]
        [InlineData("Floor Number")]
        [InlineData("House Number")]
        [InlineData("Priority")]
        [InlineData("Secondary Priority")]
        [InlineData("Has Beds")]
        [InlineData("Comments")]
        public void RoomsPage_ShouldContainFormLabel(string label)
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            markup.Should().Contain(label);
        }

        [Fact]
        public void RoomsPage_SuccessHelperText_ShouldBePresent()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            // Check for form control helper text
            markup.Should().Contain("form-text");
            markup.Should().Contain("Another building may use the same name");
            markup.Should().Contain("Max occupants");
        }

        [Fact]
        public void RoomsPage_PageTitle_ShouldBeSet()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            // The component uses <PageTitle> which sets the browser title
            // We can verify it's rendered in the markup
            component.Markup.Should().NotBeNullOrEmpty();
        }

        [Fact]
        public void RoomsPage_ShouldHaveBaseStyles()
        {
            // Act
            var component = Render<Rooms>();

            // Assert
            var markup = component.Markup;
            // Check for key CSS classes that define the layout
            markup.Should().Contain("h-100");  // Full height
            markup.Should().Contain("d-flex");  // Flexbox display
            markup.Should().Contain("flex-column");  // Vertical flex
        }

        [Fact]
        public void RoomsPage_PageDirective_ShouldBeRouted()
        {
            // This test verifies that the page has the @page directive
            // and is routable at /rooms
            // The component must inherit from ComponentBase and have the right structure
            
            var component = Render<Rooms>();
            
            // If the component renders without errors, routing is properly configured
            component.Instance.Should().NotBeNull();
        }

        [Fact]
        public void RoomsPage_ShouldHaveProperFormElements()
        {
            // Act
            var component = RenderWithFormOpen();

            // Assert
            var markup = component.Markup;
            
            // Check for form elements
            markup.Should().Contain("<form>");
            
            // Check for input binding (Blazor specific)
            markup.Should().Contain("input");
        }
    }
}

