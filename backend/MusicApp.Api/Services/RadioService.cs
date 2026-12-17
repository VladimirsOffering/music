using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Catalog;
using MusicApp.Api.Configuration;
using MusicApp.Api.Contracts;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Recommendations;

namespace MusicApp.Api.Services;

public sealed class RadioService(
    AppDbContext db,
    CatalogService catalog,
    RecommendationFeedService feed,
    TrackResolverService resolver,
    RadioRecommendationEngine engine,
    ILogger<RadioService> logger,
    IConfiguration configuration)
{
    public const int DefaultBatchSize = 10;

    private readonly int _batchSize = configuration.GetInt("Radio:BatchSize", DefaultBatchSize);
    private readonly int _resolveConcurrency = Math.Max(1, configuration.GetInt("Radio:ResolveConcurrency", 8));
    private readonly int _maxResolveAttemptsFactor = configuration.GetInt("Radio:MaxResolveAttemptsFactor", 4);
    private readonly int _maxResolveAttemptsMinimum = configuration.GetInt("Radio:MaxResolveAttemptsMinimum", 12);
    private readonly double _defaultNewShare = configuration.GetDouble("Radio:DefaultNewShare", 0.6);
    private readonly string[] _initialGenres = configuration.GetStringArray(
        "Radio:InitialGenres",
        ["russian", "pop", "rock", "hip-hop", "electronic", "rnb-soul", "jazz"]);

    public async Task<RadioStartResponse> StartAsync(
        MusicSource selectedSources,
        double? newShare,
        int userId,
        CancellationToken cancellationToken,
        double? diversity = null)
    {
        var ratio = NormalizeNewShare(newShare);
        var selectionJitter = NormalizeSelectionJitter(diversity);
        var feedback = await LoadFeedbackAsync(userId, cancellationToken);
        var profile = engine.BuildProfile(feedback);
        var initialGenres = BuildInitialGenreSet(profile);
        var warnings = (await catalog.EnsureGenrePoolsAsync(selectedSources, initialGenres, force: false, cancellationToken)).ToList();
        var hasPrompt = !string.IsNullOrWhiteSpace(await db.Users
            .AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.OpencodePrompt)
            .FirstOrDefaultAsync(cancellationToken));
        await feed.ResetForNewStreamAsync(userId, selectedSources, cancellationToken);
        if (hasPrompt)
        {
            await feed.WaitForOpencodeBatchAsync(userId, cancellationToken);
        }

        var activeSessions = await db.RadioSessions
            .Where(session => session.UserId == userId && session.IsActive)
            .ToListAsync(cancellationToken);
        foreach (var active in activeSessions)
        {
            active.IsActive = false;
        }

        var session = new RadioSession
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Sources = selectedSources,
            IsActive = true,
            CreatedAt = DateTime.UtcNow
        };
        db.RadioSessions.Add(session);

        var resolved = await ResolveBatchAsync(
            selectedSources,
            userId,
            _batchSize,
            new HashSet<int>(),
            new HashSet<string>(StringComparer.Ordinal),
            ratio,
            selectionJitter,
            cancellationToken);
        if (resolved.Count == 0)
        {
            warnings.Add("Не удалось подобрать треки для радио. Проверьте источники или попробуйте позже.");
        }

        var position = 0;
        foreach (var track in resolved)
        {
            db.RadioQueueItems.Add(new RadioQueueItem
            {
                SessionId = session.Id,
                TrackId = track.Id,
                Position = position++,
                GeneratedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        var items = await catalog.MapTracksAsync(resolved, userId, cancellationToken);
        return new RadioStartResponse(session.Id, items, warnings.Distinct().ToList());
    }

    public async Task<RadioRefillResponse?> RefillAsync(
        Guid sessionId,
        double? newShare,
        int userId,
        CancellationToken cancellationToken,
        double? diversity = null)
    {
        var ratio = NormalizeNewShare(newShare);
        var selectionJitter = NormalizeSelectionJitter(diversity);
        var session = await db.RadioSessions
            .FirstOrDefaultAsync(
                item => item.Id == sessionId && item.UserId == userId && item.IsActive,
                cancellationToken);
        if (session is null)
        {
            return null;
        }

        var existingItems = await db.RadioQueueItems
            .AsNoTracking()
            .Where(item => item.SessionId == sessionId)
            .OrderBy(item => item.Position)
            .ToListAsync(cancellationToken);
        var existingIds = existingItems.Select(item => item.TrackId).ToHashSet();
        var existingSongKeys = new HashSet<string>(StringComparer.Ordinal);
        if (existingIds.Count > 0)
        {
            var existingTracks = await db.Tracks
                .AsNoTracking()
                .Where(track => existingIds.Contains(track.Id))
                .Select(track => new { track.Artist, track.Title })
                .ToListAsync(cancellationToken);
            foreach (var track in existingTracks)
            {
                var key = RecommendationKeys.Create(track.Artist, track.Title);
                if (key != "|")
                {
                    existingSongKeys.Add(key);
                }
            }
        }

        var warnings = new List<string>();
        var resolved = await ResolveBatchAsync(
            session.Sources,
            userId,
            _batchSize,
            existingIds,
            existingSongKeys,
            ratio,
            selectionJitter,
            cancellationToken);

        if (resolved.Count < _batchSize)
        {
            warnings.AddRange(await catalog.EnsureAllGenrePoolsAsync(session.Sources, force: false, cancellationToken));
            var more = await ResolveBatchAsync(
                session.Sources,
                userId,
                _batchSize - resolved.Count,
                existingIds,
                existingSongKeys,
                ratio,
                selectionJitter,
                cancellationToken);
            resolved.AddRange(more);
        }

        if (resolved.Count == 0)
        {
            warnings.Add("Не удалось подобрать новые треки. Попробуйте обновить поток позже.");
        }

        var nextPosition = existingItems.Count > 0 ? existingItems[^1].Position + 1 : 0;
        foreach (var track in resolved)
        {
            db.RadioQueueItems.Add(new RadioQueueItem
            {
                SessionId = session.Id,
                TrackId = track.Id,
                Position = nextPosition++,
                GeneratedAt = DateTime.UtcNow
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        var items = await catalog.MapTracksAsync(resolved, userId, cancellationToken);
        return new RadioRefillResponse(items, warnings.Distinct().ToList());
    }

    public static TrackFeatures ToFeatures(Track track)
    {
        var genres = track.Genres
            .Select(genre => genre.Genre)
            .OrderBy(GenreCatalog.GenreOrder)
            .ToList();
        if (genres.Count == 0)
        {
            genres.Add(GenreCatalog.OtherSlug);
        }

        var artistKey = GenreCatalog.Normalize(track.Artist);
        if (artistKey.Length == 0)
        {
            artistKey = "unknown";
        }

        return new TrackFeatures(
            track.Id,
            track.Source,
            genres,
            track.Tags.Select(tag => tag.Tag).ToList(),
            artistKey,
            track.Bpm,
            track.MusicalKey,
            track.Popularity);
    }

    private async Task<List<Track>> ResolveBatchAsync(
        MusicSource sources,
        int userId,
        int count,
        HashSet<int> usedTrackIds,
        HashSet<string> usedSongKeys,
        double newShare,
        double? selectionJitter,
        CancellationToken cancellationToken)
    {
        var result = new List<Track>();
        if (count <= 0)
        {
            return result;
        }

        var likedScale = selectionJitter is double diversity && diversity > 0.5
            ? Math.Max(0, (1 - diversity) / 0.5)
            : 1;
        var likedTarget = (int)Math.Floor(count * (1 - newShare) * likedScale);
        if (likedTarget > 0)
        {
            var likedCandidates = await feed.TakeLikedCandidatesAsync(
                userId,
                sources,
                likedTarget,
                cancellationToken);
            await AppendExistingTracksAsync(
                likedCandidates,
                sources,
                result,
                count,
                usedTrackIds,
                usedSongKeys,
                cancellationToken);
        }

        var remaining = count - result.Count;
        if (remaining > 0)
        {
            var newTracks = await ResolveNewCandidatesAsync(
                sources,
                userId,
                remaining,
                usedTrackIds,
                usedSongKeys,
                selectionJitter,
                cancellationToken);
            result.AddRange(newTracks);
        }

        return result;
    }

    private async Task AppendExistingTracksAsync(
        IReadOnlyList<RecommendationCandidate> candidates,
        MusicSource sources,
        List<Track> result,
        int limit,
        HashSet<int> usedTrackIds,
        HashSet<string> usedSongKeys,
        CancellationToken cancellationToken)
    {
        var remaining = limit - result.Count;
        if (remaining <= 0)
        {
            return;
        }

        var work = new List<int>();
        var seen = new HashSet<int>();
        foreach (var candidate in candidates)
        {
            if (work.Count >= remaining)
            {
                break;
            }

            if (candidate.ExistingTrackId is not int trackId ||
                usedTrackIds.Contains(trackId) ||
                !seen.Add(trackId))
            {
                continue;
            }

            work.Add(trackId);
        }

        if (work.Count == 0)
        {
            return;
        }

        using var gate = new SemaphoreSlim(_resolveConcurrency);
        var tasks = work.Select(async trackId =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var track = await resolver.ResolveExistingAsync(trackId, sources, cancellationToken);
                return (TrackId: trackId, Track: track);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to load liked track {TrackId} for radio", trackId);
                return (TrackId: trackId, Track: (Track?)null);
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        var resolved = await Task.WhenAll(tasks);
        foreach (var item in resolved)
        {
            if (result.Count >= limit)
            {
                break;
            }

            if (item.Track is null || usedTrackIds.Contains(item.TrackId))
            {
                continue;
            }

            var songKey = RecommendationKeys.Create(item.Track.Artist, item.Track.Title);
            if (songKey != "|" && usedSongKeys.Contains(songKey))
            {
                continue;
            }

            usedTrackIds.Add(item.TrackId);
            if (songKey != "|")
            {
                usedSongKeys.Add(songKey);
            }

            result.Add(item.Track);
        }
    }

    private async Task<List<Track>> ResolveNewCandidatesAsync(
        MusicSource sources,
        int userId,
        int count,
        HashSet<int> usedTrackIds,
        HashSet<string> usedSongKeys,
        double? selectionJitter,
        CancellationToken cancellationToken)
    {
        var result = new List<Track>();
        if (count <= 0)
        {
            return result;
        }

        var attempts = 0;
        var maxAttempts = Math.Max(count * _maxResolveAttemptsFactor, _maxResolveAttemptsMinimum);
        using var gate = new SemaphoreSlim(_resolveConcurrency);

        while (result.Count < count && attempts < maxAttempts)
        {
            var need = Math.Min(count - result.Count, maxAttempts - attempts);
            var candidates = await feed.TakeCandidatesAsync(userId, sources, need, cancellationToken, selectionJitter);
            if (candidates.Count == 0)
            {
                break;
            }

            var tasks = candidates.Select(async candidate =>
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    return candidate.ExistingTrackId is int existingTrackId
                        ? await resolver.ResolveExistingAsync(existingTrackId, sources, cancellationToken, userId)
                        : await resolver.ResolveAsync(candidate, sources, userId, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        ex,
                        "Failed to resolve recommendation candidate {Artist} - {Title}",
                        candidate.Artist,
                        candidate.Title);
                    return null;
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            var resolved = await Task.WhenAll(tasks);
            foreach (var track in resolved)
            {
                attempts++;
                if (track is null || usedTrackIds.Contains(track.Id))
                {
                    continue;
                }

                var songKey = RecommendationKeys.Create(track.Artist, track.Title);
                if (songKey != "|" && usedSongKeys.Contains(songKey))
                {
                    continue;
                }

                usedTrackIds.Add(track.Id);
                if (songKey != "|")
                {
                    usedSongKeys.Add(songKey);
                }

                result.Add(track);

                if (result.Count >= count)
                {
                    break;
                }
            }
        }

        return result;
    }

    private double NormalizeNewShare(double? value)
    {
        if (value is null || double.IsNaN(value.Value) || double.IsInfinity(value.Value))
        {
            return _defaultNewShare;
        }

        var normalized = value.Value > 1 ? value.Value / 100.0 : value.Value;
        return Math.Clamp(normalized, 0, 1);
    }

    private static double? NormalizeSelectionJitter(double? diversity)
    {
        if (diversity is null || double.IsNaN(diversity.Value) || double.IsInfinity(diversity.Value))
        {
            return null;
        }

        var normalized = diversity.Value > 1 ? diversity.Value / 100.0 : diversity.Value;
        return Math.Clamp(normalized, 0, 1);
    }

    private IReadOnlyList<string> BuildInitialGenreSet(TasteProfile profile)
    {
        var genres = new List<string>(_initialGenres);
        var favoriteGenres = profile.GenreAffinity
            .Where(pair => pair.Value > 0 && pair.Key != GenreCatalog.OtherSlug)
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => pair.Key)
            .Take(2);
        foreach (var genre in favoriteGenres)
        {
            if (!genres.Contains(genre, StringComparer.OrdinalIgnoreCase))
            {
                genres.Add(genre);
            }
        }

        return genres;
    }

    private async Task<IReadOnlyList<FeedbackSample>> LoadFeedbackAsync(
        int userId,
        CancellationToken cancellationToken)
    {
        var rows = await db.Feedbacks
            .AsNoTracking()
            .Where(feedback => feedback.UserId == userId &&
                               (feedback.Value == FeedbackValues.Like || feedback.Value == FeedbackValues.Dislike))
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.Select(feedback => feedback.TrackId).Distinct().ToList();
        var tracks = await db.Tracks
            .AsNoTracking()
            .Include(track => track.Genres)
            .Include(track => track.Tags)
            .AsSplitQuery()
            .Where(track => ids.Contains(track.Id))
            .ToListAsync(cancellationToken);
        var byId = tracks.ToDictionary(track => track.Id);

        return rows
            .Where(feedback => byId.ContainsKey(feedback.TrackId))
            .Select(feedback => new FeedbackSample(ToFeatures(byId[feedback.TrackId]), feedback.Value))
            .ToList();
    }
}
