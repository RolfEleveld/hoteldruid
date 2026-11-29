using HotelDruid.Api.Services;

namespace HotelDruid.Api.Tests.Services;

public class AskGroundingTests
{
    private const string Hotel = "Hofmann, Klara room 101 2026-11-29 to 2026-12-09. Still to collect EUR 759.19. Deposits held EUR 294.51. Booking zcsrnigbczbennlbgqyyfbxj6y.";

    [Fact]
    public void KeepsAReplyThatUsesTheStay()
    {
        var evidence = Hotel + " Check if for Ms. Hoffmann, a EUR 500 cash deposit can cover her stay?";
        var kept = AskGrounding.Keep("Klara Hofmann in room 101 still has EUR 759.19 to collect. EUR 500 does not cover. EUR 259.19 would remain.", evidence);
        Assert.Contains("759.19", kept);
        Assert.Contains("259.19", kept);
        Assert.DoesNotContain(AskGrounding.Ungrounded, kept);
    }

    [Fact]
    public void DropsAFigureTheHotelDidNotReturn()
    {
        var kept = AskGrounding.Keep("Klara still has EUR 1200.00 to collect.", Hotel);
        Assert.Equal(AskGrounding.Ungrounded, kept);
    }

    [Fact]
    public void DropsADenialTheHotelDidNotReturn()
    {
        Assert.Equal(AskGrounding.Ungrounded, AskGrounding.Keep("The booking was not found.", Hotel));
        Assert.Contains("not found", AskGrounding.Keep("That booking was not found.", "That booking was not found."));
    }

    [Fact]
    public void ABetterReplyCanUseItsOwnWordsWhenItUsesTheStay()
    {
        Assert.True(AskGrounding.Uses("Klara still has EUR 759.19 to collect, so EUR 500 leaves EUR 259.19.", Hotel));
        Assert.False(AskGrounding.Uses("The booking was not found.", Hotel));
    }

    [Fact]
    public void DropsANameTheHotelDidNotReturn()
    {
        var kept = AskGrounding.Keep("Maria still has EUR 759.19 to collect.", Hotel);
        Assert.Equal(AskGrounding.Ungrounded, kept);
    }

    [Fact]
    public void AQuestionDoesNotChangeTheStay()
    {
        Assert.False(AskGrounding.MayChange("Check if for Ms. Hoffmann, a EUR 500 cash deposit can cover her stay?"));
        Assert.True(AskGrounding.MayChange("Record a EUR 500 cash deposit for Klara Hofmann"));
    }

    [Fact]
    public void AShortArrivalFormNamesTheGuestCount()
    {
        var line = AskDesk.ArrivalFormLine("Klara Hofmann", "101", 2, 1);
        Assert.Equal("Klara Hofmann is checked in, room 101. The arrival form still needs the guest count: 2 were expected and the form has 1.", line);
        Assert.Null(AskDesk.ArrivalFormLine("Klara Hofmann", "101", 2, 2));
    }

    [Fact]
    public void TheAmountMustBeOneTheClerkTyped()
    {
        Assert.True(AskGrounding.AmountWasSaid("Record a EUR 500 cash deposit", "500"));
        Assert.False(AskGrounding.AmountWasSaid("Record the deposit", "500"));
    }
}
