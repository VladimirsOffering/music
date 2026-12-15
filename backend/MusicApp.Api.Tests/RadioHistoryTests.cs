using System.Net;
using MusicApp.Api.Contracts;
using System.Net.Http.Json;

namespace MusicApp.Api.Tests;

public class RadioHistoryTests
{
    [Fact]
    public async Task ResetHistory_ReturnsNoContentForCurrentProfile()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Profile-Id", Guid.NewGuid().ToString("N"));

        var reset = await client.PostAsync("/api/radio/reset-history", null);
        Assert.Equal(HttpStatusCode.NoContent, reset.StatusCode);

        var start = await client.PostAsJsonAsync(
            "/api/radio/sessions",
            new RadioStartRequest(["internetArchive", "youtube"]));
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
    }
}
