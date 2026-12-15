using System.Net;
using System.Text.Json;
using MusicApp.Api.Services;

namespace MusicApp.Api.Sources;

public sealed record YandexPlaylistTrack(
    string Id,
    string Title,
    IReadOnlyList<string> Artists,
    string? Album,
    string? Genre,
    int? Year,
    int DurationSeconds,
    string? CoverUri);

public sealed record YandexPlaylist(
    string Title,
    string? Owner,
    IReadOnlyList<YandexPlaylistTrack> Tracks);

public sealed class YandexMusicClient(HttpClient httpClient)
{
    public async Task<YandexPlaylist> GetPlaylistAsync(string playlistPath, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(
            $"{playlistPath}?richTracks=true",
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new ImportException("Плейлист Яндекс Музыки не найден или не является публичным.", 400);
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new ImportException($"Яндекс Музыка вернула ошибку {(int)response.StatusCode}. Попробуйте позже.", 502);
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!document.RootElement.TryGetProperty("result", out var result) ||
            result.ValueKind != JsonValueKind.Object)
        {
            throw new ImportException("Яндекс Музыка вернула неожиданный ответ.", 502);
        }

        var title = GetString(result, "title") ?? "Плейлист Яндекс Музыки";
        var owner = result.TryGetProperty("owner", out var ownerElement) &&
                    ownerElement.ValueKind == JsonValueKind.Object
            ? GetString(ownerElement, "name")
            : null;

        var tracks = new List<YandexPlaylistTrack>();
        if (result.TryGetProperty("tracks", out var tracksElement) &&
            tracksElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in tracksElement.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object ||
                    !entry.TryGetProperty("track", out var trackElement) ||
                    trackElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var parsed = ParseTrack(trackElement);
                if (parsed is not null)
                {
                    tracks.Add(parsed);
                }
            }
        }

        return new YandexPlaylist(title, owner, tracks);
    }

    private static YandexPlaylistTrack? ParseTrack(JsonElement track)
    {
        var id = GetString(track, "id");
        var title = GetString(track, "title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var artists = new List<string>();
        if (track.TryGetProperty("artists", out var artistsElement) &&
            artistsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var artist in artistsElement.EnumerateArray())
            {
                if (artist.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var name = GetString(artist, "name");
                if (!string.IsNullOrWhiteSpace(name))
                {
                    artists.Add(name.Trim());
                }
            }
        }

        string? album = null;
        string? genre = null;
        int? year = null;
        if (track.TryGetProperty("albums", out var albums) &&
            albums.ValueKind == JsonValueKind.Array &&
            albums.GetArrayLength() > 0 &&
            albums[0].ValueKind == JsonValueKind.Object)
        {
            var firstAlbum = albums[0];
            album = GetString(firstAlbum, "title");
            genre = GetString(firstAlbum, "genre");
            year = GetInt(firstAlbum, "year");
        }

        var durationMs = GetInt(track, "durationMs") ?? 0;
        var durationSeconds = (int)Math.Round(Math.Max(0, durationMs) / 1000.0);

        return new YandexPlaylistTrack(
            id,
            title.Trim(),
            artists.Count > 0 ? artists : ["Неизвестный исполнитель"],
            album,
            genre,
            year,
            durationSeconds,
            GetString(track, "coverUri"));
    }

    private static string? GetString(JsonElement parent, string property)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };
    }

    private static int? GetInt(JsonElement parent, string property)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(property, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed))
        {
            return parsed;
        }

        return null;
    }
}
