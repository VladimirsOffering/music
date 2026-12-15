using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using MusicApp.Api.Contracts;

namespace MusicApp.Api.Tests;

public class ProfileIsolationTests
{
    private static HttpClient CreateProfileClient(ApiFactory factory, string profileKey)
    {
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Profile-Id", profileKey);
        return client;
    }

    [Fact]
    public async Task DifferentProfiles_HaveIndependentLikesAndHiddenTracks()
    {
        await using var factory = new ApiFactory();
        using var clientA = CreateProfileClient(factory, Guid.NewGuid().ToString("N"));
        using var clientB = CreateProfileClient(factory, Guid.NewGuid().ToString("N"));

        var catalog = await clientA.GetFromJsonAsync<TrackListResponse>(
            "/api/catalog?genre=electronic&sources=internetArchive,youtube&limit=10");
        Assert.NotNull(catalog);
        Assert.NotEmpty(catalog.Items);
        var target = catalog.Items[0];

        var liked = await clientA.PutAsJsonAsync(
            $"/api/tracks/{target.Id}/feedback",
            new FeedbackRequest("like"));
        Assert.Equal(HttpStatusCode.OK, liked.StatusCode);

        var likesA = await clientA.GetFromJsonAsync<TrackListResponse>("/api/library/likes");
        var likesB = await clientB.GetFromJsonAsync<TrackListResponse>("/api/library/likes");
        Assert.Contains(likesA!.Items, track => track.Id == target.Id);
        Assert.DoesNotContain(likesB!.Items, track => track.Id == target.Id);

        var disliked = await clientB.PutAsJsonAsync(
            $"/api/tracks/{target.Id}/feedback",
            new FeedbackRequest("dislike"));
        Assert.Equal(HttpStatusCode.OK, disliked.StatusCode);

        var catalogA = await clientA.GetFromJsonAsync<TrackListResponse>(
            "/api/catalog?genre=electronic&sources=internetArchive,youtube&limit=10");
        var catalogB = await clientB.GetFromJsonAsync<TrackListResponse>(
            "/api/catalog?genre=electronic&sources=internetArchive,youtube&limit=10");
        Assert.Contains(catalogA!.Items, track => track.Id == target.Id);
        Assert.DoesNotContain(catalogB!.Items, track => track.Id == target.Id);

        var hiddenB = await clientB.GetFromJsonAsync<TrackListResponse>("/api/library/hidden");
        var hiddenA = await clientA.GetFromJsonAsync<TrackListResponse>("/api/library/hidden");
        Assert.Contains(hiddenB!.Items, track => track.Id == target.Id);
        Assert.DoesNotContain(hiddenA!.Items, track => track.Id == target.Id);
    }

    [Fact]
    public async Task DifferentProfiles_HaveIndependentRadioSessions()
    {
        await using var factory = new ApiFactory();
        using var clientA = CreateProfileClient(factory, Guid.NewGuid().ToString("N"));
        using var clientB = CreateProfileClient(factory, Guid.NewGuid().ToString("N"));

        var startA = await clientA.PostAsJsonAsync(
            "/api/radio/sessions",
            new RadioStartRequest(["internetArchive", "youtube"], 0.6));
        var startB = await clientB.PostAsJsonAsync(
            "/api/radio/sessions",
            new RadioStartRequest(["internetArchive", "youtube"], 0.6));
        Assert.Equal(HttpStatusCode.OK, startA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, startB.StatusCode);

        var sessionA = await startA.Content.ReadFromJsonAsync<RadioStartResponse>();
        var sessionB = await startB.Content.ReadFromJsonAsync<RadioStartResponse>();
        Assert.NotNull(sessionA);
        Assert.NotNull(sessionB);
        Assert.NotEqual(sessionA.SessionId, sessionB.SessionId);

        var refillA = await clientA.PostAsync($"/api/radio/sessions/{sessionA.SessionId}/refill", null);
        var refillB = await clientB.PostAsync($"/api/radio/sessions/{sessionB.SessionId}/refill", null);
        Assert.Equal(HttpStatusCode.OK, refillA.StatusCode);
        Assert.Equal(HttpStatusCode.OK, refillB.StatusCode);
    }

    [Fact]
    public async Task FirstApiRequest_SetsProfileCookie_AndKeepsSameProfile()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            HandleCookies = true
        });

        var metaResponse = await client.GetAsync("/api/meta");
        Assert.Equal(HttpStatusCode.OK, metaResponse.StatusCode);
        var setCookie = metaResponse.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(value => value.Contains("volna_profile=", StringComparison.Ordinal))
            : null;
        Assert.NotNull(setCookie);
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);

        var catalog = await client.GetFromJsonAsync<TrackListResponse>(
            "/api/catalog?genre=electronic&sources=internetArchive&limit=5");
        Assert.NotNull(catalog);
        Assert.NotEmpty(catalog.Items);
        var target = catalog.Items[0];

        await client.PutAsJsonAsync(
            $"/api/tracks/{target.Id}/feedback",
            new FeedbackRequest("like"));
        var likes = await client.GetFromJsonAsync<TrackListResponse>("/api/library/likes");
        Assert.Contains(likes!.Items, track => track.Id == target.Id);
    }
}
