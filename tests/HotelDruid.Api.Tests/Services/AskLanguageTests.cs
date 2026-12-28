using HotelDruid.Api.Services;

namespace HotelDruid.Api.Tests.Services;

public class AskLanguageTests
{
    [Theory]
    [InlineData("¿Quién sale mañana?", "es")]
    [InlineData("Qué tengo que atender?", "es")]
    [InlineData("Chi parte domani?", "it")]
    [InlineData("Di cosa devo occuparmi?", "it")]
    [InlineData("Wer reist morgen ab?", "de")]
    [InlineData("Was muss ich erledigen?", "de")]
    [InlineData("Who leaves tomorrow?", "en")]
    public void DetectsTheClerkQuestion(string question, string language)
    {
        Assert.Equal(language, AskLanguage.Detect(question));
        Assert.Equal(language, AskLanguage.Resolve("en", question));
    }

    [Fact]
    public void TheScreenLanguageIsUsedWhenTheQuestionIsAmbiguous()
    {
        Assert.Equal("es", AskLanguage.Resolve("es-ES", "101"));
        Assert.Equal("it", AskLanguage.Resolve("it", null));
        Assert.Equal("en", AskLanguage.Resolve(null, null));
    }

    [Theory]
    [InlineData("es", "El hotel no se leyó para eso.")]
    [InlineData("it", "L'hotel non è stato letto per questo.")]
    [InlineData("de", "Das Hotel wurde dafür nicht gelesen.")]
    [InlineData("en", "The hotel was not read for that.")]
    public void FallbackRepliesFollowTheClerk(string language, string unread)
    {
        Assert.Equal(unread, AskLanguage.HotelUnread(language));
        if (language != "en")
            Assert.DoesNotContain("Nothing is on that list.", AskLanguage.EmptyList(language));
    }

    [Fact]
    public void SpanishAndItalianFallbacksAreNotEnglish()
    {
        Assert.Equal("No hay nada en esa lista.", AskLanguage.EmptyList("es"));
        Assert.Equal("Non c'è nulla in quell'elenco.", AskLanguage.EmptyList("it"));
        Assert.Contains("huéspedes", AskLanguage.WhichStay("es", 2));
        Assert.Contains("ospiti", AskLanguage.WhichStay("it", 2));
        Assert.Contains("habitación", AskLanguage.StayFacts("es", "Klara Hofmann", "101", "2026-11-29", "2026-12-09", "Confirmed", 759.19m, 294.51m));
        Assert.Contains("camera", AskLanguage.StayFacts("it", "Klara Hofmann", "101", "2026-11-29", "2026-12-09", "Confirmed", 759.19m, 294.51m));
        Assert.DoesNotContain("Total due", AskLanguage.StayFacts("es", "Klara Hofmann", "101", "2026-11-29", "2026-12-09", "Confirmed", 759.19m, 294.51m));
    }

    [Fact]
    public void GroundingKeepsTheSpanishFallbackFacts()
    {
        var facts = AskLanguage.StayFacts("es", "Klara Hofmann", "101", "2026-11-29", "2026-12-09", "Confirmed", 759.19m, 294.51m);
        var kept = AskGrounding.Keep(facts, facts);
        Assert.Contains("759.19", kept);
        Assert.DoesNotContain(AskGrounding.Ungrounded, kept);
    }
}
