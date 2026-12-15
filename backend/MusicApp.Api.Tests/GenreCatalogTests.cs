using MusicApp.Api.Catalog;

namespace MusicApp.Api.Tests;

public class GenreCatalogTests
{
    [Theory]
    [InlineData("Downtempo", "electronic")]
    [InlineData("Hip-Hop/Rap", "hip-hop")]
    [InlineData("R&B/Soul", "rnb-soul")]
    [InlineData("Singer-Songwriter", "folk-acoustic")]
    [InlineData("Drum & Bass", "electronic")]
    [InlineData("Heavy Metal", "metal")]
    [InlineData("Русский рок", "russian")]
    [InlineData("Russian pop", "russian")]
    public void MapGenres_RecognizesAliases(string raw, string expected)
    {
        var genres = GenreCatalog.MapGenres(raw);

        Assert.Contains(expected, genres);
    }

    [Fact]
    public void ResolveGenres_AddsRequiredGenre_AndKeepsKnownOrder()
    {
        var genres = GenreCatalog.ResolveGenres(["Downtempo"], "electronic");

        Assert.Contains("electronic", genres);
        Assert.Equal(genres.OrderBy(GenreCatalog.GenreOrder), genres);
    }

    [Fact]
    public void ResolveGenres_FallsBackToOther()
    {
        var genres = GenreCatalog.ResolveGenres(["unrecognized-style-xyz"]);

        Assert.Equal([GenreCatalog.OtherSlug], genres);
    }

    [Fact]
    public void BuildTags_RemovesStopWordsAndDuplicates()
    {
        var tags = GenreCatalog.BuildTags("The Best Rock Song for You", "live official video rock");

        Assert.Contains("rock", tags);
        Assert.DoesNotContain("song", tags);
        Assert.DoesNotContain("official", tags);
        Assert.DoesNotContain("video", tags);
        Assert.Equal(tags.Count, tags.Distinct().Count());
    }
}
