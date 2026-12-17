using System.Text.Json;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Catalog;
using MusicApp.Api.Configuration;
using MusicApp.Api.Contracts;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Services;

namespace MusicApp.Api.Endpoints;

public static class ApiEndpoints
{
    public const int LocalUserId = 1;

    public static IEndpointRouteBuilder MapMusicApi(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/health", () => Results.Ok(new { status = "ok" }));

        api.MapGet("/opencode/usage", (
            OpencodeRecommendationProvider opencode,
            OpencodeUsageTracker usageTracker,
            IConfiguration configuration,
            ICurrentUser currentUser) =>
        {
            var configured = configuration["Recommendation:OpencodeEnabled"];
            var enabled = opencode.IsAvailable &&
                          !string.Equals(configured, "false", StringComparison.OrdinalIgnoreCase) &&
                          !string.Equals(configured, "0", StringComparison.Ordinal);
            var usage = usageTracker.Get(currentUser.UserId);
            return Results.Ok(new OpencodeUsageResponse(
                enabled,
                usage.Input,
                usage.Output,
                usage.Reasoning,
                usage.CacheRead,
                usage.CacheWrite,
                usage.Total));
        });

        api.MapGet("/opencode/prompt", async (
            AppDbContext db,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            var user = await db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == currentUser.UserId, cancellationToken);
            return user is null
                ? Results.NotFound(new { error = "Профиль не найден." })
                : Results.Ok(new OpencodePromptResponse(
                    user.OpencodePrompt ?? string.Empty,
                    OpencodeRecommendationProvider.MaxExtraPromptLength));
        });

        api.MapPut("/opencode/prompt", async (
            OpencodePromptRequest? request,
            AppDbContext db,
            RecommendationFeedService feed,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            var prompt = NormalizeOpencodePrompt(request?.Prompt);
            if (prompt.Length > OpencodeRecommendationProvider.MaxExtraPromptLength)
            {
                return Results.BadRequest(new
                {
                    error = $"Текст не должен превышать {OpencodeRecommendationProvider.MaxExtraPromptLength} символов."
                });
            }

            var user = await db.Users
                .FirstOrDefaultAsync(item => item.Id == currentUser.UserId, cancellationToken);
            if (user is null)
            {
                return Results.NotFound(new { error = "Профиль не найден." });
            }

            var normalizedPrompt = prompt.Length == 0 ? null : prompt;
            var changed = !string.Equals(user.OpencodePrompt, normalizedPrompt, StringComparison.Ordinal);
            user.OpencodePrompt = normalizedPrompt;
            await db.SaveChangesAsync(cancellationToken);
            if (changed)
            {
                await feed.ResetForPromptAsync(currentUser.UserId, cancellationToken);
            }

            return Results.Ok(new OpencodePromptResponse(
                user.OpencodePrompt ?? string.Empty,
                OpencodeRecommendationProvider.MaxExtraPromptLength));
        });

        api.MapGet("/meta", () => Results.Ok(new MetaResponse(
            GenreCatalog.All.Select(g => new GenreDto(g.Slug, g.Name)).ToList(),
            [
                new SourceDto(MusicSources.ToId(MusicSource.InternetArchive), MusicSources.ToName(MusicSource.InternetArchive)),
                new SourceDto(MusicSources.ToId(MusicSource.YouTube), MusicSources.ToName(MusicSource.YouTube))
            ])));

        api.MapGet("/catalog", async (
            string? genre,
            string? sources,
            int? limit,
            int? offset,
            CatalogService catalog,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            var slug = (genre ?? string.Empty).Trim().ToLowerInvariant();
            if (GenreCatalog.Find(slug) is null)
            {
                return Results.BadRequest(new { error = "Укажите корректный жанр." });
            }

            var response = await catalog.GetCatalogAsync(
                slug,
                MusicSources.ParseList(sources),
                limit ?? catalog.DefaultLimit,
                offset ?? 0,
                currentUser.UserId,
                cancellationToken);
            return Results.Ok(response);
        });

