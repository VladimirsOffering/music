namespace MusicApp.Api.Contracts;

public sealed record GenreDto(string Slug, string Name);

public sealed record SourceDto(string Id, string Name);

public sealed record MetaResponse(IReadOnlyList<GenreDto> Genres, IReadOnlyList<SourceDto> Sources);

public sealed record TrackDto(
    int Id,
    string Source,
    string SourceKey,
    string Title,
    string Artist,
    string? Album,
    string? ArtworkUrl,
    int DurationSeconds,
    string? StreamUrl,
    string? SourcePageUrl,
    IReadOnlyList<string> Genres,
    string? Feedback);

public sealed record TrackListResponse(IReadOnlyList<TrackDto> Items, IReadOnlyList<string> Warnings);

public sealed record FeedbackRequest(string? Value);

public sealed record RadioStartRequest(List<string>? Sources, double? NewShare = null, double? Diversity = null);

public sealed record RadioRefillRequest(double? NewShare, double? Diversity = null);

public sealed record RadioStartResponse(Guid SessionId, IReadOnlyList<TrackDto> Items, IReadOnlyList<string> Warnings);

public sealed record RadioRefillResponse(IReadOnlyList<TrackDto> Items, IReadOnlyList<string> Warnings);

public sealed record YouTubeResolveRequest(string? Url);

public sealed record YandexImportRequest(string? Url);

public sealed record YandexImportSkippedTrack(string Title, IReadOnlyList<string> Artists, string Reason);

public sealed record YandexImportResponse(
    string PlaylistTitle,
    int Total,
    int Imported,
    IReadOnlyList<YandexImportSkippedTrack> Skipped);

public sealed record OpencodeUsageResponse(
    bool Enabled,
    long Input,
    long Output,
    long Reasoning,
    long CacheRead,
    long CacheWrite,
    long Total);

public sealed record OpencodePromptResponse(string Prompt, int MaxLength);

public sealed record OpencodePromptRequest(string? Prompt);
