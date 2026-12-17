using MusicApp.Api.Services;

namespace MusicApp.Api.Tests;

public class RecommendationKeysTests
{
    [Theory]
    [InlineData("Linkin Park", "Numb (Official Music Video) [4K UPGRADE] – Linkin Park", "Some Channel", "Numb")]
    [InlineData("Red Hot Chili Peppers", "Red Hot Chili Peppers - Californication (Official Music Video)", "Other Channel", "Californication")]
    [InlineData("Big Baby Tape", "Big Baby Tape - Turbo (Majestic)", "Big Baby Tape", "Turbo")]
    [InlineData("Rammstein", "Rammstein – DUNKLE WEGE | Dark Industrial Metal", "Rammstein", "Dunkle Wege")]
    [InlineData("Кино", "Кино - Группа крови", "Other Channel", "Группа крови")]
    [InlineData("Artist", "Song (Remix)", "Artist", "Song (Slowed + Reverb)")]
    [InlineData("Artist", "Song feat. Other", "Artist", "Song")]
    [InlineData("EminemMusic", "Eminem - Without Me (Official Music Video)", "Eminem", "Without Me")]
    public void Create_MatchesSongVariants(string artistA, string titleA, string artistB, string titleB)
    {
        var keyA = RecommendationKeys.Create(artistA, titleA);
        var keyB = RecommendationKeys.Create(artistB, titleB);

        Assert.NotEqual("|", keyA);
        Assert.Equal(keyA, keyB);
    }

    [Fact]
    public void Create_ReturnsInvalidKeyForEmptyTitle()
    {
        Assert.Equal("|", RecommendationKeys.Create("Artist", "   "));
    }
}
