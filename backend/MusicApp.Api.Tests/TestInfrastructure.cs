using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MusicApp.Api.Domain;
using MusicApp.Api.Recommendations;
using MusicApp.Api.Sources;

namespace MusicApp.Api.Tests;

public sealed class FakeMusicSource(MusicSource source, string prefix) : IMusicSource
{
    public MusicSource Source => source;
    public bool FailGenre { get; set; }
    public bool FailSearch { get; set; }
    public List<SourceTrack> SearchItems { get; set; } = [];
    public int GenreTracksCount { get; set; } = 8;

    public Task<SourceFetchResult> SearchAsync(string query, int limit, CancellationToken cancellationToken)
    {
        if (FailSearch)
        {
            throw new HttpRequestException("Fake source is offline.");
        }

        var queryKey = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(query)))[..12];
        var matchesThisSource = query.Contains($"{prefix} artist ", StringComparison.OrdinalIgnoreCase);
        var items = SearchItems.Count > 0
            ? SearchItems
            : matchesThisSource
                ? Enumerable.Range(0, 4).Select(i => CreateTrack($"search-{queryKey}-{i}", $"{query} result {i}", i, "electronic")).ToList()
                : Enumerable.Range(0, 4).Select(i => new SourceTrack(
                    Source,
                    $"{prefix}-search-{queryKey}-{i}",
                    $"other song {i}",
                    $"unrelated performer {i}",
                    "Other album",
                    null,
                    200 + i,
                    Source == MusicSource.InternetArchive ? $"https://example.com/{prefix}/{queryKey}/{i}.mp3" : null,
                    $"https://example.com/{prefix}/{queryKey}/{i}",
                    100 - i,
                    null,
                    null,
                    null,
                    "electronic",
                    ["electronic"],
                    ["electronic", "fake"])).ToList();
        return Task.FromResult(new SourceFetchResult(items.Take(limit).ToList()));
    }

    public Task<SourceFetchResult> GetGenreTracksAsync(string genreSlug, int limit, CancellationToken cancellationToken)
    {
        if (FailGenre)
        {
            throw new HttpRequestException("Fake source is offline.");
        }

        var items = Enumerable.Range(0, GenreTracksCount)
            .Select(i => CreateTrack($"{genreSlug}-{i}", $"{genreSlug} song {i}", i, genreSlug))
            .ToList();
        return Task.FromResult(new SourceFetchResult(items.Take(limit).ToList()));
    }

    public Task<SourceTrack?> ResolveLinkAsync(string url, CancellationToken cancellationToken)
    {
        if (!url.Contains("youtu", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<SourceTrack?>(null);
        }

        var item = new SourceTrack(
            Source,
            $"{prefix}-resolved",
            "Resolved video",
            "Resolved author",
            "YouTube",
            null,
            0,
            null,
            url,
            0,
            null,
            null,
            null,
            null,
            ["other"],
            ["resolved"]);
        return Task.FromResult<SourceTrack?>(item);
    }

    private SourceTrack CreateTrack(string key, string title, int index, string genreSlug)
    {
        return new SourceTrack(
            Source,
            $"{prefix}-{key}",
            title,
            $"{prefix} artist {index}",
            "Fake album",
            "https://example.com/art.jpg",
            180 + index,
            Source == MusicSource.InternetArchive ? $"https://example.com/{prefix}/{key}.mp3" : null,
            $"https://example.com/{prefix}/{key}",
            10_000 - index * 10,
            null,
            null,
            null,
            genreSlug,
            [genreSlug],
            [genreSlug, "fake"]);
    }
}

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"music-app-tests-{Guid.NewGuid():N}.db");

    public FakeMusicSource Archive { get; } = new(MusicSource.InternetArchive, "ia");
    public FakeMusicSource YouTube { get; } = new(MusicSource.YouTube, "yt");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Path"] = _databasePath,
                ["Recommendation:OpencodeEnabled"] = "false"
            });
        });
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IMusicSource>();
            services.AddSingleton<IMusicSource>(Archive);
            services.AddSingleton<IMusicSource>(YouTube);
            services.RemoveAll<RadioRecommendationEngine>();
            services.AddSingleton(new RadioRecommendationEngine(0));
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
        {
            return;
        }

        SqliteConnection.ClearAllPools();
        try
        {
            if (File.Exists(_databasePath))
            {
                File.Delete(_databasePath);
            }
        }
        catch (IOException)
        {
        }
    }
}
