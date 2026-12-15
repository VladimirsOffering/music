using MusicApp.Api.Domain;

namespace MusicApp.Api.Recommendations;

public sealed record TrackFeatures(
    int TrackId,
    MusicSource Source,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Tags,
    string ArtistKey,
    double? Bpm,
    string? MusicalKey,
    double Popularity);

public sealed record FeedbackSample(TrackFeatures Features, int Value);

public sealed record RadioHistory(IReadOnlyList<TrackFeatures> RecentTracks);

public sealed record GenreQuota(string Genre, int MinimumPerBatch);

public sealed class TasteProfile
{
    public int FeedbackCount { get; init; }
    public int LikeCount { get; init; }
    public int DislikeCount { get; init; }
    public IReadOnlyDictionary<string, double> GenreAffinity { get; init; } = new Dictionary<string, double>();
    public IReadOnlyDictionary<string, double> TagAffinity { get; init; } = new Dictionary<string, double>();
    public IReadOnlyDictionary<string, double> ArtistAffinity { get; init; } = new Dictionary<string, double>();
    public double? AverageLikedBpm { get; init; }
    public string? FavoriteKey { get; init; }
}

public sealed class RadioRecommendationEngine
{
    private const double GenreWeight = 0.28;
    private const double TagWeight = 0.15;
    private const double ArtistWeight = 0.15;
    private const double BpmWeight = 0.03;
    private const double KeyWeight = 0.02;
    private const double PopularityWeight = 0.42;
    private const double NegativeAffinityPopularityFactor = 0.2;
    private const double ExplorationPopularityFloor = 0.5;

    public RadioRecommendationEngine(double explorationRate = 0.2)
    {
        ExplorationRate = Math.Clamp(explorationRate, 0, 1);
    }

    public double ExplorationRate { get; }

