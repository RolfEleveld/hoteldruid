using HotelDruid.Client.Services;
using HotelDruid.Shared;
using Xunit;

namespace HotelDruid.Client.Tests;

public class DeskProtocolTests
{
    [Theory]
    [InlineData("web+hoteldruid://bookings/new", "/bookings/new")]
    [InlineData("web+hoteldruid://clients/new", "/clients/new")]
    [InlineData("web+hoteldruid://bookings?view=arrivals", "/bookings?view=arrivals")]
    [InlineData("web+hoteldruid://bookings?view=departures", "/bookings?view=departures")]
    [InlineData("web+hoteldruid://point-of-sale", "/point-of-sale")]
    [InlineData("web+hoteldruid://", "/")]
    public void A_desk_link_opens_the_matching_page(string link, string page)
    {
        Assert.Equal(page, DeskProtocol.Route(link));
    }

    [Theory]
    [InlineData("hoteldruid://bookings/new")]
    [InlineData("web+hoteldruid://https://other.example/bookings")]
    [InlineData("web+hoteldruid://../setup")]
    [InlineData("https://localhost:5001/bookings/new")]
    public void A_link_outside_the_desk_is_declined(string link)
    {
        Assert.Null(DeskProtocol.Route(link));
    }

    [Fact]
    public void The_handler_page_reads_the_link_from_its_address()
    {
        var page = "https://localhost:5001/protocol?url=" + Uri.EscapeDataString("web+hoteldruid://bookings/new");
        Assert.Equal("/bookings/new", DeskProtocol.RouteFromPage(page));
    }

    [Fact]
    public void A_local_document_code_opens_the_stay_in_the_installed_app()
    {
        var link = DeskLink.Booking(DeskLink.Origin("https", "localhost:5001"), "zcsrnigbczbennlbgqyyfbxj6y");
        Assert.Equal("web+hoteldruid://bookings?selectedId=zcsrnigbczbennlbgqyyfbxj6y", link);
        Assert.Equal("/bookings?selectedId=zcsrnigbczbennlbgqyyfbxj6y", DeskProtocol.Route(link));
    }

    [Fact]
    public void A_public_document_code_uses_the_hotel_address()
    {
        var link = DeskLink.Booking(DeskLink.Origin("https", "desk.example"), "zcsrnigbczbennlbgqyyfbxj6y");
        Assert.Equal("https://desk.example/bookings?selectedId=zcsrnigbczbennlbgqyyfbxj6y", link);
    }
}
