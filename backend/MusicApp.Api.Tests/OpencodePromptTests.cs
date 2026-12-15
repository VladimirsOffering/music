using System.Net;
using System.Net.Http.Json;
using MusicApp.Api.Contracts;
using MusicApp.Api.Services;

namespace MusicApp.Api.Tests;

public class OpencodePromptTests
{
    [Fact]
    public void BuildQueryPrompt_PlacesExtraInstructionsBeforeFixedJsonContract()
    {
        var prompt = OpencodeRecommendationProvider.BuildQueryPrompt(
            "Любимые жанры: rock",
            ["old query"],
            10,
            "Больше русского рока 2000-х");

        Assert.Contains("Придумай 10", prompt);
        Assert.Contains("Любимые жанры: rock", prompt);
        Assert.Contains("old query", prompt);
        Assert.Contains("Больше русского рока 2000-х", prompt);
        var extraIndex = prompt.IndexOf("Дополнительные пожелания пользователя", StringComparison.Ordinal);
        var contractIndex = prompt.IndexOf("Ответь строго одним JSON-массивом", StringComparison.Ordinal);
        Assert.True(extraIndex >= 0);
        Assert.True(contractIndex > extraIndex);
    }

    [Fact]
    public void BuildQueryPrompt_WithoutExtraInstructions_OmitsExtraBlock()
    {
        var prompt = OpencodeRecommendationProvider.BuildQueryPrompt(
            "Вкус",
            [],
            5,
            "   ");

        Assert.DoesNotContain("Дополнительные пожелания пользователя", prompt);
        Assert.Contains("Придумай 5", prompt);
        Assert.Contains("Ответь строго одним JSON-массивом", prompt);
        Assert.DoesNotContain("{{count}}", prompt);
        Assert.DoesNotContain("{{taste}}", prompt);
        Assert.DoesNotContain("{{excluded}}", prompt);
    }

    [Fact]
    public async Task PromptEndpoints_SaveAndReturnPerProfile()
    {
        await using var factory = new ApiFactory();
        using var clientA = factory.CreateClient();
        clientA.DefaultRequestHeaders.Add("X-Profile-Id", Guid.NewGuid().ToString("N"));
        using var clientB = factory.CreateClient();
        clientB.DefaultRequestHeaders.Add("X-Profile-Id", Guid.NewGuid().ToString("N"));

        var initial = await clientA.GetFromJsonAsync<OpencodePromptResponse>("/api/opencode/prompt");
        Assert.NotNull(initial);
        Assert.Equal(string.Empty, initial.Prompt);
        Assert.Equal(OpencodeRecommendationProvider.MaxExtraPromptLength, initial.MaxLength);

        var saveResponse = await clientA.PutAsJsonAsync(
            "/api/opencode/prompt",
            new OpencodePromptRequest("  Больше джаза\r\nи соула  "));
        Assert.Equal(HttpStatusCode.OK, saveResponse.StatusCode);
        var saved = await saveResponse.Content.ReadFromJsonAsync<OpencodePromptResponse>();
        Assert.NotNull(saved);
        Assert.Equal("Больше джаза\nи соула", saved.Prompt);

        var loadedA = await clientA.GetFromJsonAsync<OpencodePromptResponse>("/api/opencode/prompt");
        Assert.Equal("Больше джаза\nи соула", loadedA!.Prompt);
        var loadedB = await clientB.GetFromJsonAsync<OpencodePromptResponse>("/api/opencode/prompt");
        Assert.Equal(string.Empty, loadedB!.Prompt);

        var tooLong = await clientA.PutAsJsonAsync(
            "/api/opencode/prompt",
            new OpencodePromptRequest(new string('x', OpencodeRecommendationProvider.MaxExtraPromptLength + 1)));
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);

        var loadedAfterError = await clientA.GetFromJsonAsync<OpencodePromptResponse>("/api/opencode/prompt");
        Assert.Equal("Больше джаза\nи соула", loadedAfterError!.Prompt);
    }
}
