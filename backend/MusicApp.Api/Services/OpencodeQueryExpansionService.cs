using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Catalog;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Sources;

namespace MusicApp.Api.Services;

public sealed class OpencodeQueryExpansionService(
    IServiceScopeFactory scopeFactory,
    ILogger<OpencodeQueryExpansionService> logger)
{
    private const int SearchLimitPerSource = 6;
    private const int MaxCandidatesPerQuery = 4;
    private const int QueryConcurrency = 4;
    private const int MinDurationSeconds = 30;
    private const int MaxDurationSeconds = 1800;

    public async Task<IReadOnlyList<RecommendationCandidate>> ExpandAsync(
        IReadOnlyList<string> queries,
        MusicSource selectedSources,
        int userId,
        CancellationToken cancellationToken)
    {
        var distinctQueries = queries
            .Select(query => query.Trim())
            .Where(query => query.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (distinctQueries.Count == 0)
        {
            return [];
        }

        using var scope = scopeFactory.CreateScope();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogService>();
        var sources = scope.ServiceProvider.GetRequiredService<IEnumerable<IMusicSource>>()
            .Where(source => selectedSources.HasFlag(source.Source))
            .ToList();
        if (sources.Count == 0)
        {
            return [];
        }

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var feedback = await db.Feedbacks
            .AsNoTracking()
            .Where(item => item.UserId == userId &&
                           (item.Value == FeedbackValues.Like || item.Value == FeedbackValues.Dislike))
            .Select(item => new { item.TrackId, item.Value })
            .ToListAsync(cancellationToken);
        var likedIds = feedback
            .Where(item => item.Value == FeedbackValues.Like)
            .Select(item => item.TrackId)
            .ToHashSet();
        var dislikedIds = feedback
            .Where(item => item.Value == FeedbackValues.Dislike)
            .Select(item => item.TrackId)
            .ToHashSet();
        var checker = sources.OfType<IVideoEmbeddabilityChecker>().FirstOrDefault();

        using var gate = new SemaphoreSlim(QueryConcurrency);
        var tasks = distinctQueries.Select(async query =>
        {
            await gate.WaitAsync(cancellationToken);
            try
            {
                var tracks = await SearchQueryAsync(query, sources, checker, cancellationToken);
                return new QuerySearchResult(query, tracks);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to expand opencode query {Query}", query);
                return new QuerySearchResult(query, Array.Empty<SourceTrack>());
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        var results = await Task.WhenAll(tasks);
        var desired = new List<(string Query, SourceTrack Track)>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            foreach (var track in result.Tracks)
            {
                var key = RecommendationKeys.Create(track.Artist, track.Title);
                if (key == "|" || !seenKeys.Add(key))
                {
                    continue;
                }

                desired.Add((result.Query, track));
            }
        }

        if (desired.Count == 0)
        {
            return [];
        }

        var savedTracks = await catalog.UpsertTracksAsync(desired.Select(item => item.Track).ToList(), cancellationToken);
        var savedByKey = savedTracks
            .GroupBy(track => (track.Source, track.SourceKey))
            .ToDictionary(group => group.Key, group => group.First());
        var candidates = new List<RecommendationCandidate>();
        var seenTrackIds = new HashSet<int>();
        var now = DateTime.UtcNow;

        foreach (var item in desired)
        {
            if (!savedByKey.TryGetValue((item.Track.Source, item.Track.SourceKey), out var track))
            {
                continue;
            }

            if (!seenTrackIds.Add(track.Id) ||
                likedIds.Contains(track.Id) ||
                dislikedIds.Contains(track.Id) ||
                (track.UnavailableUntil is { } unavailableUntil && unavailableUntil > now))
            {
                continue;
            }

            var key = RecommendationKeys.Create(track.Artist, track.Title);
            if (key == "|")
            {
                continue;
            }

            var genres = track.Genres
                .Select(genre => genre.Genre)
                .OrderBy(GenreCatalog.GenreOrder)
                .ToList();
            if (genres.Count == 0)
            {
                genres = GenreCatalog.ResolveGenres(new[] { item.Query, track.Title, track.Artist }).ToList();
            }

            candidates.Add(new RecommendationCandidate(
                track.Artist,
                track.Title,
                genres,
                track.DurationSeconds,
                "opencode",
                key,
                track.Id));
        }

        return candidates;
    }

    private async Task<IReadOnlyList<SourceTrack>> SearchQueryAsync(
        string query,
        IReadOnlyList<IMusicSource> sources,
        IVideoEmbeddabilityChecker? checker,
        CancellationToken cancellationToken)
    {
        var sourceTasks = sources.Select(async source =>
        {
            try
            {
                var result = await source.SearchAsync(query, SearchLimitPerSource, cancellationToken);
                return result.Tracks;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Search failed for {Source} while expanding opencode query {Query}", source.Source, query);
                return (IReadOnlyList<SourceTrack>)Array.Empty<SourceTrack>();
            }
        }).ToList();

        var results = await Task.WhenAll(sourceTasks);
        var ordered = new List<SourceTrack>();
        var max = results.Length == 0 ? 0 : results.Max(list => list.Count);
        for (var index = 0; index < max; index++)
        {
            foreach (var list in results)
            {
                if (index < list.Count)
                {
                    ordered.Add(list[index]);
                }
            }
        }

        var selected = new List<SourceTrack>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var track in ordered)
        {
            if (selected.Count >= MaxCandidatesPerQuery)
            {
                break;
            }

            if (string.IsNullOrWhiteSpace(track.SourceKey) || string.IsNullOrWhiteSpace(track.Title))
            {
                continue;
            }

            if (track.DurationSeconds > 0 &&
                (track.DurationSeconds < MinDurationSeconds || track.DurationSeconds > MaxDurationSeconds))
            {
                continue;
            }

            if (track.Source == MusicSource.InternetArchive && string.IsNullOrWhiteSpace(track.StreamUrl))
            {
                continue;
            }

            var key = RecommendationKeys.Create(track.Artist, track.Title);
            if (key == "|" || !seenKeys.Add(key))
            {
                continue;
            }

            if (track.Source == MusicSource.YouTube && checker is not null)
            {
                bool? embeddable = null;
                try
                {
                    embeddable = await checker.IsEmbeddableAsync(track.SourceKey, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Embeddability check failed for {VideoId}", track.SourceKey);
                }

                if (embeddable == false)
                {
                    continue;
                }
            }

            selected.Add(track);
        }

        return selected;
    }

    private sealed record QuerySearchResult(string Query, IReadOnlyList<SourceTrack> Tracks);
}
