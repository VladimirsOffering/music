using System.Net;
using System.Net.Http.Json;
using MusicApp.Api.Contracts;
using MusicApp.Api.Services;

namespace MusicApp.Api.Tests;

public class ApiIntegrationTests
{
    [Fact]
    public async Task Meta_ReturnsFixedGenresAndBothSources()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var meta = await client.GetFromJsonAsync<MetaResponse>("/api/meta");

        Assert.NotNull(meta);
        Assert.Equal(15, meta.Genres.Count);
        Assert.Contains(meta.Genres, g => g.Slug == "electronic");
        Assert.Contains(meta.Genres, g => g.Slug == "russian");
        Assert.Contains(meta.Sources, s => s.Id == "internetArchive");
        Assert.Contains(meta.Sources, s => s.Id == "youtube");
    }

    [Fact]
    public async Task Feedback_HidesTrackEverywhere_AndSupportsRestore()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var catalog = await client.GetFromJsonAsync<TrackListResponse>(
            "/api/catalog?genre=electronic&sources=internetArchive,youtube&limit=12");
        Assert.NotNull(catalog);
        Assert.Equal(12, catalog.Items.Count);
        Assert.Contains(catalog.Items, t => t.Source == "internetArchive");
        Assert.Contains(catalog.Items, t => t.Source == "youtube");

        var target = catalog.Items[0];
        var disliked = await client.PutAsJsonAsync(
            $"/api/tracks/{target.Id}/feedback",
            new FeedbackRequest("dislike"));
        Assert.Equal(HttpStatusCode.OK, disliked.StatusCode);
        var dislikedTrack = await disliked.Content.ReadFromJsonAsync<TrackDto>();
        Assert.Equal("dislike", dislikedTrack?.Feedback);

        var catalogAfterDislike = await client.GetFromJsonAsync<TrackListResponse>(
            "/api/catalog?genre=electronic&sources=internetArchive,youtube&limit=12");
        Assert.DoesNotContain(catalogAfterDislike!.Items, t => t.Id == target.Id);

        var hidden = await client.GetFromJsonAsync<TrackListResponse>("/api/library/hidden");
        Assert.Contains(hidden!.Items, t => t.Id == target.Id && t.Feedback == "dislike");

        var likesWhileDisliked = await client.GetFromJsonAsync<TrackListResponse>("/api/library/likes");
        Assert.DoesNotContain(likesWhileDisliked!.Items, t => t.Id == target.Id);

        var liked = await client.PutAsJsonAsync(
            $"/api/tracks/{target.Id}/feedback",
            new FeedbackRequest("like"));
        Assert.Equal(HttpStatusCode.OK, liked.StatusCode);

        var likes = await client.GetFromJsonAsync<TrackListResponse>("/api/library/likes");
        Assert.Contains(likes!.Items, t => t.Id == target.Id && t.Feedback == "like");
        var hiddenAfterLike = await client.GetFromJsonAsync<TrackListResponse>("/api/library/hidden");
        Assert.DoesNotContain(hiddenAfterLike!.Items, t => t.Id == target.Id);
        var catalogAfterLike = await client.GetFromJsonAsync<TrackListResponse>(
            "/api/catalog?genre=electronic&sources=internetArchive,youtube&limit=12");
        Assert.Contains(catalogAfterLike!.Items, t => t.Id == target.Id);

        var cleared = await client.PutAsJsonAsync(
            $"/api/tracks/{target.Id}/feedback",
            new FeedbackRequest("none"));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        var likesAfterClear = await client.GetFromJsonAsync<TrackListResponse>("/api/library/likes");
        Assert.Empty(likesAfterClear!.Items);
    }

    [Fact]
    public async Task Feedback_RejectsInvalidValue()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var catalog = await client.GetFromJsonAsync<TrackListResponse>(
            "/api/catalog?genre=electronic&sources=internetArchive&limit=3");
        var response = await client.PutAsJsonAsync(
            $"/api/tracks/{catalog!.Items[0].Id}/feedback",
            new FeedbackRequest("superlike"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Radio_StartAndRefill_AreDistinct_AndRespectDislikes()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var startResponse = await client.PostAsJsonAsync(
            "/api/radio/sessions",
            new RadioStartRequest(["internetArchive", "youtube"]));
        Assert.Equal(HttpStatusCode.OK, startResponse.StatusCode);
        var session = await startResponse.Content.ReadFromJsonAsync<RadioStartResponse>();
        Assert.NotNull(session);
        Assert.Equal(RadioService.DefaultBatchSize, session.Items.Count);
        Assert.Equal(RadioService.DefaultBatchSize, session.Items.Select(t => t.Id).Distinct().Count());
        Assert.Contains(session.Items, t => t.Source == "internetArchive");
        Assert.Contains(session.Items, t => t.Source == "youtube");
        Assert.Empty(session.Warnings);

        var generated = session.Items.Select(t => t.Id).ToHashSet();

        var refillResponse = await client.PostAsync($"/api/radio/sessions/{session.SessionId}/refill", null);
        Assert.Equal(HttpStatusCode.OK, refillResponse.StatusCode);
        var refill = await refillResponse.Content.ReadFromJsonAsync<RadioRefillResponse>();
        Assert.Equal(RadioService.DefaultBatchSize, refill!.Items.Count);
        Assert.DoesNotContain(refill.Items, t => generated.Contains(t.Id));
        generated.UnionWith(refill.Items.Select(t => t.Id));

        var disliked = session.Items[0];
        await client.PutAsJsonAsync($"/api/tracks/{disliked.Id}/feedback", new FeedbackRequest("dislike"));

        var nextRefillResponse = await client.PostAsync($"/api/radio/sessions/{session.SessionId}/refill", null);
        var nextRefill = await nextRefillResponse.Content.ReadFromJsonAsync<RadioRefillResponse>();
        Assert.NotNull(nextRefill);
        Assert.Equal(RadioService.DefaultBatchSize, nextRefill.Items.Count);
        Assert.DoesNotContain(nextRefill.Items, t => t.Id == disliked.Id);
        Assert.DoesNotContain(nextRefill.Items, t => generated.Contains(t.Id));

        var newStartResponse = await client.PostAsJsonAsync(
            "/api/radio/sessions",
            new RadioStartRequest(["internetArchive", "youtube"]));
        var newSession = await newStartResponse.Content.ReadFromJsonAsync<RadioStartResponse>();
        Assert.NotNull(newSession);
        Assert.DoesNotContain(newSession.Items, t => t.Id == disliked.Id);

        var oldSessionRefill = await client.PostAsync($"/api/radio/sessions/{session.SessionId}/refill", null);
        Assert.Equal(HttpStatusCode.NotFound, oldSessionRefill.StatusCode);

        var likedTrack = newSession.Items[0];
        await client.PutAsJsonAsync($"/api/tracks/{likedTrack.Id}/feedback", new FeedbackRequest("like"));
        var likes = await client.GetFromJsonAsync<TrackListResponse>("/api/library/likes");
        Assert.Contains(likes!.Items, t => t.Id == likedTrack.Id);
    }

    [Fact]
    public async Task Radio_UnknownSession_ReturnsNotFound()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsync($"/api/radio/sessions/{Guid.NewGuid()}/refill", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Search_AggregatesSources_AndWarnsWhenOneSourceFails()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var all = await client.GetFromJsonAsync<TrackListResponse>(
            "/api/search?q=test&sources=internetArchive,youtube");
        Assert.NotNull(all);
        Assert.Equal(8, all.Items.Count);
        Assert.Contains(all.Items, t => t.Source == "internetArchive");
        Assert.Contains(all.Items, t => t.Source == "youtube");
        Assert.Empty(all.Warnings);

        factory.YouTube.FailSearch = true;
        var partial = await client.GetFromJsonAsync<TrackListResponse>(
            "/api/search?q=test&sources=internetArchive,youtube");
        Assert.NotNull(partial);
        Assert.Equal(4, partial.Items.Count);
        Assert.All(partial.Items, t => Assert.Equal("internetArchive", t.Source));
        Assert.Contains(partial.Warnings, w => w.Contains("YouTube", StringComparison.Ordinal));
    }

    [Fact]
    public async Task YouTubeResolve_AddsTrackFromLink()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/api/youtube/resolve",
            new YouTubeResolveRequest("https://youtu.be/dQw4w9WgXcQ"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var track = await response.Content.ReadFromJsonAsync<TrackDto>();
        Assert.NotNull(track);
        Assert.Equal("youtube", track.Source);
        Assert.Equal("Resolved video", track.Title);
    }
}
