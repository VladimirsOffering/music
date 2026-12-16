using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MusicApp.Api.Catalog;
using MusicApp.Api.Configuration;
using MusicApp.Api.Domain;

namespace MusicApp.Api.Sources;

public sealed partial class InternetArchiveSource(
    HttpClient httpClient,
    ILogger<InternetArchiveSource> logger,
    IConfiguration configuration) : IMusicSource
{
    private readonly int _minDurationSeconds = configuration.GetInt("InternetArchive:MinDurationSeconds", 45);
    private readonly int _maxDurationSeconds = configuration.GetInt("InternetArchive:MaxDurationSeconds", 1200);
    private readonly int _maxTracksPerItem = configuration.GetInt("InternetArchive:MaxTracksPerItem", 8);
    private readonly int _searchItemsRows = configuration.GetInt("InternetArchive:SearchItemsRows", 8);
    private readonly int _genreSearchItemsRows = configuration.GetInt("InternetArchive:GenreSearchItemsRows", 4);
    private readonly string[] _excludedWords = configuration.GetStringArray(
        "InternetArchive:ExcludedWords",
        ["podcast", "audiobook", "audio book", "old time radio", "radio program", "radio show", "speech", "lecture"]);

    public MusicSource Source => MusicSource.InternetArchive;

    public async Task<SourceFetchResult> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query) || limit <= 0)
        {
            return new SourceFetchResult([]);
        }

        var cleaned = CleanQuery(query);
        if (cleaned.Length == 0)
        {
            return new SourceFetchResult([]);
        }

        var iaQuery = $"collection:(netlabels OR audio_music) AND mediatype:(audio) AND (title:({cleaned}) OR subject:({cleaned}) OR description:({cleaned}))";
        var items = await SearchItemsAsync(iaQuery, _searchItemsRows, cancellationToken);
        var tracks = await FetchTracksAsync(items, limit, null, cancellationToken);
        return new SourceFetchResult(tracks);
    }

    public async Task<SourceFetchResult> GetGenreTracksAsync(string genreSlug, int limit, CancellationToken cancellationToken)
    {
        var genre = GenreCatalog.Find(genreSlug);
        if (genre is null || limit <= 0)
        {
            return new SourceFetchResult([]);
        }

        var terms = genre.IaTerms.Take(3).Select(CleanQuery).Where(t => t.Length > 0).Distinct().ToList();
        if (terms.Count == 0)
        {
            return new SourceFetchResult([]);
        }

        var phraseList = string.Join(" OR ", terms.Select(t => $"\"{t}\""));
        var iaQuery = $"collection:(netlabels OR audio_music) AND mediatype:(audio) AND (subject:({phraseList}) OR title:({phraseList}))";
        var items = await SearchItemsAsync(iaQuery, _genreSearchItemsRows, cancellationToken);
        if (items.Count == 0)
        {
            return new SourceFetchResult([]);
        }

        var tracks = await FetchTracksAsync(items, limit, genre.Slug, cancellationToken);
        return new SourceFetchResult(tracks);
    }

    public Task<SourceTrack?> ResolveLinkAsync(string url, CancellationToken cancellationToken)
    {
        return Task.FromResult<SourceTrack?>(null);
    }

    private async Task<IReadOnlyList<ItemRef>> SearchItemsAsync(string query, int rows, CancellationToken cancellationToken)
    {
        var url = $"advancedsearch.php?q={Uri.EscapeDataString(query)}&fl[]=identifier&fl[]=downloads&rows={rows}&page=1&output=json&sort[]=downloads+desc";
        using var document = await GetJsonAsync(url, cancellationToken);
        if (!document.RootElement.TryGetProperty("response", out var response) ||
            !response.TryGetProperty("docs", out var docs) ||
            docs.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var result = new List<ItemRef>();
        foreach (var doc in docs.EnumerateArray())
        {
            var identifier = GetString(doc, "identifier");
            if (!string.IsNullOrWhiteSpace(identifier))
            {
                result.Add(new ItemRef(identifier, GetDouble(doc, "downloads")));
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<SourceTrack>> FetchTracksAsync(
        IReadOnlyList<ItemRef> items,
        int limit,
        string? requiredGenre,
        CancellationToken cancellationToken)
    {
        var tasks = items.Select(item => FetchItemAsync(item, limit, requiredGenre, cancellationToken)).ToArray();
        var results = await Task.WhenAll(tasks);

        var tracks = new List<SourceTrack>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var result in results)
        {
            if (result.Error is not null)
            {
                logger.LogWarning(result.Error, "Internet Archive metadata failed for item {Identifier}", result.Identifier);
            }

            foreach (var track in result.Tracks)
            {
                if (tracks.Count >= limit)
                {
                    return tracks;
                }

                if (seenKeys.Add(track.SourceKey))
                {
                    tracks.Add(track);
                }
            }
        }

        return tracks;
    }

    private async Task<ItemFetchResult> FetchItemAsync(
        ItemRef item,
        int limit,
        string? requiredGenre,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = await GetJsonAsync($"metadata/{Uri.EscapeDataString(item.Identifier)}", cancellationToken);
            var tracks = new List<SourceTrack>();
            ExtractItemTracks(document.RootElement, item, limit, requiredGenre, tracks, new HashSet<string>(StringComparer.Ordinal));
            return new ItemFetchResult(item.Identifier, tracks, null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                                   ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            return new ItemFetchResult(item.Identifier, [], ex);
        }
    }

    private void ExtractItemTracks(
        JsonElement root,
        ItemRef item,
        int limit,
        string? requiredGenre,
        List<SourceTrack> tracks,
        HashSet<string> seenKeys)
    {
        if (!root.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!root.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var itemCollections = ReadValues(metadata, "collection").Concat(ReadValues(metadata, "subject")).ToList();
        if (itemCollections.Any(IsExcluded))
        {
            return;
        }

        var itemTitle = GetString(metadata, "title") ?? item.Identifier;
        var itemCreators = ReadValues(metadata, "creator").ToList();
        var itemSubjects = ReadValues(metadata, "subject").Concat(ReadValues(metadata, "genre")).ToList();
        var licenseUrl = GetString(metadata, "licenseurl");
        var artworkUrl = $"https://archive.org/services/img/{Uri.EscapeDataString(item.Identifier)}";
        var pageUrl = $"https://archive.org/details/{Uri.EscapeDataString(item.Identifier)}";

        var candidates = new List<JsonElement>();
        foreach (var file in files.EnumerateArray())
        {
            if (file.ValueKind == JsonValueKind.Object && IsAudioFile(file))
            {
                candidates.Add(file);
            }
        }

        if (candidates.Count == 0)
        {
            return;
        }

        var vbrMp3 = candidates.Where(f => FormatOf(f).Contains("vbr mp3", StringComparison.Ordinal)).ToList();
        var mp3 = candidates.Where(f => FormatOf(f).Contains("mp3", StringComparison.Ordinal) || NameOf(f).EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)).ToList();
        var selected = vbrMp3.Count > 0
            ? vbrMp3
            : mp3.Count > 0
                ? mp3
                : candidates.Where(f => NameOf(f).EndsWith(".ogg", StringComparison.OrdinalIgnoreCase) || NameOf(f).EndsWith(".flac", StringComparison.OrdinalIgnoreCase)).ToList();

        if (selected.Count == 0)
        {
            selected = candidates;
        }

        var itemAdded = 0;
        foreach (var file in selected.OrderBy(NameOf, StringComparer.OrdinalIgnoreCase))
        {
            if (tracks.Count >= limit || itemAdded >= _maxTracksPerItem)
            {
                break;
            }

            var name = NameOf(file);
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            var duration = ParseDuration(GetString(file, "length"));
            if (duration < _minDurationSeconds || duration > _maxDurationSeconds)
            {
                continue;
            }

            var sourceKey = $"{item.Identifier}/{name}";
            if (!seenKeys.Add(sourceKey))
            {
                continue;
            }

            var fileTitle = GetString(file, "title");
            var title = !string.IsNullOrWhiteSpace(fileTitle)
                ? fileTitle.Trim()
                : Path.GetFileNameWithoutExtension(name);

            var artist = FirstNonEmpty(
                GetString(file, "artist"),
                GetString(file, "creator"),
                itemCreators.FirstOrDefault(),
                "Unknown artist");

            var album = FirstNonEmpty(GetString(file, "album"), itemTitle);
            var rawGenre = GetString(file, "genre");
            var genreHints = new List<string>();
            if (!string.IsNullOrWhiteSpace(rawGenre))
            {
                genreHints.Add(rawGenre);
            }

            genreHints.AddRange(itemSubjects);
            genreHints.Add(title);
            genreHints.Add(itemTitle);
            if (GenreCatalog.ContainsCyrillic(rawGenre, title, artist, itemTitle, string.Join(' ', itemSubjects)))
            {
                genreHints.Add("russian");
            }

            var genres = GenreCatalog.ResolveGenres(genreHints, requiredGenre);
            var tags = GenreCatalog.BuildTags(
                rawGenre,
                string.Join(' ', itemSubjects),
                title,
                artist,
                album);

            tracks.Add(new SourceTrack(
                MusicSource.InternetArchive,
                sourceKey,
                title,
                artist,
                album,
                artworkUrl,
                duration,
                BuildDownloadUrl(item.Identifier, name),
                pageUrl,
                item.Downloads,
                ParseNullableDouble(GetString(file, "bpm")),
                GetString(file, "key"),
                licenseUrl,
                rawGenre,
                genres,
                tags));
            itemAdded++;
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string relativeUrl, CancellationToken cancellationToken)
    {
        using var response = await httpClient.GetAsync(relativeUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Internet Archive returned {(int)response.StatusCode} for {relativeUrl}");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
    }

    private static bool IsAudioFile(JsonElement file)
    {
        var name = NameOf(file);
        var format = FormatOf(file);
        return name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".flac", StringComparison.OrdinalIgnoreCase)
               || format.Contains("mp3", StringComparison.Ordinal)
               || format.Contains("ogg vorbis", StringComparison.Ordinal)
               || format.Contains("flac", StringComparison.Ordinal);
    }

    private bool IsExcluded(string value)
    {
        var normalized = value.ToLowerInvariant();
        return _excludedWords.Any(word => normalized.Contains(word, StringComparison.Ordinal));
    }

    private static string FormatOf(JsonElement file)
    {
        return (GetString(file, "format") ?? string.Empty).ToLowerInvariant();
    }

    private static string NameOf(JsonElement file)
    {
        return GetString(file, "name") ?? string.Empty;
    }

    private static string BuildDownloadUrl(string identifier, string fileName)
    {
        var escapedPath = string.Join('/', fileName.Split('/').Select(Uri.EscapeDataString));
        return $"https://archive.org/download/{Uri.EscapeDataString(identifier)}/{escapedPath}";
    }

    private static int ParseDuration(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        var trimmed = value.Trim();
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return (int)Math.Round(seconds);
        }

        var parts = trimmed.Split(':');
        if (parts.Length is 2 or 3 && parts.All(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
        {
            var numbers = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
            return parts.Length == 2
                ? numbers[0] * 60 + numbers[1]
                : numbers[0] * 3600 + numbers[1] * 60 + numbers[2];
        }

        return 0;
    }

    private static double? ParseNullableDouble(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static string CleanQuery(string query)
    {
        var cleaned = NonQueryCharacters().Replace(query, " ");
        return Whitespace().Replace(cleaned, " ").Trim();
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
    }

    private static string? GetString(JsonElement parent, string property)
    {
        return ReadValues(parent, property).FirstOrDefault();
    }

    private static double GetDouble(JsonElement parent, string property)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(property, out var value))
        {
            return 0;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String &&
            double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }

        return 0;
    }

    private static IEnumerable<string> ReadValues(JsonElement parent, string property)
    {
        if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty(property, out var value))
        {
            yield break;
        }

        if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString();
            if (!string.IsNullOrWhiteSpace(text))
            {
                yield return text.Trim();
            }

            yield break;
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var text = item.GetString();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    yield return text.Trim();
                }
            }
            else if (item.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "name", "text", "title" })
                {
                    if (item.TryGetProperty(name, out var nested) && nested.ValueKind == JsonValueKind.String)
                    {
                        var text = nested.GetString();
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            yield return text.Trim();
                        }

                        break;
                    }
                }
            }
        }
    }

    [GeneratedRegex(@"[^\p{L}\p{N}\s]")]
    private static partial Regex NonQueryCharacters();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    private sealed record ItemRef(string Identifier, double Downloads);

    private sealed record ItemFetchResult(string Identifier, IReadOnlyList<SourceTrack> Tracks, Exception? Error);
}
