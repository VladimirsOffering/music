using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Catalog;
using MusicApp.Api.Configuration;
using MusicApp.Api.Contracts;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Sources;

namespace MusicApp.Api.Services;

public sealed class CatalogService(
    AppDbContext db,
    IEnumerable<IMusicSource> sources,
    ILogger<CatalogService> logger,
    IConfiguration configuration)
{
    private readonly TimeSpan _internetArchiveTtl = TimeSpan.FromHours(configuration.GetDouble("Catalog:InternetArchiveTtlHours", 24));
    private readonly TimeSpan _youTubeTtl = TimeSpan.FromHours(configuration.GetDouble("Catalog:YouTubeTtlHours", 12));
    private readonly TimeSpan _retryAfterError = TimeSpan.FromMinutes(configuration.GetDouble("Catalog:RetryAfterErrorMinutes", 5));
    private readonly int _poolLimit = configuration.GetInt("Catalog:PoolLimit", 30);
    private readonly int _searchLimitPerSource = configuration.GetInt("Catalog:SearchLimitPerSource", 25);
    private readonly int _maxParallelFetches = Math.Max(1, configuration.GetInt("Catalog:MaxParallelFetches", 4));
    private readonly int _defaultLimit = configuration.GetInt("Catalog:DefaultLimit", 40);
    private readonly int _maxLimit = configuration.GetInt("Catalog:MaxLimit", 100);

    public int DefaultLimit => _defaultLimit;

    private readonly Dictionary<MusicSource, IMusicSource> _sources = sources.ToDictionary(x => x.Source);

    public async Task<TrackListResponse> GetCatalogAsync(
        string genreSlug,
        MusicSource selectedSources,
        int limit,
        int offset,
        int userId,
        CancellationToken cancellationToken)
    {
        var genre = GenreCatalog.Find(genreSlug)
                    ?? throw new ArgumentException("Неизвестный жанр.");

        limit = Math.Clamp(limit <= 0 ? _defaultLimit : limit, 1, _maxLimit);
        offset = Math.Max(0, offset);

        var warnings = await SyncGenresAsync(selectedSources, [genre], force: false, cancellationToken);
        var sourceList = MusicSources.Split(selectedSources);
        var perSource = new List<List<Track>>();
        var now = DateTime.UtcNow;

        foreach (var source in sourceList)
        {
            var tracks = await db.Tracks
                .AsNoTracking()
                .Include(t => t.Genres)
                .Where(t => t.Source == source
                            && t.Genres.Any(g => g.Genre == genre.Slug)
                            && (t.UnavailableUntil == null || t.UnavailableUntil <= now)
                            && !t.Feedbacks.Any(f => f.UserId == userId && f.Value == FeedbackValues.Dislike))
                .OrderByDescending(t => t.Popularity)
                .ThenBy(t => t.Id)
                .Take(offset + limit)
                .ToListAsync(cancellationToken);

            perSource.Add(tracks);
        }

        var page = Interleave(perSource).Skip(offset).Take(limit).ToList();
        var items = await MapTracksAsync(page, userId, cancellationToken);
        return new TrackListResponse(items, warnings);
    }

    public async Task<TrackListResponse> SearchAsync(
        string query,
        MusicSource selectedSources,
        int userId,
        CancellationToken cancellationToken)
    {
        var trimmed = query.Trim();
        if (trimmed.Length == 0)
        {
            return new TrackListResponse([], []);
        }

        var warnings = new HashSet<string>(StringComparer.Ordinal);
        var perSource = new List<List<Track>>();

        foreach (var sourceKey in MusicSources.Split(selectedSources))
        {
            if (!_sources.TryGetValue(sourceKey, out var source))
            {
                continue;
            }

            try
            {
                var result = await source.SearchAsync(trimmed, _searchLimitPerSource, cancellationToken);
                if (result.Warnings is { Count: > 0 })
                {
                    foreach (var warning in result.Warnings)
                    {
                        warnings.Add(warning);
                    }
                }

                var upserted = await UpsertTracksAsync(result.Tracks, cancellationToken);
                if (upserted.Count > 0)
                {
                    perSource.Add(upserted);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Search failed for source {Source}", sourceKey);
                warnings.Add(SourceUnavailableWarning(sourceKey));
            }
        }

        var ordered = Interleave(perSource);
        var items = await MapTracksAsync(ordered, userId, cancellationToken);
        return new TrackListResponse(items, warnings.ToList());
    }

    public async Task<TrackDto> ResolveYouTubeLinkAsync(string url, int userId, CancellationToken cancellationToken)
    {
        if (!_sources.TryGetValue(MusicSource.YouTube, out var youtube))
        {
            throw new ArgumentException("Источник YouTube недоступен.");
        }

        var resolved = await youtube.ResolveLinkAsync(url, cancellationToken);
        if (resolved is null)
        {
            throw new ArgumentException("Не удалось распознать ссылку на YouTube.");
        }

        var upserted = await UpsertTracksAsync([resolved], cancellationToken);
        var items = await MapTracksAsync(upserted, userId, cancellationToken);
        return items[0];
    }

    public Task<IReadOnlyList<string>> EnsureAllGenrePoolsAsync(
        MusicSource selectedSources,
        bool force,
        CancellationToken cancellationToken)
    {
        return SyncGenresAsync(selectedSources, GenreCatalog.All, force, cancellationToken);
    }

    public Task<IReadOnlyList<string>> EnsureGenrePoolsAsync(
        MusicSource selectedSources,
        IEnumerable<string> genreSlugs,
        bool force,
        CancellationToken cancellationToken)
    {
        var genres = genreSlugs
            .Select(GenreCatalog.Find)
            .Where(g => g is not null)
            .Select(g => g!)
            .DistinctBy(g => g.Slug)
            .ToList();
        return genres.Count == 0
            ? Task.FromResult<IReadOnlyList<string>>([])
            : SyncGenresAsync(selectedSources, genres, force, cancellationToken);
    }

    public async Task<List<Track>> GetRadioCandidatesAsync(
        MusicSource selectedSources,
        int userId,
        CancellationToken cancellationToken)
    {
        var sourceList = MusicSources.Split(selectedSources).ToList();
        var now = DateTime.UtcNow;

        return await db.Tracks
            .AsNoTracking()
            .Include(t => t.Genres)
            .Include(t => t.Tags)
            .AsSplitQuery()
            .Where(t => sourceList.Contains(t.Source)
                        && (t.UnavailableUntil == null || t.UnavailableUntil <= now)
                        && !t.Feedbacks.Any(f => f.UserId == userId && f.Value == FeedbackValues.Dislike))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<TrackDto>> MapTracksAsync(
        IReadOnlyList<Track> tracks,
        int userId,
        CancellationToken cancellationToken)
    {
        if (tracks.Count == 0)
        {
            return [];
        }

        var ids = tracks.Select(t => t.Id).Distinct().ToList();
        var feedback = await db.Feedbacks
            .AsNoTracking()
            .Where(f => f.UserId == userId && ids.Contains(f.TrackId))
            .ToDictionaryAsync(f => f.TrackId, f => f.Value, cancellationToken);

        return tracks.Select(track => MapTrack(track, feedback.GetValueOrDefault(track.Id))).ToList();
    }

    public static string SourceUnavailableWarning(MusicSource source)
    {
        return $"{MusicSources.ToName(source)} временно недоступен — используются сохранённые треки.";
    }

    private static TrackDto MapTrack(Track track, int feedbackValue)
    {
        string? feedback = feedbackValue switch
        {
            FeedbackValues.Like => "like",
            FeedbackValues.Dislike => "dislike",
            _ => null
        };

        var streamUrl = track.Source == MusicSource.InternetArchive && !string.IsNullOrWhiteSpace(track.StreamUrl)
            ? $"/api/tracks/{track.Id}/stream"
            : track.StreamUrl;

        return new TrackDto(
            track.Id,
            MusicSources.ToId(track.Source),
            track.SourceKey,
            track.Title,
            track.Artist,
            track.Album,
            track.ArtworkUrl,
            track.DurationSeconds,
            streamUrl,
            track.SourcePageUrl,
            track.Genres
                .Select(g => g.Genre)
                .OrderBy(GenreCatalog.GenreOrder)
                .ToList(),
            feedback);
    }

    private async Task<IReadOnlyList<string>> SyncGenresAsync(
        MusicSource selectedSources,
        IReadOnlyList<GenreDefinition> genres,
        bool force,
        CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var warnings = new List<string>();
        var warningSet = new HashSet<string>(StringComparer.Ordinal);
        var genreSlugs = genres.Select(g => g.Slug).ToList();

        var trackedStates = await db.SourceGenreStates
            .Where(s => genreSlugs.Contains(s.Genre))
            .ToListAsync(cancellationToken);
        var states = trackedStates.ToDictionary(s => (s.Source, s.Genre));

        SourceGenreState GetOrCreateState(MusicSource source, string genreSlug)
        {
            if (!states.TryGetValue((source, genreSlug), out var state))
            {
                state = new SourceGenreState { Source = source, Genre = genreSlug };
                db.SourceGenreStates.Add(state);
                states[(source, genreSlug)] = state;
            }

            return state;
        }

        void MarkSuccess(MusicSource source, string genreSlug)
        {
            var state = GetOrCreateState(source, genreSlug);
            state.LastSyncedAt = DateTime.UtcNow;
            state.LastError = null;
        }

        void MarkError(MusicSource source, string genreSlug, Exception error)
        {
            var state = GetOrCreateState(source, genreSlug);
            state.LastSyncedAt = DateTime.UtcNow;
            var message = error.Message.Length > 900 ? error.Message[..900] : error.Message;
            state.LastError = message;
            var warning = SourceUnavailableWarning(source);
            if (warningSet.Add(warning))
            {
                warnings.Add(warning);
            }
        }

        bool NeedsSync(SourceGenreState? state, MusicSource source)
        {
            if (force || state is null)
            {
                return true;
            }

            var ttl = source == MusicSource.InternetArchive ? _internetArchiveTtl : _youTubeTtl;
            if (now - state.LastSyncedAt >= ttl)
            {
                return true;
            }

            return state.LastError is not null && now - state.LastSyncedAt >= _retryAfterError;
        }

        foreach (var sourceKey in MusicSources.Split(selectedSources))
        {
            if (!_sources.TryGetValue(sourceKey, out var source))
            {
                continue;
            }

            var pending = genres
                .Where(genre => NeedsSync(states.GetValueOrDefault((sourceKey, genre.Slug)), sourceKey))
                .ToList();

            if (pending.Count == 0)
            {
                continue;
            }

            var hasAnyTracks = await db.Tracks.AsNoTracking().AnyAsync(t => t.Source == sourceKey, cancellationToken);
            if (!hasAnyTracks && pending.Count > 1)
            {
                var first = pending[0];
                var probe = await FetchSafeAsync(source, first.Slug, cancellationToken);
                if (probe.Error is not null)
                {
                    logger.LogWarning(probe.Error, "Probe failed for source {Source}", sourceKey);
                    foreach (var genre in pending)
                    {
                        MarkError(sourceKey, genre.Slug, probe.Error);
                    }

                    await db.SaveChangesAsync(cancellationToken);
                    continue;
                }

                var probeTracks = await UpsertTracksAsync(probe.Result?.Tracks ?? [], cancellationToken);
                _ = probeTracks;
                MarkSuccess(sourceKey, first.Slug);
                await db.SaveChangesAsync(cancellationToken);
                pending.RemoveAt(0);
            }

            if (pending.Count == 0)
            {
                continue;
            }

            using var gate = new SemaphoreSlim(_maxParallelFetches);
            var tasks = pending.Select(async genre =>
            {
                await gate.WaitAsync(cancellationToken);
                try
                {
                    var fetch = await FetchSafeAsync(source, genre.Slug, cancellationToken);
                    return (Genre: genre, Fetch: fetch);
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();

            var results = await Task.WhenAll(tasks);

            foreach (var (genre, fetch) in results)
            {
                if (fetch.Error is not null)
                {
                    logger.LogWarning(fetch.Error, "Sync failed for {Source}/{Genre}", sourceKey, genre.Slug);
                    MarkError(sourceKey, genre.Slug, fetch.Error);
                    continue;
                }

                await UpsertTracksAsync(fetch.Result?.Tracks ?? [], cancellationToken);
                MarkSuccess(sourceKey, genre.Slug);
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        return warnings;
    }

    private async Task<FetchOutcome> FetchSafeAsync(
        IMusicSource source,
        string genreSlug,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await source.GetGenreTracksAsync(genreSlug, _poolLimit, cancellationToken);
            return new FetchOutcome(result, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new FetchOutcome(null, ex);
        }
    }

    public async Task<List<Track>> UpsertTracksAsync(
        IReadOnlyList<SourceTrack> incoming,
        CancellationToken cancellationToken)
    {
        if (incoming.Count == 0)
        {
            return [];
        }

        var distinct = incoming
            .Where(t => !string.IsNullOrWhiteSpace(t.SourceKey))
            .GroupBy(t => (t.Source, t.SourceKey))
            .Select(g => g.First())
            .ToList();

        if (distinct.Count == 0)
        {
            return [];
        }

        var now = DateTime.UtcNow;
        var existingByKey = new Dictionary<(MusicSource, string), Track>();

        foreach (var group in distinct.GroupBy(t => t.Source))
        {
            var keys = group.Select(t => t.SourceKey).Distinct().ToList();
            var existing = await db.Tracks
                .Include(t => t.Genres)
                .Include(t => t.Tags)
                .AsSplitQuery()
                .Where(t => t.Source == group.Key && keys.Contains(t.SourceKey))
                .ToListAsync(cancellationToken);

            foreach (var track in existing)
            {
                existingByKey[(track.Source, track.SourceKey)] = track;
            }
        }

        foreach (var item in distinct)
        {
            if (!existingByKey.TryGetValue((item.Source, item.SourceKey), out var track))
            {
                track = new Track
                {
                    Source = item.Source,
                    SourceKey = item.SourceKey,
                    CreatedAt = now
                };
                db.Tracks.Add(track);
                existingByKey[(item.Source, item.SourceKey)] = track;
            }

            ApplyTrack(track, item, now);
        }

        await db.SaveChangesAsync(cancellationToken);
        return distinct.Select(item => existingByKey[(item.Source, item.SourceKey)]).ToList();
    }

    private static void ApplyTrack(Track track, SourceTrack incoming, DateTime now)
    {
        track.Title = Limit(incoming.Title, 600, "Без названия");
        track.Artist = Limit(incoming.Artist, 400, "Неизвестный исполнитель");
        track.Album = incoming.Album is null ? null : Limit(incoming.Album, 600, string.Empty);
        track.ArtworkUrl = incoming.ArtworkUrl;
        track.DurationSeconds = Math.Max(0, incoming.DurationSeconds);
        track.StreamUrl = incoming.StreamUrl;
        track.SourcePageUrl = incoming.SourcePageUrl;
        track.Popularity = double.IsFinite(incoming.Popularity) ? Math.Max(0, incoming.Popularity) : 0;
        track.Bpm = incoming.Bpm is > 0 ? incoming.Bpm : null;
        track.MusicalKey = incoming.MusicalKey;
        track.LicenseUrl = incoming.LicenseUrl;
        track.RawGenre = incoming.RawGenre;
        track.LastSyncedAt = now;

        var desiredGenres = GenreCatalog.ResolveGenres(incoming.Genres);
        track.Genres.RemoveAll(g => !desiredGenres.Contains(g.Genre, StringComparer.OrdinalIgnoreCase));
        foreach (var genre in desiredGenres)
        {
            if (!track.Genres.Any(g => g.Genre.Equals(genre, StringComparison.OrdinalIgnoreCase)))
            {
                track.Genres.Add(new TrackGenre { Genre = genre });
            }
        }

        var desiredTags = incoming.Tags
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim().ToLowerInvariant())
            .Distinct(StringComparer.Ordinal)
            .Take(12)
            .ToList();
        track.Tags.RemoveAll(t => !desiredTags.Contains(t.Tag, StringComparer.Ordinal));
        foreach (var tag in desiredTags)
        {
            if (!track.Tags.Any(t => t.Tag.Equals(tag, StringComparison.Ordinal)))
            {
                track.Tags.Add(new TrackTag { Tag = tag, Weight = 1 });
            }
        }
    }

    private static string Limit(string value, int maxLength, string fallback)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return fallback;
        }

        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private static List<Track> Interleave(IReadOnlyList<List<Track>> lists)
    {
        var result = new List<Track>();
        var max = lists.Count == 0 ? 0 : lists.Max(l => l.Count);
        for (var i = 0; i < max; i++)
        {
            foreach (var list in lists)
            {
                if (i < list.Count)
                {
                    result.Add(list[i]);
                }
            }
        }

        return result;
    }

    private sealed record FetchOutcome(SourceFetchResult? Result, Exception? Error);
}
