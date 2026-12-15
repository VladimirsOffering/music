using MusicApp.Api.Domain;
using MusicApp.Api.Recommendations;

namespace MusicApp.Api.Tests;

public class RadioRecommendationEngineTests
{
    private static TrackFeatures Feature(
        int id,
        string genre,
        string artist,
        double popularity,
        MusicSource source = MusicSource.InternetArchive,
        string[]? tags = null,
        double? bpm = null,
        string? key = null)
    {
        return new TrackFeatures(
            id,
            source,
            [genre],
            tags ?? [genre],
            artist,
            bpm,
            key,
            popularity);
    }

    [Fact]
    public void ColdStart_PrefersPopularTracks()
    {
        var engine = new RadioRecommendationEngine(0);
        var candidates = new[]
        {
            Feature(1, "electronic", "a", 10),
            Feature(2, "electronic", "b", 1000),
            Feature(3, "rock", "c", 500)
        };

        var result = engine.GenerateBatch(
            candidates,
            [],
            new RadioHistory([]),
            MusicSource.InternetArchive,
            3,
            new Random(1));

        Assert.Equal([2, 3, 1], result.Select(x => x.TrackId));
    }

    [Fact]
    public void Feedback_ChangesGenreAffinity_AndSuppressesDislikedGenre()
    {
        var engine = new RadioRecommendationEngine(0);
        var liked = Feature(1, "electronic", "liked artist", 100, tags: ["synth"]);
        var disliked = Feature(2, "metal", "metal artist", 100, tags: ["heavy"]);
        var feedback = new List<FeedbackSample>
        {
            new(liked, FeedbackValues.Like),
            new(disliked, FeedbackValues.Dislike)
        };

        var profile = engine.BuildProfile(feedback);
        Assert.True(profile.GenreAffinity["electronic"] > 0);
        Assert.True(profile.GenreAffinity["metal"] < 0);

        var candidates = new List<TrackFeatures>();
        for (var i = 0; i < 4; i++)
        {
            candidates.Add(Feature(10 + i, "electronic", $"electronic artist {i}", 500 - i, tags: ["synth"]));
            candidates.Add(Feature(20 + i, "metal", $"metal artist {i}", 100_000 - i, tags: ["heavy"]));
            candidates.Add(Feature(30 + i, "rock", $"rock artist {i}", 400 - i, tags: ["guitar"]));
        }

        var result = engine.GenerateBatch(
            candidates,
            feedback,
            new RadioHistory([]),
            MusicSource.InternetArchive,
            3,
            new Random(1));

        Assert.Equal(3, result.Count);
        Assert.Contains("electronic", result[0].Genres);
        Assert.Contains("electronic", result[1].Genres);
        Assert.DoesNotContain(result, track => track.Genres.Contains("metal"));
    }

    [Fact]
    public void Batch_AvoidsRepeatingArtist()
    {
        var engine = new RadioRecommendationEngine(0);
        var candidates = new List<TrackFeatures>
        {
            Feature(1, "electronic", "artist a", 100),
            Feature(2, "electronic", "artist a", 90),
            Feature(3, "electronic", "artist b", 80),
            Feature(4, "electronic", "artist b", 70),
            Feature(5, "electronic", "artist c", 60),
            Feature(6, "electronic", "artist c", 50)
        };

        var result = engine.GenerateBatch(
            candidates,
            [],
            new RadioHistory([]),
            MusicSource.InternetArchive,
            3,
            new Random(1));

        Assert.Equal(3, result.Select(x => x.ArtistKey).Distinct().Count());
    }

    [Fact]
    public void Batch_DoesNotPlayThreeSameGenresInARow()
    {
        var engine = new RadioRecommendationEngine(0);
        var candidates = new List<TrackFeatures>
        {
            Feature(1, "electronic", "a", 100),
            Feature(2, "electronic", "b", 90),
            Feature(3, "electronic", "c", 80),
            Feature(4, "electronic", "d", 70),
            Feature(5, "rock", "e", 10),
            Feature(6, "rock", "f", 9)
        };

        var result = engine.GenerateBatch(
            candidates,
            [],
            new RadioHistory([]),
            MusicSource.InternetArchive,
            3,
            new Random(1));

        Assert.Equal("electronic", result[0].Genres[0]);
        Assert.Equal("electronic", result[1].Genres[0]);
        Assert.Equal("rock", result[2].Genres[0]);
    }

