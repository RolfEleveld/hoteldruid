using HotelDruid.Api.Services;
using Xunit;

namespace HotelDruid.Api.Tests.Services;

public class AskClientInstructionTests
{
    [Fact]
    public void Question_bar_instructions_say_an_unpriced_stay_is_not_finished()
    {
        var client = new AskClient();
        var messages = client.Open(new DateOnly(2026, 11, 28), null, "Book room 101", null);
        var system = Assert.IsType<Dictionary<string, string>>(messages[0]);
        Assert.Contains("no price", system["content"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not a finished reservation", system["content"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Do not take money", system["content"], StringComparison.OrdinalIgnoreCase);
    }
}