    public TasteProfile BuildProfile(IReadOnlyList<FeedbackSample> feedback)
    {
        var genres = new Dictionary<string, Bucket>(StringComparer.OrdinalIgnoreCase);
        var tags = new Dictionary<string, Bucket>(StringComparer.OrdinalIgnoreCase);
        var artists = new Dictionary<string, Bucket>(StringComparer.OrdinalIgnoreCase);
        var likedBpm = new List<double>();
        var likedKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var sample in feedback)
        {
            var value = Math.Sign(sample.Value);
            if (value == 0)
            {
                continue;
            }

            foreach (var genre in sample.Features.Genres.Where(g => !string.IsNullOrWhiteSpace(g)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                GetBucket(genres, genre).Add(value);
            }

            foreach (var tag in sample.Features.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                GetBucket(tags, tag).Add(value);
            }

            if (!string.IsNullOrWhiteSpace(sample.Features.ArtistKey))
            {
                GetBucket(artists, sample.Features.ArtistKey).Add(value);
            }

            if (value > 0)
            {
                if (sample.Features.Bpm is > 0)
                {
                    likedBpm.Add(sample.Features.Bpm.Value);
                }

                if (!string.IsNullOrWhiteSpace(sample.Features.MusicalKey))
                {
                    var key = sample.Features.MusicalKey.Trim();
                    likedKeys[key] = likedKeys.GetValueOrDefault(key) + 1;
                }
            }
        }

        return new TasteProfile
        {
            FeedbackCount = feedback.Count(x => x.Value != 0),
            LikeCount = feedback.Count(x => x.Value > 0),
            DislikeCount = feedback.Count(x => x.Value < 0),
            GenreAffinity = ToAffinity(genres, 1.5),
            TagAffinity = ToAffinity(tags, 2.0),
            ArtistAffinity = ToAffinity(artists, 1.5),
            AverageLikedBpm = likedBpm.Count > 0 ? likedBpm.Average() : null,
            FavoriteKey = likedKeys.Count > 0
                ? likedKeys.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).First().Key
                : null
        };
    }

    public IReadOnlyList<TrackFeatures> GenerateBatch(
        IReadOnlyList<TrackFeatures> candidates,
        IReadOnlyList<FeedbackSample> feedback,
        RadioHistory history,
        MusicSource sources,
        int count,
        Random? random = null,
        IReadOnlyList<GenreQuota>? quotas = null)
    {
        if (candidates.Count == 0 || count <= 0)
        {
            return [];
        }

        var rng = random ?? Random.Shared;
        var profile = BuildProfile(feedback);
        var popularityScores = BuildPopularityScores(candidates, sources);
        var ranked = candidates
            .Select(candidate =>
            {
                var popularityScore = popularityScores.GetValueOrDefault(candidate.TrackId, 0.5);
                return new RankedCandidate(
                    candidate,
                    Score(candidate, profile, popularityScore),
                    popularityScore);
            })
            .OrderByDescending(x => x.Score)
            .ThenByDescending(x => x.Popularity)
            .ThenBy(x => x.Features.TrackId)
            .ToList();

        var rankByTrack = new Dictionary<int, int>();
        for (var i = 0; i < ranked.Count; i++)
        {
            rankByTrack[ranked[i].Features.TrackId] = i;
        }

        var selected = new List<TrackFeatures>();
        var remaining = new List<RankedCandidate>(ranked);
        var recentArtists = history.RecentTracks
            .Where(t => !string.IsNullOrWhiteSpace(t.ArtistKey))
            .Select(t => t.ArtistKey)
            .TakeLast(5)
            .ToList();
        var genreTail = history.RecentTracks
            .TakeLast(2)
            .Select(t => PrimaryGenre(t))
            .ToList();
        var sourceList = MusicSources.Split(sources);
        var preferYouTube = sourceList.Contains(MusicSource.YouTube);
        var sourceCounts = new Dictionary<MusicSource, int>();
        var sourceCaps = BuildSourceCaps(sourceList, count);

        while (selected.Count < count && remaining.Count > 0)
        {
            var eligible = PickEligible(remaining, recentArtists, genreTail, sourceCounts, sourceCaps);
            if (eligible.Count == 0)
            {
                break;
            }

            if (selected.Count == 0)
            {
                if (preferYouTube)
                {
                    var youtubeEligible = eligible
                        .Where(candidate => candidate.Features.Source == MusicSource.YouTube)
                        .ToList();
                    if (youtubeEligible.Count > 0)
                    {
                        eligible = youtubeEligible;
                    }
                }
            }
            else
            {
                var quotaEligible = SelectForQuotas(eligible, selected, quotas);
                if (quotaEligible is not null)
                {
                    eligible = quotaEligible;
                }
            }

            RankedCandidate? pick = null;
            var explore = rng.NextDouble() < ExplorationRate && eligible.Count > 2;
            if (explore)
            {
                var cutoff = Math.Min(3, eligible.Count - 1);
                var explorationPool = eligible
                    .Where(candidate =>
                        rankByTrack.GetValueOrDefault(candidate.Features.TrackId) >= cutoff &&
                        candidate.Popularity >= ExplorationPopularityFloor)
                    .OrderByDescending(candidate => candidate.Popularity)
                    .ThenByDescending(candidate => candidate.Score)
                    .Take(4)
                    .ToList();
                if (explorationPool.Count > 0)
                {
                    pick = explorationPool[rng.Next(explorationPool.Count)];
                }
            }

            pick ??= eligible[0];

            remaining.Remove(pick);
            selected.Add(pick.Features);

            if (!string.IsNullOrWhiteSpace(pick.Features.ArtistKey))
            {
                recentArtists.Add(pick.Features.ArtistKey);
                if (recentArtists.Count > 5)
                {
                    recentArtists.RemoveAt(0);
                }
            }

            genreTail.Add(PrimaryGenre(pick.Features));
            if (genreTail.Count > 2)
            {
                genreTail.RemoveAt(0);
            }

            sourceCounts[pick.Features.Source] = sourceCounts.GetValueOrDefault(pick.Features.Source) + 1;
        }

        return selected;
    }

    private static Dictionary<MusicSource, int> BuildSourceCaps(
        IReadOnlyList<MusicSource> sourceList,
        int count)
    {
        var caps = new Dictionary<MusicSource, int>();
        if (sourceList.Count <= 1)
        {
            if (sourceList.Count == 1)
            {
                caps[sourceList[0]] = int.MaxValue;
            }

            return caps;
        }

        if (sourceList.Contains(MusicSource.YouTube))
        {
            var youtubeCap = Math.Min(count, Math.Max(1, (int)Math.Ceiling(count * 0.85)));
            var otherCap = Math.Max(1, count - youtubeCap);
            foreach (var source in sourceList)
            {
                caps[source] = source == MusicSource.YouTube ? youtubeCap : otherCap;
            }

            return caps;
        }

        var equalCap = (int)Math.Ceiling(count / (double)sourceList.Count) + 1;
        foreach (var source in sourceList)
        {
            caps[source] = equalCap;
        }

        return caps;
    }

    private static List<RankedCandidate>? SelectForQuotas(
        List<RankedCandidate> eligible,
        List<TrackFeatures> selected,
        IReadOnlyList<GenreQuota>? quotas)
    {
        if (quotas is null || quotas.Count == 0)
        {
            return null;
        }

        foreach (var quota in quotas)
        {
            if (quota.MinimumPerBatch <= 0)
            {
                continue;
            }

            var alreadySelected = selected.Count(track =>
                track.Genres.Contains(quota.Genre, StringComparer.OrdinalIgnoreCase));
            if (alreadySelected >= quota.MinimumPerBatch)
            {
                continue;
            }

            var pool = eligible
                .Where(candidate =>
                    candidate.Features.Genres.Contains(quota.Genre, StringComparer.OrdinalIgnoreCase) &&
                    candidate.Popularity >= ExplorationPopularityFloor)
                .ToList();
            if (pool.Count > 0)
            {
                var youtubePool = pool
                    .Where(candidate => candidate.Features.Source == MusicSource.YouTube)
                    .ToList();
                return youtubePool.Count > 0 ? youtubePool : pool;
            }
        }

        return null;
    }

    private static List<RankedCandidate> PickEligible(
        List<RankedCandidate> remaining,
        List<string> recentArtists,
        List<string> genreTail,
        Dictionary<MusicSource, int> sourceCounts,
        IReadOnlyDictionary<MusicSource, int> sourceCaps)
    {
        bool ArtistAllowed(RankedCandidate candidate) =>
            string.IsNullOrWhiteSpace(candidate.Features.ArtistKey) || !recentArtists.Contains(candidate.Features.ArtistKey, StringComparer.OrdinalIgnoreCase);

        bool GenreAllowed(RankedCandidate candidate) =>
            !(genreTail.Count >= 2 &&
              string.Equals(genreTail[^1], PrimaryGenre(candidate.Features), StringComparison.OrdinalIgnoreCase) &&
              string.Equals(genreTail[^2], PrimaryGenre(candidate.Features), StringComparison.OrdinalIgnoreCase));

        bool SourceAllowed(RankedCandidate candidate) =>
            sourceCounts.GetValueOrDefault(candidate.Features.Source) <
            sourceCaps.GetValueOrDefault(candidate.Features.Source, int.MaxValue);

        var strict = remaining.Where(c => ArtistAllowed(c) && GenreAllowed(c) && SourceAllowed(c)).ToList();
        if (strict.Count > 0)
        {
            return strict;
        }

        var withSourceCap = remaining.Where(c => ArtistAllowed(c) && SourceAllowed(c)).ToList();
        if (withSourceCap.Count > 0)
        {
            return withSourceCap;
        }

        var sourceCapOnly = remaining.Where(SourceAllowed).ToList();
        if (sourceCapOnly.Count > 0)
        {
            return sourceCapOnly;
        }

        var withoutSourceCap = remaining.Where(c => ArtistAllowed(c) && GenreAllowed(c)).ToList();
        if (withoutSourceCap.Count > 0)
        {
            return withoutSourceCap;
        }

        var artistOnly = remaining.Where(ArtistAllowed).ToList();
        return artistOnly.Count > 0 ? artistOnly : remaining;
    }

    private static double Score(
        TrackFeatures candidate,
        TasteProfile profile,
        double popularityScore)
    {
        var genreScore = candidate.Genres.Count > 0
            ? candidate.Genres.Average(g => profile.GenreAffinity.GetValueOrDefault(g))
            : 0;
        var tagScore = candidate.Tags.Count > 0
            ? candidate.Tags.Average(t => profile.TagAffinity.GetValueOrDefault(t))
            : 0;
        var artistScore = string.IsNullOrWhiteSpace(candidate.ArtistKey)
            ? 0
            : profile.ArtistAffinity.GetValueOrDefault(candidate.ArtistKey);

        var weightSum = GenreWeight + TagWeight + ArtistWeight + PopularityWeight;
        var popularityFactor = genreScore < -0.05 || tagScore < -0.05
            ? NegativeAffinityPopularityFactor
            : 1.0;
        var score = GenreWeight * genreScore + TagWeight * tagScore + ArtistWeight * artistScore;
        score += PopularityWeight * popularityFactor * popularityScore;

        if (candidate.Bpm is > 0 && profile.AverageLikedBpm is > 0)
        {
            weightSum += BpmWeight;
            var relativeDistance = Math.Abs(candidate.Bpm.Value - profile.AverageLikedBpm.Value) / profile.AverageLikedBpm.Value;
            score += BpmWeight * Math.Clamp(1 - relativeDistance / 0.15, 0, 1);
        }

        if (!string.IsNullOrWhiteSpace(candidate.MusicalKey) && !string.IsNullOrWhiteSpace(profile.FavoriteKey))
        {
            weightSum += KeyWeight;
            if (string.Equals(candidate.MusicalKey.Trim(), profile.FavoriteKey, StringComparison.OrdinalIgnoreCase))
            {
                score += KeyWeight;
            }
        }

        return profile.FeedbackCount == 0 ? popularityScore : score / weightSum;
    }

    private static Dictionary<int, double> BuildPopularityScores(
        IReadOnlyList<TrackFeatures> candidates,
        MusicSource sources)
    {
        var result = new Dictionary<int, double>();
        foreach (var source in MusicSources.Split(sources))
        {
            var sourceCandidates = candidates.Where(c => c.Source == source).ToList();
            if (sourceCandidates.Count == 0)
            {
                continue;
            }

            var sortedValues = sourceCandidates
                .Select(c => Math.Log(1 + Math.Max(0, c.Popularity)))
                .OrderBy(value => value)
                .ToArray();

            foreach (var candidate in sourceCandidates)
            {
                var value = Math.Log(1 + Math.Max(0, candidate.Popularity));
                var lower = LowerBound(sortedValues, value);
                var upper = UpperBound(sortedValues, value);
                var averageRank = (lower + upper - 1) / 2.0;
                result[candidate.TrackId] = sortedValues.Length <= 1
                    ? 0.5
                    : averageRank / (sortedValues.Length - 1);
            }
        }

        return result;
    }

    private static int LowerBound(double[] values, double target)
    {
        var low = 0;
        var high = values.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (values[middle] < target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static int UpperBound(double[] values, double target)
    {
        var low = 0;
        var high = values.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (values[middle] <= target)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static Bucket GetBucket(Dictionary<string, Bucket> buckets, string key)
    {
        if (!buckets.TryGetValue(key, out var bucket))
        {
            bucket = new Bucket();
            buckets[key] = bucket;
        }

        return bucket;
    }

    private static IReadOnlyDictionary<string, double> ToAffinity(Dictionary<string, Bucket> buckets, double smoothing)
    {
        return buckets.ToDictionary(
            pair => pair.Key,
            pair => Math.Clamp(pair.Value.Sum / (pair.Value.AbsoluteSum + smoothing), -1, 1),
            StringComparer.OrdinalIgnoreCase);
    }

    private static string PrimaryGenre(TrackFeatures track)
    {
        return track.Genres.Count > 0 ? track.Genres[0] : "other";
    }

    private sealed class Bucket
    {
        public double Sum { get; private set; }
        public double AbsoluteSum { get; private set; }

        public void Add(int value)
        {
            Sum += value;
            AbsoluteSum += Math.Abs(value);
        }
    }

    private sealed record RankedCandidate(TrackFeatures Features, double Score, double Popularity);
}