    [Fact]
    public void Batch_PrioritizesYouTube_WhenBothSourcesSelected()
    {
        var engine = new RadioRecommendationEngine(0);
        var genres = new[] { "electronic", "rock", "pop", "hip-hop", "jazz", "ambient", "blues", "latin" };
        var candidates = new List<TrackFeatures>();
        for (var i = 0; i < 8; i++)
        {
            candidates.Add(Feature(100 + i, genres[i], $"ia artist {i}", 10_000 - i * 10, MusicSource.InternetArchive, ["ia-tag"]));
            candidates.Add(Feature(200 + i, genres[i], $"yt artist {i}", 10_000 - i * 10, MusicSource.YouTube, ["yt-tag"]));
        }

        var feedback = new List<FeedbackSample>
        {
            new(Feature(1, "jazz", "seed artist", 1, tags: ["ia-tag"]), FeedbackValues.Like)
        };

        var result = engine.GenerateBatch(
            candidates,
            feedback,
            new RadioHistory([]),
            MusicSources.All,
            8,
            new Random(1));

        Assert.Equal(8, result.Count);
        Assert.Equal(1, result.Count(x => x.Source == MusicSource.InternetArchive));
        Assert.Equal(7, result.Count(x => x.Source == MusicSource.YouTube));
    }

    [Fact]
    public void Exploration_PicksPopularTracksOutsideTopCandidates()
    {
        var engine = new RadioRecommendationEngine(1);
        var genres = new[]
        {
            "electronic", "rock", "pop", "hip-hop", "rnb-soul",
            "jazz", "classical", "folk-acoustic", "ambient", "metal"
        };
        var candidates = genres
            .Select((genre, index) => Feature(index + 1, genre, $"artist {index}", 100 - index * 10))
            .ToList();

        var result = engine.GenerateBatch(
            candidates,
            [],
            new RadioHistory([]),
            MusicSource.InternetArchive,
            1,
            new Random(1));

        Assert.Single(result);
        Assert.Contains(result[0].TrackId, new[] { 4, 5 });
    }

    [Fact]
    public void PopularTracks_ArePreferredOverObscureOnes_WithSimilarTaste()
    {
        var engine = new RadioRecommendationEngine(0);
        var feedback = new List<FeedbackSample>
        {
            new(Feature(99, "electronic", "seed", 100, tags: ["synth"]), FeedbackValues.Like)
        };
        var candidates = new List<TrackFeatures>
        {
            Feature(1, "electronic", "popular artist", 1_000_000, tags: ["synth"]),
            Feature(2, "electronic", "middle artist", 1_000, tags: ["synth"]),
            Feature(3, "electronic", "obscure artist", 10, tags: ["synth"])
        };

        var result = engine.GenerateBatch(
            candidates,
            feedback,
            new RadioHistory([]),
            MusicSource.InternetArchive,
            3,
            new Random(1));

        Assert.Equal([1, 2, 3], result.Select(x => x.TrackId));
    }

    [Fact]
    public void GenreQuota_IncludesPopularRussianTrack()
    {
        var engine = new RadioRecommendationEngine(0);
        var candidates = new List<TrackFeatures>
        {
            Feature(1, "pop", "artist 1", 1_000_000),
            Feature(2, "rock", "artist 2", 900_000),
            Feature(3, "russian", "artist 3", 880_000),
            Feature(4, "jazz", "artist 4", 850_000),
            Feature(5, "blues", "artist 5", 100)
        };

        var result = engine.GenerateBatch(
            candidates,
            [],
            new RadioHistory([]),
            MusicSource.YouTube,
            2,
            new Random(1),
            [new GenreQuota("russian", 1)]);

        Assert.Equal(2, result.Count);
        Assert.Contains(result, track => track.Genres.Contains("russian"));
        Assert.Equal(1, result[0].TrackId);
        Assert.Equal(3, result[1].TrackId);
    }

    [Fact]
    public void AudioFeatures_AreUsedWhenAvailable()
    {
        var engine = new RadioRecommendationEngine(0);
        var liked = Feature(1, "electronic", "seed", 100, tags: ["synth"], bpm: 120, key: "8A");
        var feedback = new List<FeedbackSample> { new(liked, FeedbackValues.Like) };
        var candidates = new List<TrackFeatures>
        {
            Feature(2, "electronic", "a", 100, tags: ["synth"], bpm: 121, key: "8A"),
            Feature(3, "electronic", "b", 100, tags: ["synth"], bpm: 170, key: "2B")
        };

        var result = engine.GenerateBatch(
            candidates.Select(c => c with { Popularity = 100 }).ToList(),
            feedback,
            new RadioHistory([]),
            MusicSource.InternetArchive,
            1,
            new Random(1));

        Assert.Equal(2, result[0].TrackId);
    }
}
