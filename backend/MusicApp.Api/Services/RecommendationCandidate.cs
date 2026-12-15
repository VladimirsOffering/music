using MusicApp.Api.Catalog;

namespace MusicApp.Api.Services;

public sealed record RecommendationCandidate(
    string Artist,
    string Title,
    IReadOnlyList<string> Genres,
    int DurationSeconds,
    string Origin,
    string Key,
    int? ExistingTrackId = null);

public static class RecommendationKeys
{
    public static string Create(string artist, string title)
    {
        return $"{GenreCatalog.Normalize(artist)}|{GenreCatalog.Normalize(title)}";
    }
}
