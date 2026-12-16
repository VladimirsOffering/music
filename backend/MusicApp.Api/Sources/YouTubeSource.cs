using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using MusicApp.Api.Catalog;
using MusicApp.Api.Configuration;
using MusicApp.Api.Domain;

namespace MusicApp.Api.Sources;

public sealed partial class YouTubeSource(
    HttpClient httpClient,
    ILogger<YouTubeSource> logger,
    EdgeYouTubeGateway edgeGateway,
    IConfiguration configuration) : IMusicSource, IVideoEmbeddabilityChecker
{
    private readonly int _minDurationSeconds = configuration.GetInt("YouTube:MinDurationSeconds", 45);
    private readonly int _maxDurationSeconds = configuration.GetInt("YouTube:MaxDurationSeconds", 1200);
    private readonly double _embeddabilityCacheHours = configuration.GetDouble("YouTube:EmbeddabilityCacheHours", 24);
    private readonly double _oEmbedTimeoutSeconds = configuration.GetDouble("YouTube:OEmbedTimeoutSeconds", 5);

    private static readonly ConcurrentDictionary<string, EmbeddabilityCacheEntry> EmbeddabilityCache = new(StringComparer.Ordinal);

    public MusicSource Source => MusicSource.YouTube;

    public async Task<SourceFetchResult> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query) || limit <= 0)
        {
            return new SourceFetchResult([]);
        }

        var videos = await ScrapeAsync(query.Trim(), cancellationToken);
        var tracks = videos.Take(limit).Select(v => ToSourceTrack(v, query, null)).ToList();
        return new SourceFetchResult(tracks);
    }

    public async Task<SourceFetchResult> GetGenreTracksAsync(string genreSlug, int limit, CancellationToken cancellationToken)
    {
        var genre = GenreCatalog.Find(genreSlug);
        if (genre is null || limit <= 0)
        {
            return new SourceFetchResult([]);
        }

        var queries = new List<string> { genre.YouTubeQuery };
        if (genre.YouTubeExtraQueries is not null)
        {
            queries.AddRange(genre.YouTubeExtraQueries);
        }

        var videos = new Dictionary<string, YouTubeVideo>(StringComparer.Ordinal);
        var videoQueries = new Dictionary<string, string>(StringComparer.Ordinal);
        var successCount = 0;
        Exception? firstError = null;

        foreach (var query in queries.Where(q => !string.IsNullOrWhiteSpace(q)).Distinct(StringComparer.Ordinal))
        {
            try
            {
                var found = await ScrapeAsync(query, cancellationToken);
                successCount++;
                foreach (var video in found)
                {
                    if (videos.TryAdd(video.VideoId, video))
                    {
                        videoQueries[video.VideoId] = query;
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                firstError ??= ex;
                logger.LogWarning(ex, "YouTube search failed for query {Query}", query);
            }
        }

        if (successCount == 0 && firstError is not null)
        {
            throw new InvalidOperationException(firstError.Message, firstError);
        }

        var tracks = videos.Values
            .OrderByDescending(video => video.Views)
            .ThenBy(video => video.VideoId, StringComparer.Ordinal)
            .Take(limit)
            .Select(video => ToSourceTrack(video, videoQueries.GetValueOrDefault(video.VideoId, genre.YouTubeQuery), genre.Slug))
            .ToList();
        return new SourceFetchResult(tracks);
    }

    public async Task<SourceTrack?> ResolveLinkAsync(string url, CancellationToken cancellationToken)
    {
        var videoId = ExtractVideoId(url);
        if (videoId is null)
        {
            return null;
        }

        string? title = null;
        string? author = null;
        string? thumbnail = null;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(_oEmbedTimeoutSeconds));
            var watchUrl = Uri.EscapeDataString($"https://www.youtube.com/watch?v={videoId}");
            using var response = await httpClient.GetAsync($"oembed?url={watchUrl}&format=json", timeoutCts.Token);
            if (response.IsSuccessStatusCode)
            {
                await using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token);
                using var document = await JsonDocument.ParseAsync(stream, cancellationToken: timeoutCts.Token);
                title = GetString(document.RootElement, "title");
                author = GetString(document.RootElement, "author_name");
                thumbnail = GetString(document.RootElement, "thumbnail_url");
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                                   ex is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException)
        {
            logger.LogWarning(ex, "YouTube oEmbed failed for {VideoId}", videoId);
        }

        var effectiveTitle = string.IsNullOrWhiteSpace(title) ? $"YouTube: {videoId}" : title.Trim();
        var effectiveAuthor = string.IsNullOrWhiteSpace(author) ? "YouTube" : author.Trim();
        var artwork = string.IsNullOrWhiteSpace(thumbnail)
            ? $"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg"
            : thumbnail;

        var genres = GenreCatalog.ResolveGenres([effectiveTitle, effectiveAuthor], null);
        var tags = GenreCatalog.BuildTags(effectiveTitle, effectiveAuthor);

        return new SourceTrack(
            MusicSource.YouTube,
            videoId,
            effectiveTitle,
            effectiveAuthor,
            "YouTube",
            artwork,
            0,
            null,
            $"https://www.youtube.com/watch?v={videoId}",
            0,
            null,
            null,
            null,
            null,
            genres,
            tags);
    }

    public async Task<bool?> IsEmbeddableAsync(string videoId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(videoId))
        {
            return false;
        }

        if (EmbeddabilityCache.TryGetValue(videoId, out var cached) &&
            DateTime.UtcNow - cached.CheckedAt < TimeSpan.FromHours(_embeddabilityCacheHours))
        {
            return cached.Embeddable;
        }

        bool? result = null;

        if (edgeGateway.IsAvailable)
        {
            try
            {
                result = await edgeGateway.CheckEmbeddableAsync(videoId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Edge embeddability check failed for {VideoId}", videoId);
            }
        }

        if (result is null)
        {
            try
            {
                var watchUrl = Uri.EscapeDataString($"https://www.youtube.com/watch?v={videoId}");
                using var response = await httpClient.GetAsync(
                    $"oembed?url={watchUrl}&format=json",
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken);
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
                {
                    result = false;
                }
                else if (response.IsSuccessStatusCode)
                {
                    var body = await response.Content.ReadAsStringAsync(cancellationToken);
                    result = body.Contains("\"title\"", StringComparison.Ordinal) &&
                             body.Contains("\"thumbnail_url\"", StringComparison.Ordinal);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Direct oEmbed check failed for {VideoId}", videoId);
            }
        }

        if (result is null)
        {
            return null;
        }

        EmbeddabilityCache[videoId] = new EmbeddabilityCacheEntry(result.Value, DateTime.UtcNow);
        return result;
    }

    private async Task<IReadOnlyList<YouTubeVideo>> ScrapeAsync(string query, CancellationToken cancellationToken)
    {
        var json = await FetchInitialDataAsync(query, cancellationToken);

        using var document = JsonDocument.Parse(json);
        var results = new List<YouTubeVideo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        CollectVideos(document.RootElement, results, seen);
        return results;
    }

    private async Task<string> FetchInitialDataAsync(string query, CancellationToken cancellationToken)
    {
        if (edgeGateway.IsAvailable)
        {
            try
            {
                return await edgeGateway.SearchInitialDataAsync(query, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Edge YouTube gateway failed for {Query}; trying direct request", query);
            }
        }

        return await FetchDirectInitialDataAsync(query, cancellationToken);
    }

    private async Task<string> FetchDirectInitialDataAsync(string query, CancellationToken cancellationToken)
    {
        var url = $"results?search_query={Uri.EscapeDataString(query)}&sp=EgIQAQ%3D%3D&hl=ru&gl=RU";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en;q=0.8");
        request.Headers.TryAddWithoutValidation("Cookie", "CONSENT=YES+cb.20240101-00-p0.en+FX+111; SOCS=CAI");

        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"YouTube returned {(int)response.StatusCode}");
        }

        var html = await response.Content.ReadAsStringAsync(cancellationToken);
        return ExtractYtInitialData(html)
               ?? throw new InvalidOperationException("YouTube search page did not contain ytInitialData.");
    }

    private static SourceTrack ToSourceTrack(YouTubeVideo video, string query, string? requiredGenre)
    {
        var genreHints = new List<string> { query, video.Title, video.Description, video.Channel, video.VideoId };
        if (GenreCatalog.ContainsCyrillic(video.Title, video.Description, video.Channel))
        {
            genreHints.Add("russian");
        }

        var genres = GenreCatalog.ResolveGenres(genreHints, requiredGenre);
        var tags = GenreCatalog.BuildTags(video.Title, video.Description, video.Channel, query, requiredGenre);

        return new SourceTrack(
            MusicSource.YouTube,
            video.VideoId,
            video.Title,
            string.IsNullOrWhiteSpace(video.Channel) ? "YouTube" : video.Channel,
            "YouTube",
            $"https://i.ytimg.com/vi/{video.VideoId}/hqdefault.jpg",
            video.DurationSeconds,
            null,
            $"https://www.youtube.com/watch?v={video.VideoId}",
            video.Views,
            null,
            null,
            null,
            null,
            genres,
            tags);
    }

    private static string? ExtractYtInitialData(string html)
    {
        var marker = html.IndexOf("ytInitialData", StringComparison.Ordinal);
        if (marker < 0)
        {
            return null;
        }

        var start = html.IndexOf('{', marker);
        if (start < 0)
        {
            return null;
        }

        var depth = 0;
        var inString = false;
        var escaped = false;

        for (var i = start; i < html.Length; i++)
        {
            var ch = html[i];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (ch == '"')
            {
                inString = true;
            }
            else if (ch == '{')
            {
                depth++;
            }
            else if (ch == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return html.Substring(start, i - start + 1);
                }
            }
        }

        return null;
    }

    private void CollectVideos(JsonElement element, List<YouTubeVideo> results, HashSet<string> seen)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            if (element.TryGetProperty("videoRenderer", out var renderer) && renderer.ValueKind == JsonValueKind.Object)
            {
                var video = ParseVideoRenderer(renderer);
                if (video is not null && seen.Add(video.VideoId))
                {
                    results.Add(video);
                }
            }

            foreach (var property in element.EnumerateObject())
            {
                CollectVideos(property.Value, results, seen);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                CollectVideos(item, results, seen);
            }
        }
    }

    private YouTubeVideo? ParseVideoRenderer(JsonElement renderer)
    {
        var videoId = GetString(renderer, "videoId");
        if (string.IsNullOrWhiteSpace(videoId))
        {
            return null;
        }

        var title = ReadText(renderer, "title");
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var duration = ParseClock(ReadText(renderer, "lengthText"));
        if (duration < _minDurationSeconds || duration > _maxDurationSeconds)
        {
            return null;
        }

        var channel = ReadFirstRun(renderer, "ownerText")
                      ?? ReadFirstRun(renderer, "longBylineText")
                      ?? "YouTube";
        var viewsText = ReadText(renderer, "viewCountText");
        if (string.IsNullOrWhiteSpace(viewsText))
        {
            viewsText = ReadText(renderer, "shortViewCountText");
        }

        var description = ReadText(renderer, "descriptionSnippet");
        if (string.IsNullOrWhiteSpace(description) &&
            renderer.TryGetProperty("detailedMetadataSnippets", out var snippets) &&
            snippets.ValueKind == JsonValueKind.Array &&
            snippets.GetArrayLength() > 0)
        {
            description = ReadText(snippets[0], "snippetText");
        }

        return new YouTubeVideo(
            videoId.Trim(),
            title.Trim(),
            channel.Trim(),
            description?.Trim() ?? string.Empty,
            duration,
            ParseViewCount(viewsText));
    }

    private static string? ReadText(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var node))
        {
            return null;
        }

        if (node.ValueKind == JsonValueKind.String)
        {
            return node.GetString();
        }

        if (node.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (node.TryGetProperty("simpleText", out var simple) && simple.ValueKind == JsonValueKind.String)
        {
            return simple.GetString();
        }

        if (node.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
        {
            return string.Concat(runs.EnumerateArray().Select(run =>
                run.ValueKind == JsonValueKind.Object &&
                run.TryGetProperty("text", out var text) &&
                text.ValueKind == JsonValueKind.String
                    ? text.GetString()
                    : string.Empty));
        }

        return null;
    }

    private static string? ReadFirstRun(JsonElement parent, string property)
    {
        if (!parent.TryGetProperty(property, out var node) ||
            node.ValueKind != JsonValueKind.Object ||
            !node.TryGetProperty("runs", out var runs) ||
            runs.ValueKind != JsonValueKind.Array ||
            runs.GetArrayLength() == 0)
        {
            return null;
        }

        var first = runs[0];
        return first.ValueKind == JsonValueKind.Object &&
               first.TryGetProperty("text", out var text) &&
               text.ValueKind == JsonValueKind.String
            ? text.GetString()
            : null;
    }

    private static string? GetString(JsonElement parent, string property)
    {
        return parent.ValueKind == JsonValueKind.Object &&
               parent.TryGetProperty(property, out var value) &&
               value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
    }

    private static int ParseClock(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        var parts = value.Trim().Split(':');
        if (parts.Length is < 2 or > 3 || parts.Any(p => !int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)))
        {
            return 0;
        }

        var numbers = parts.Select(p => int.Parse(p, CultureInfo.InvariantCulture)).ToArray();
        return parts.Length == 2
            ? numbers[0] * 60 + numbers[1]
            : numbers[0] * 3600 + numbers[1] * 60 + numbers[2];
    }

    private static double ParseViewCount(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        var lower = value.ToLowerInvariant();
        var compact = SpaceBetweenDigits().Replace(lower, string.Empty);
        var match = NumberPattern().Match(compact);
        if (!match.Success ||
            !double.TryParse(match.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return 0;
        }

        if (compact.Contains("млрд", StringComparison.Ordinal) || MultiplierSuffix().Match(compact) is { Success: true } m && m.Groups[1].Value is "b" or "bn")
        {
            return number * 1_000_000_000d;
        }

        if (compact.Contains("млн", StringComparison.Ordinal) || MultiplierSuffix().Match(compact) is { Success: true } mm && mm.Groups[1].Value is "m" or "mil")
        {
            return number * 1_000_000d;
        }

        if (compact.Contains("тыс", StringComparison.Ordinal) || MultiplierSuffix().Match(compact) is { Success: true } mk && mk.Groups[1].Value is "k")
        {
            return number * 1_000d;
        }

        return number;
    }

    private static string? ExtractVideoId(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var trimmed = input.Trim();
        var direct = DirectVideoId().Match(trimmed);
        if (direct.Success)
        {
            return direct.Groups[1].Value;
        }

        var link = VideoIdInUrl().Match(trimmed);
        return link.Success ? link.Groups[1].Value : null;
    }

    [GeneratedRegex(@"(\d+(?:[.,]\d+)?)")]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"(?<=\d)[\s\u00A0\u202F](?=\d)")]
    private static partial Regex SpaceBetweenDigits();

    [GeneratedRegex(@"(?<=\d)\s*(b|bn|m|mil|k)\b")]
    private static partial Regex MultiplierSuffix();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{6,20}$")]
    private static partial Regex DirectVideoId();

    [GeneratedRegex(@"(?:v=|youtu\.be/|shorts/|embed/|live/)([A-Za-z0-9_-]{6,20})")]
    private static partial Regex VideoIdInUrl();

    private sealed record YouTubeVideo(
        string VideoId,
        string Title,
        string Channel,
        string Description,
        int DurationSeconds,
        double Views);

    private sealed record EmbeddabilityCacheEntry(bool Embeddable, DateTime CheckedAt);
}
