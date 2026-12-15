using MusicApp.Api.Domain;

namespace MusicApp.Api.Sources;

public sealed record SourceTrack(
    MusicSource Source,
    string SourceKey,
    string Title,
    string Artist,
    string? Album,
    string? ArtworkUrl,
    int DurationSeconds,
    string? StreamUrl,
    string? SourcePageUrl,
    double Popularity,
    double? Bpm,
    string? MusicalKey,
    string? LicenseUrl,
    string? RawGenre,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Tags);

public sealed record SourceFetchResult(IReadOnlyList<SourceTrack> Tracks, IReadOnlyList<string>? Warnings = null);

public interface IMusicSource
{
    MusicSource Source { get; }

    Task<SourceFetchResult> SearchAsync(string query, int limit, CancellationToken cancellationToken);

    Task<SourceFetchResult> GetGenreTracksAsync(string genreSlug, int limit, CancellationToken cancellationToken);

    Task<SourceTrack?> ResolveLinkAsync(string url, CancellationToken cancellationToken);
}

public interface IVideoEmbeddabilityChecker
{
    Task<bool?> IsEmbeddableAsync(string videoId, CancellationToken cancellationToken);
}
