using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Catalog;
using MusicApp.Api.Configuration;
using MusicApp.Api.Contracts;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Sources;

namespace MusicApp.Api.Services;

public sealed partial class YandexImportService(
    YandexMusicClient yandex,
    YouTubeSource youtube,
    CatalogService catalog,
    AppDbContext db,
    ILogger<YandexImportService> logger,
    IConfiguration configuration)
{
    private readonly double _matchThreshold = configuration.GetDouble("Import:MatchThreshold", 0.55);
    private readonly int _searchLimit = configuration.GetInt("Import:SearchLimit", 6);
    private readonly int _parallelSearches = Math.Max(1, configuration.GetInt("Import:ParallelSearches", 4));
    private readonly int _candidateLimit = Math.Max(1, configuration.GetInt("Import:CandidateLimit", 4));

    public async Task<YandexImportResponse> ImportAsync(
        string? url,
        int userId,
        CancellationToken cancellationToken)
    {
        var playlistPath = BuildPlaylistPath(url);

        YandexPlaylist playlist;
        try
        {
            playlist = await yandex.GetPlaylistAsync(playlistPath, cancellationToken);
        }
        catch (ImportException)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Yandex Music playlist request failed for {PlaylistPath}", playlistPath);
            throw new ImportException(
                "Не удалось получить плейлист из Яндекс Музыки. Проверьте ссылку и попробуйте ещё раз.",
                502);
        }

        var tracks = playlist.Tracks;
        if (tracks.Count == 0)
        {
            throw new ImportException("В плейлисте нет доступных треков.", 400);
        }

        var resolved = new SourceTrack?[tracks.Count];
        var failures = new ImportFailure?[tracks.Count];

        try
        {
            var probe = await youtube.SearchAsync(BuildQuery(tracks[0]), _searchLimit, cancellationToken);
            resolved[0] = await ResolveTrackAsync(tracks[0], probe.Tracks, cancellationToken);
            if (resolved[0] is null)
            {
                failures[0] = new ImportFailure(tracks[0], "Не найдено подходящее видео на YouTube");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "YouTube probe failed during Yandex import");
            throw new ImportException(
                "YouTube недоступен — не удалось подобрать треки для импорта. Проверьте доступ к youtube.com и повторите попытку.",
                503);
        }

        using var gate = new SemaphoreSlim(_parallelSearches);
        var tasks = tracks.Skip(1).Select(async (track, offset) =>
        {
            var index = offset + 1;
            await gate.WaitAsync(cancellationToken);
            try
            {
                var result = await youtube.SearchAsync(BuildQuery(track), _searchLimit, cancellationToken);
                resolved[index] = await ResolveTrackAsync(track, result.Tracks, cancellationToken);
                if (resolved[index] is null)
                {
                    failures[index] = new ImportFailure(track, "Не найдено подходящее видео на YouTube");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "YouTube search failed during import for {Title}", track.Title);
                failures[index] = new ImportFailure(track, "Ошибка поиска на YouTube");
            }
            finally
            {
                gate.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);

        var matched = resolved.Where(track => track is not null).Select(track => track!).ToList();
        if (matched.Count == 0)
        {
            throw new ImportException(
                "Не удалось подобрать ни один трек на YouTube. Попробуйте повторить импорт позже.",
                502);
        }

        var saved = await catalog.UpsertTracksAsync(matched, cancellationToken);
        var trackIds = saved.Select(track => track.Id).Distinct().ToList();
        var existing = await db.Feedbacks
            .Where(feedback => feedback.UserId == userId && trackIds.Contains(feedback.TrackId))
            .ToDictionaryAsync(feedback => feedback.TrackId, cancellationToken);
        var now = DateTime.UtcNow;

        foreach (var trackId in trackIds)
        {
            if (existing.TryGetValue(trackId, out var feedback))
            {
                feedback.Value = FeedbackValues.Like;
                feedback.UpdatedAt = now;
            }
            else
            {
                db.Feedbacks.Add(new Feedback
                {
                    UserId = userId,
                    TrackId = trackId,
                    Value = FeedbackValues.Like,
                    UpdatedAt = now
                });
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var skipped = new List<YandexImportSkippedTrack>();
        for (var index = 0; index < failures.Length; index++)
        {
            var failure = failures[index];
            if (failure is not null)
            {
                skipped.Add(new YandexImportSkippedTrack(
                    failure.Track.Title,
                    failure.Track.Artists,
                    failure.Reason));
            }
        }

        return new YandexImportResponse(playlist.Title, tracks.Count, trackIds.Count, skipped);
    }

    private static string BuildPlaylistPath(string? url)
    {
        var trimmed = url?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw new ImportException("Вставьте ссылку на плейлист Яндекс Музыки.");
        }

        if (DirectPlaylistId().IsMatch(trimmed))
        {
            return $"playlist/{trimmed}";
        }

        var userMatch = UserPlaylistLink().Match(trimmed);
        if (userMatch.Success)
        {
            return $"users/{userMatch.Groups[1].Value}/playlists/{userMatch.Groups[2].Value}";
        }

        var playlistMatch = PlaylistLink().Match(trimmed);
        if (playlistMatch.Success)
        {
            var id = playlistMatch.Groups[1].Value;
            if (!SafePlaylistId().IsMatch(id))
            {
                throw new ImportException("Ссылка на плейлист Яндекс Музыки имеет неверный формат.");
            }

            return $"playlist/{id}";
        }

        throw new ImportException(
            "Не удалось распознать ссылку на плейлист Яндекс Музыки. Пример: https://music.yandex.ru/playlists/lk.…");
    }

    private static string BuildQuery(YandexPlaylistTrack track)
    {
        var artists = string.Join(' ', track.Artists.Take(2));
        return string.IsNullOrWhiteSpace(artists) ? track.Title : $"{artists} {track.Title}";
    }

    private async Task<SourceTrack?> ResolveTrackAsync(
        YandexPlaylistTrack track,
        IReadOnlyList<SourceTrack> candidates,
        CancellationToken cancellationToken)
    {
        var scored = candidates
            .Select(candidate => new { Track = candidate, Score = MatchScore(track, candidate) })
            .Where(item => item.Score >= _matchThreshold)
            .OrderByDescending(item => item.Score)
            .Take(_candidateLimit)
            .ToList();

        foreach (var item in scored)
        {
            bool? embeddable = null;
            try
            {
                embeddable = await youtube.IsEmbeddableAsync(item.Track.SourceKey, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Embeddability check failed during Yandex import for {VideoId}", item.Track.SourceKey);
            }

            if (embeddable == false)
            {
                continue;
            }

            return BuildImportedTrack(track, item.Track);
        }

        return null;
    }

    private static SourceTrack BuildImportedTrack(YandexPlaylistTrack track, SourceTrack candidate)
    {
        var artistText = string.Join(", ", track.Artists);
        var genreHints = new List<string> { track.Title, artistText };
        if (!string.IsNullOrWhiteSpace(track.Album))
        {
            genreHints.Add(track.Album);
        }

        if (!string.IsNullOrWhiteSpace(track.Genre))
        {
            genreHints.Add(track.Genre);
        }

        if (GenreCatalog.ContainsCyrillic(track.Title, artistText, track.Album) ||
            (track.Genre?.StartsWith("rus", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            genreHints.Add("russian");
        }

        var genres = GenreCatalog.ResolveGenres(genreHints);
        var tags = GenreCatalog.BuildTags(track.Title, artistText, track.Album, track.Genre);
        var duration = track.DurationSeconds > 0 ? track.DurationSeconds : candidate.DurationSeconds;
        var artwork = BuildCoverUrl(track.CoverUri) ?? candidate.ArtworkUrl;

        return new SourceTrack(
            MusicSource.YouTube,
            candidate.SourceKey,
            track.Title,
            artistText,
            track.Album,
            artwork,
            duration,
            null,
            $"https://www.youtube.com/watch?v={candidate.SourceKey}",
            candidate.Popularity,
            candidate.Bpm,
            candidate.MusicalKey,
            null,
            track.Genre,
            genres,
            tags);
    }

    private static double MatchScore(YandexPlaylistTrack track, SourceTrack candidate)
    {
        var titleScore = TitleScore(track.Title, candidate.Title);
        var artistScore = ArtistScore(track.Artists, candidate.Artist);
        var durationScore = 0.0;

        if (track.DurationSeconds > 0 && candidate.DurationSeconds > 0)
        {
            var difference = Math.Abs(track.DurationSeconds - candidate.DurationSeconds);
            durationScore = Math.Clamp(
                1 - difference / Math.Max(15.0, track.DurationSeconds * 0.25),
                0,
                1);
        }

        return 0.6 * titleScore + 0.25 * artistScore + 0.15 * durationScore;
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

        var matched = wantedTokens.Count(candidateTokens.Contains);
        return 0.8 * matched / wantedTokens.Length;
    }

    private static double ArtistScore(IReadOnlyList<string> artists, string candidateArtist)
    {
        var candidate = GenreCatalog.Normalize(candidateArtist);
        if (candidate.Length == 0)
        {
            return 0;
        }

        foreach (var artist in artists)
        {
            var normalized = GenreCatalog.Normalize(artist);
            if (normalized.Length < 2)
            {
                continue;
            }

            if (candidate.Contains(normalized, StringComparison.Ordinal) ||
                normalized.Contains(candidate, StringComparison.Ordinal))
            {
                return 1;
            }
        }

        var artistTokens = artists
            .SelectMany(artist => GenreCatalog.Normalize(artist).Split(' ', StringSplitOptions.RemoveEmptyEntries))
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

    private static string? BuildCoverUrl(string? coverUri)
    {
        if (string.IsNullOrWhiteSpace(coverUri))
        {
            return null;
        }

        var withSize = coverUri.Trim().Replace("%%", "400x400", StringComparison.Ordinal);
        if (withSize.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            withSize.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return withSize;
        }

        return $"https://{withSize.TrimStart('/')}";
    }

    [GeneratedRegex(@"^(lk\.)?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex DirectPlaylistId();

    [GeneratedRegex(@"/users/(\d+)/playlists/(\d+)")]
    private static partial Regex UserPlaylistLink();

    [GeneratedRegex(@"/playlists/([A-Za-z0-9._-]+)")]
    private static partial Regex PlaylistLink();

    [GeneratedRegex(@"^[A-Za-z0-9._-]+$")]
    private static partial Regex SafePlaylistId();

    private sealed record ImportFailure(YandexPlaylistTrack Track, string Reason);
}