        api.MapGet("/search", async (
            string? q,
            string? sources,
            CatalogService catalog,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(q))
            {
                return Results.Ok(new TrackListResponse([], []));
            }

            var response = await catalog.SearchAsync(
                q,
                MusicSources.ParseList(sources),
                currentUser.UserId,
                cancellationToken);
            return Results.Ok(response);
        });

        api.MapPut("/tracks/{id:int}/feedback", async (
            int id,
            FeedbackRequest request,
            FeedbackService feedback,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var track = await feedback.SetFeedbackAsync(id, request.Value, currentUser.UserId, cancellationToken);
                return track is null
                    ? Results.NotFound(new { error = "Трек не найден." })
                    : Results.Ok(track);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapGet("/library/likes", async (
            FeedbackService feedback,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            var items = await feedback.GetLibraryAsync(false, currentUser.UserId, cancellationToken);
            return Results.Ok(new TrackListResponse(items, []));
        });

        api.MapGet("/library/hidden", async (
            FeedbackService feedback,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            var items = await feedback.GetLibraryAsync(true, currentUser.UserId, cancellationToken);
            return Results.Ok(new TrackListResponse(items, []));
        });

        api.MapPost("/radio/reset-history", async (
            RecommendationFeedService feed,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            await feed.ResetHistoryAsync(currentUser.UserId, cancellationToken);
            return Results.NoContent();
        });

        api.MapPost("/radio/sessions", async (
            RadioStartRequest? request,
            RadioService radio,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            var sources = MusicSources.ParseList(request?.Sources);
            var response = await radio.StartAsync(
                sources,
                request?.NewShare,
                currentUser.UserId,
                cancellationToken,
                request?.Diversity);
            return Results.Ok(response);
        });

        api.MapPost("/radio/sessions/{id:guid}/refill", async (
            Guid id,
            HttpRequest httpRequest,
            RadioService radio,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            double? newShare = null;
            double? diversity = null;
            using (var reader = new StreamReader(httpRequest.Body))
            {
                var body = await reader.ReadToEndAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(body))
                {
                    try
                    {
                        var payload = JsonSerializer.Deserialize<RadioRefillRequest>(body);
                        newShare = payload?.NewShare;
                        diversity = payload?.Diversity;
                    }
                    catch (JsonException)
                    {
                    }
                }
            }

            var response = await radio.RefillAsync(id, newShare, currentUser.UserId, cancellationToken, diversity);
            return response is null
                ? Results.NotFound(new { error = "Радио-сессия не найдена. Запустите радио заново." })
                : Results.Ok(response);
        });

        api.MapGet("/tracks/{id:int}/stream", async (
            int id,
            HttpContext context,
            AppDbContext db,
            IHttpClientFactory httpClientFactory,
            CancellationToken cancellationToken) =>
        {
            var track = await db.Tracks
                .AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == id, cancellationToken);
            if (track is null ||
                track.Source != MusicSource.InternetArchive ||
                string.IsNullOrWhiteSpace(track.StreamUrl))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            using var upstreamRequest = new HttpRequestMessage(HttpMethod.Get, track.StreamUrl);
            if (context.Request.Headers.TryGetValue("Range", out var range))
            {
                upstreamRequest.Headers.TryAddWithoutValidation("Range", range.ToString());
            }

            var client = httpClientFactory.CreateClient("AudioProxy");
            using var upstream = await client.SendAsync(
                upstreamRequest,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            context.Response.StatusCode = (int)upstream.StatusCode;
            if (upstream.Content.Headers.ContentType is not null)
            {
                context.Response.ContentType = upstream.Content.Headers.ContentType.ToString();
            }
            if (upstream.Content.Headers.ContentLength is long contentLength)
            {
                context.Response.ContentLength = contentLength;
            }
            if (upstream.Content.Headers.TryGetValues("Content-Range", out var contentRange))
            {
                context.Response.Headers["Content-Range"] = contentRange.ToString();
            }
            if (upstream.Headers.TryGetValues("Accept-Ranges", out var acceptRanges))
            {
                context.Response.Headers["Accept-Ranges"] = acceptRanges.ToString();
            }
            else
            {
                context.Response.Headers["Accept-Ranges"] = "bytes";
            }
            if (upstream.Headers.TryGetValues("ETag", out var etag))
            {
                context.Response.Headers["ETag"] = etag.ToString();
            }
            if (upstream.Content.Headers.LastModified is DateTimeOffset lastModified)
            {
                context.Response.Headers["Last-Modified"] = lastModified.ToString("R");
            }

            if (!upstream.IsSuccessStatusCode || HttpMethods.IsHead(context.Request.Method))
            {
                return;
            }

            context.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
            await upstream.Content.CopyToAsync(context.Response.Body, cancellationToken);
        });

        api.MapPost("/tracks/{id:int}/unplayable", async (
            int id,
            AppDbContext db,
            IConfiguration configuration,
            CancellationToken cancellationToken) =>
        {
            var track = await db.Tracks.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
            if (track is null)
            {
                return Results.NotFound(new { error = "Трек не найден." });
            }

            track.UnavailableUntil = DateTime.UtcNow.AddHours(
                configuration.GetDouble("Catalog:UnavailableHours", 24));
            await db.SaveChangesAsync(cancellationToken);
            return Results.NoContent();
        });

        api.MapPost("/youtube/resolve", async (
            YouTubeResolveRequest request,
            CatalogService catalog,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var track = await catalog.ResolveYouTubeLinkAsync(
                    request.Url ?? string.Empty,
                    currentUser.UserId,
                    cancellationToken);
                return Results.Ok(track);
            }
            catch (ArgumentException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/import/yandex", async (
            YandexImportRequest request,
            YandexImportService importer,
            ICurrentUser currentUser,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var response = await importer.ImportAsync(request.Url, currentUser.UserId, cancellationToken);
                return Results.Ok(response);
            }
            catch (ImportException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: ex.StatusCode);
            }
        });

        return app;
    }

    private static string NormalizeOpencodePrompt(string? prompt)
    {
        return (prompt ?? string.Empty)
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Trim();
    }
}
