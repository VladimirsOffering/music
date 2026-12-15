using System.Net.Http.Json;
using MusicApp.Api.Contracts;
using MusicApp.Api.Services;

namespace MusicApp.Api.Tests;

public class OpencodeUsageTests
{
    [Fact]
    public void ParseOutput_ReadsCandidatesAndTokenUsageFromJsonEvents()
    {
        const string stdout = """
            {"type":"text","timestamp":1,"sessionID":"s1","part":{"type":"text","text":"[{\"artist\":\"Artist A\",\"title\":\"Song A\",\"genre\":\"rock\"}]"}}
            {"type":"step_finish","timestamp":2,"sessionID":"s1","part":{"type":"step-finish","reason":"stop","tokens":{"input":100,"output":50,"reasoning":10,"cache":{"read":20,"write":5}}}}
            """;

        var result = OpencodeRecommendationProvider.ParseOutput(stdout, 25);

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal("Artist A", candidate.Artist);
        Assert.Equal("Song A", candidate.Title);
        Assert.Equal(100L, result.Usage.Input);
        Assert.Equal(50L, result.Usage.Output);
        Assert.Equal(10L, result.Usage.Reasoning);
        Assert.Equal(20L, result.Usage.CacheRead);
        Assert.Equal(5L, result.Usage.CacheWrite);
        Assert.Equal(185L, result.Usage.Total);
    }

    [Fact]
    public void ParseOutput_SumsMultipleSteps_AndFallsBackToRawArray()
    {
        const string events = """
            {"type":"step_finish","part":{"type":"step-finish","tokens":{"input":10,"output":2,"reasoning":0,"cache":{"read":3,"write":0}}}}
            {"type":"step_finish","part":{"type":"step-finish","tokens":{"input":4,"output":1,"reasoning":1,"cache":{"read":0,"write":2}}}}
            """;

        var withEvents = OpencodeRecommendationProvider.ParseOutput(events, 25);
        Assert.Empty(withEvents.Candidates);
        Assert.Equal(23L, withEvents.Usage.Total);

        const string rawArray = "[{\"artist\":\"Raw Artist\",\"title\":\"Raw Song\"}]";
        var raw = OpencodeRecommendationProvider.ParseOutput(rawArray, 25);
        Assert.Single(raw.Candidates);
        Assert.Equal(0L, raw.Usage.Total);
    }

    [Fact]
    public void ParseQueryPlanOutput_ReadsCompactQueriesAndUsage()
    {
        const string stdout = """
            {"type":"text","part":{"type":"text","text":"[\"russian rock 2010s\",\"  jazz   piano \",\"russian rock 2010s\"]"}}
            {"type":"step_finish","part":{"type":"step-finish","tokens":{"input":20,"output":5,"reasoning":0,"cache":{"read":1,"write":0}}}}
            """;

        var result = OpencodeRecommendationProvider.ParseQueryPlanOutput(stdout, 10);

        Assert.Equal(2, result.Queries.Count);
        Assert.Equal("russian rock 2010s", result.Queries[0]);
        Assert.Equal("jazz piano", result.Queries[1]);
        Assert.Equal(26L, result.Usage.Total);
    }

    [Fact]
    public void ParseQueryPlanOutput_AcceptsObjectItemsAndRawArray()
    {
        const string raw = "[{\"query\":\"electronic focus\"},{\"text\":\"russian pop\"}]";
        var result = OpencodeRecommendationProvider.ParseQueryPlanOutput(raw, 10);

        Assert.Equal(2, result.Queries.Count);
        Assert.Equal("electronic focus", result.Queries[0]);
        Assert.Equal("russian pop", result.Queries[1]);
        Assert.Equal(0L, result.Usage.Total);
    }

    [Fact]
    public void UsageTracker_AccumulatesIndependentlyPerUser()
    {
        var tracker = new OpencodeUsageTracker();
        tracker.Add(1, new OpencodeTokenUsage(10, 20, 3, 4, 5));
        tracker.Add(1, new OpencodeTokenUsage(1, 2, 0, 0, 1));
        tracker.Add(2, new OpencodeTokenUsage(100, 0, 0, 0, 0));

        Assert.Equal(46L, tracker.Get(1).Total);
        Assert.Equal(100L, tracker.Get(2).Total);
        Assert.Equal(0L, tracker.Get(3).Total);
    }

    [Fact]
    public async Task UsageEndpoint_ReturnsCurrentProfileUsage()
    {
        await using var factory = new ApiFactory();
        using var client = factory.CreateClient();

        var usage = await client.GetFromJsonAsync<OpencodeUsageResponse>("/api/opencode/usage");

        Assert.NotNull(usage);
        Assert.False(usage.Enabled);
        Assert.Equal(0L, usage.Total);
    }
}
