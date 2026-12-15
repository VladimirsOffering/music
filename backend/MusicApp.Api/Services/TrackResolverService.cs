using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Catalog;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Sources;

namespace MusicApp.Api.Services;

public sealed class TrackResolverService(
    IEnumerable<IMusicSource> sources,
    CatalogService catalog,
    AppDbContext db,
    ILogger<TrackResolverService> logger)
{
    private const double YouTubeThreshold = 0.55;

    private readonly Dictionary<MusicSource, IMusicSource> _sources = sources.ToDictionary(source => source.Source);
    private readonly SemaphoreSlim _dbGate = new(1, 1);

    public async Task<Track?> ResolveExistingAsync(
        int trackId,
        MusicSource selectedSources,
        CancellationToken cancellationToken,
        int? rejectFeedbackForUserId = null)
    {
        await _dbGate.WaitAsync(cancellationToken);
        Track? track;
        try
        {
            track = await db.Tracks
                .AsNoTracking()
                .Include(item => item.Genres)
                .FirstOrDefaultAsync(item => item.Id == trackId, cancellationToken);
        }
        finally
        {
            _dbGate.Release();
        }

        if (track is null || !selectedSources.HasFlag(track.Source))
        {
            return null;
        }

        if (track.UnavailableUntil is { } unavailableUntil && unavailableUntil > DateTime.UtcNow)
        {
            return null;
        }

        if (rejectFeedbackForUserId is int userId)
        {
            await _dbGate.WaitAsync(cancellationToken);
            bool hasFeedback;
            try
            {
                hasFeedback = await db.Feedbacks
                    .AsNoTracking()
                    .AnyAsync(
                        item => item.UserId == userId &&
                                item.TrackId == track.Id &&
                                (item.Value == FeedbackValues.Like || item.Value == FeedbackValues.Dislike),
                        cancellationToken);
            }
            finally
            {
                _dbGate.Release();
            }

            if (hasFeedback)
            {
                return null;
            }
        }

        if (track.Source == MusicSource.YouTube)
        {
            var embeddable = await IsEmbeddableAsync(track.SourceKey, cancellationToken);
            if (embeddable == false)
            {
                await _dbGate.WaitAsync(cancellationToken);
                try
                {
                    await db.Tracks
                        .Where(item => item.Id == track.Id)
                        .ExecuteUpdateAsync(
                            setters => setters.SetProperty(
                                item => item.UnavailableUntil,
                                DateTime.UtcNow.AddDays(30)),
                            cancellationToken);
                }
                finally
                {
                    _dbGate.Release();
                }

                return null;
            }
        }

        return track;
    }

    public async Task<Track?> ResolveAsync(
        RecommendationCandidate candidate,
        MusicSource selectedSources,
        int userId,
        CancellationToken cancellationToken)
    {
        IMusicSource? internetArchive = null;
        IMusicSource? youtube = null;
        if (selectedSources.HasFlag(MusicSource.InternetArchive))
        {
            _sources.TryGetValue(MusicSource.InternetArchive, out internetArchive);
        }

        if (selectedSources.HasFlag(MusicSource.YouTube))
        {
            _sources.TryGetValue(MusicSource.YouTube, out youtube);
        }

        if (internetArchive is null && youtube is null)
        {
            return null;
        }

        var query = BuildQuery(candidate);
        var archiveTask = internetArchive is null
            ? Task.FromResult<SourceFetchResult?>(null)
            : SafeSearchAsync(internetArchive, query, 5, cancellationToken);
        var youtubeTask = youtube is null
            ? Task.FromResult<SourceFetchResult?>(null)
            : SafeSearchAsync(youtube, query, 6, cancellationToken);

        await Task.WhenAll(archiveTask, youtubeTask);
        var archiveResult = await archiveTask;
        var youtubeResult = await youtubeTask;

        SourceTrack? resolved = null;
        if (archiveResult is not null)
        {
            var match = FindInternetArchiveMatch(candidate, archiveResult.Tracks);
            if (match is not null)
            {
                resolved = BuildInternetArchiveTrack(candidate, match);
            }
        }

        if (resolved is null && youtubeResult is not null)
        {
            var match = await FindEmbeddableYouTubeTrackAsync(candidate, youtubeResult.Tracks, cancellationToken);
            if (match is not null)
            {
                resolved = BuildYouTubeTrack(candidate, match, query);
            }
        }

        if (resolved is null)
        {
            return null;
        }

        await _dbGate.WaitAsync(cancellationToken);
        try
        {
            var saved = await catalog.UpsertTracksAsync([resolved], cancellationToken);
            if (saved.Count == 0)
            {
                return null;
            }

            var track = saved[0];
            var feedback = await db.Feedbacks
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    item => item.UserId == userId && item.TrackId == track.Id,
                    cancellationToken);
            if (feedback is not null &&
                (feedback.Value == FeedbackValues.Like || feedback.Value == FeedbackValues.Dislike))
            {
                return null;
            }

            return track;
        }
        finally
        {
            _dbGate.Release();
        }
    }

    private async Task<SourceFetchResult?> SafeSearchAsync(
        IMusicSource source,
        string query,
        int limit,
        CancellationToken cancellationToken)
    {
        try
        {
            return await source.SearchAsync(query, limit, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Search failed for {Source} while resolving a recommendation candidate", source.Source);
            return null;
        }
    }

    private static SourceTrack? FindInternetArchiveMatch(
        RecommendationCandidate candidate,
        IReadOnlyList<SourceTrack> tracks)
    {
        SourceTrack? best = null;
        var bestScore = 0.0;

        foreach (var track in tracks)
        {
            var titleScore = TitleScore(candidate.Title, track.Title);
            if (titleScore < 0.95)
            {
                continue;
            }

            var artistScore = ArtistScore(candidate.Artist, track.Artist);
            if (artistScore < 0.6)
            {
                continue;
            }

            var score = 0.7 * titleScore + 0.3 * artistScore;
            if (score > bestScore)
            {
                bestScore = score;
                best = track;
            }
        }

        return best;
    }

    private async Task<SourceTrack?> FindEmbeddableYouTubeTrackAsync(
        RecommendationCandidate candidate,
        IReadOnlyList<SourceTrack> tracks,
        CancellationToken cancellationToken)
    {
        var scored = tracks
            .Select(track => new { Track = track, Score = YouTubeMatchScore(candidate, track) })
            .Where(item => item.Score >= YouTubeThreshold)
            .OrderByDescending(item => item.Score)
            .Take(4)
            .ToList();

        foreach (var item in scored)
        {
            var embeddable = await IsEmbeddableAsync(item.Track.SourceKey, cancellationToken);
            if (embeddable == false)
            {
                continue;
            }

            return item.Track;
        }

        return null;
    }

    private async Task<bool?> IsEmbeddableAsync(string videoId, CancellationToken cancellationToken)
    {
        var checker = _sources.Values.OfType<IVideoEmbeddabilityChecker>().FirstOrDefault();
        if (checker is null)
        {
            return null;
        }

        try
        {
            return await checker.IsEmbeddableAsync(videoId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Embeddability check failed for {VideoId}", videoId);
            return null;
        }
    }

    private static double YouTubeMatchScore(RecommendationCandidate candidate, SourceTrack track)
    {
        var titleScore = TitleScore(candidate.Title, track.Title);
        var artistScore = ArtistScore(candidate.Artist, track.Artist);
        var durationScore = 0.0;
        if (candidate.DurationSeconds > 0 && track.DurationSeconds > 0)
        {
            var difference = Math.Abs(candidate.DurationSeconds - track.DurationSeconds);
            durationScore = Math.Clamp(
                1 - difference / Math.Max(15.0, candidate.DurationSeconds * 0.25),
                0,
                1);
        }

        return 0.6 * titleScore + 0.25 * artistScore + 0.15 * durationScore;
    }

    private static SourceTrack BuildInternetArchiveTrack(RecommendationCandidate candidate, SourceTrack match)
    {
        var genreHints = candidate.Genres
            .Concat(match.Genres)
            .Append(candidate.Title)
            .Append(candidate.Artist)
            .ToList();
        var genres = GenreCatalog.ResolveGenres(genreHints);
        var tags = GenreCatalog.BuildTags(candidate.Title, candidate.Artist, match.Album, match.RawGenre);

        return new SourceTrack(
            MusicSource.InternetArchive,
            match.SourceKey,
            candidate.Title,
            candidate.Artist,
            match.Album,
            match.ArtworkUrl,
            candidate.DurationSeconds > 0 ? candidate.DurationSeconds : match.DurationSeconds,
            match.StreamUrl,
            match.SourcePageUrl,
            match.Popularity,
            match.Bpm,
            match.MusicalKey,
            match.LicenseUrl,
            match.RawGenre,
            genres,
            tags);
    }

    private static SourceTrack BuildYouTubeTrack(
        RecommendationCandidate candidate,
        SourceTrack match,
        string query)
    {
        var genreHints = candidate.Genres
            .Concat(match.Genres)
            .Append(candidate.Title)
            .Append(candidate.Artist)
            .Append(query)
            .ToList();
        if (GenreCatalog.ContainsCyrillic(candidate.Title, candidate.Artist))
        {
            genreHints.Add("russian");
        }

        var genres = GenreCatalog.ResolveGenres(genreHints);
        var tags = GenreCatalog.BuildTags(candidate.Title, candidate.Artist, match.Album, match.RawGenre, query);

        return new SourceTrack(
            MusicSource.YouTube,
            match.SourceKey,
            candidate.Title,
            candidate.Artist,
            match.Album,
            match.ArtworkUrl,
            candidate.DurationSeconds > 0 ? candidate.DurationSeconds : match.DurationSeconds,
            null,
            match.SourcePageUrl,
            match.Popularity,
            match.Bpm,
            match.MusicalKey,
            null,
            match.RawGenre,
            genres,
            tags);
    }

    private static string BuildQuery(RecommendationCandidate candidate)
    {
        return string.IsNullOrWhiteSpace(candidate.Artist)
            ? candidate.Title
            : $"{candidate.Artist} {candidate.Title}";
    }

    private static double TitleScore(string wantedTitle, string candidateTitle)
    {
        var wanted = GenreCatalog.Normalize(wantedTitle);
        var candidate = GenreCatalog.Normalize(candidateTitle);
        if (wanted.Length == 0 || candidate.Length == 0)
        {
            return 0;
        }

        if (candidate.Contains(wanted, StringComparison.Ordinal))
        {
            return 1;
        }

        if (wanted.Contains(candidate, StringComparison.Ordinal) && candidate.Length >= Math.Min(wanted.Length, 6))
        {
            return 0.85;
        }

        var wantedTokens = wanted.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var candidateTokens = candidate.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        if (wantedTokens.Length == 0 || candidateTokens.Count == 0)
        {
            return 0;
        }

        return 0.8 * wantedTokens.Count(candidateTokens.Contains) / wantedTokens.Length;
    }

    private static double ArtistScore(string wantedArtists, string candidateArtist)
    {
        var candidate = GenreCatalog.Normalize(candidateArtist);
        if (candidate.Length == 0)
        {
            return 0;
        }

        var parts = wantedArtists
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(GenreCatalog.Normalize)
            .Where(part => part.Length >= 2)
            .ToList();
        if (parts.Count == 0)
        {
            var single = GenreCatalog.Normalize(wantedArtists);
            if (single.Length >= 2)
            {
                parts.Add(single);
            }
        }

        foreach (var part in parts)
        {
            if (candidate.Contains(part, StringComparison.Ordinal) ||
                part.Contains(candidate, StringComparison.Ordinal))
            {
                return 1;
            }
        }

        var artistTokens = parts
            .SelectMany(part => part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(token => token.Length >= 3)
            .ToHashSet(StringComparer.Ordinal);
        if (artistTokens.Count == 0)
        {
            return 0;
        }

        var candidateTokens = candidate
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(token => token.Length >= 3)
            .ToHashSet(StringComparer.Ordinal);
        return 0.7 * artistTokens.Count(candidateTokens.Contains) / artistTokens.Count;
    }
}
