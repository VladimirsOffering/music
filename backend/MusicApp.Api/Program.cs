using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using MusicApp.Api.Configuration;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Endpoints;
using MusicApp.Api.Recommendations;
using MusicApp.Api.Services;
using MusicApp.Api.Sources;

var builder = WebApplication.CreateBuilder(args);
if (!builder.Environment.IsEnvironment("Testing"))
{
    builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
}

if (string.IsNullOrWhiteSpace(builder.Configuration["urls"]) &&
    string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
{
    var serverHost = builder.Configuration["Server:Host"];
    var serverPort = builder.Configuration.GetInt("Server:Port", 5080);
    if (!string.IsNullOrWhiteSpace(serverHost) && serverPort is > 0 and <= 65535)
    {
        builder.WebHost.UseUrls($"http://{serverHost}:{serverPort}");
    }
}

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

builder.Services.AddDbContext<AppDbContext>((services, options) =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    var environment = services.GetRequiredService<IHostEnvironment>();
    var configuredPath = configuration["Database:Path"];
    var databasePath = string.IsNullOrWhiteSpace(configuredPath)
        ? Path.Combine(environment.ContentRootPath, "storage", "music.db")
        : Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.Combine(environment.ContentRootPath, configuredPath);

    var databaseDirectory = Path.GetDirectoryName(databasePath);
    if (!string.IsNullOrWhiteSpace(databaseDirectory))
    {
        Directory.CreateDirectory(databaseDirectory);
    }

    options.UseSqlite($"Data Source={databasePath};Default Timeout=15");
});

var userAgent = builder.Configuration["Http:UserAgent"] ?? "MusicApp/1.0 (local music player)";
var acceptLanguage = builder.Configuration["Http:AcceptLanguage"] ?? "ru-RU,ru;q=0.9,en;q=0.8";
var audioProxyPoolLifetimeMinutes = builder.Configuration.GetDouble("Http:AudioProxyPoolLifetimeMinutes", 5);

builder.Services.AddHttpClient<InternetArchiveSource>(client =>
{
    var baseUrl = builder.Configuration["InternetArchive:BaseUrl"] ?? "https://archive.org/";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetDouble("InternetArchive:TimeoutSeconds", 20));
    client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
});

builder.Services.AddHttpClient("AudioProxy", client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
    client.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = true,
    AutomaticDecompression = DecompressionMethods.None,
    PooledConnectionLifetime = TimeSpan.FromMinutes(audioProxyPoolLifetimeMinutes)
});

builder.Services.AddSingleton<EdgeYouTubeGateway>();

var youtubeProxyUrl = builder.Configuration["YouTube:ProxyUrl"];
var youtubeClientBuilder = builder.Services.AddHttpClient<YouTubeSource>(client =>
{
    var baseUrl = builder.Configuration["YouTube:BaseUrl"] ?? "https://www.youtube.com/";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetDouble("YouTube:TimeoutSeconds", 6));
    client.DefaultRequestHeaders.UserAgent.ParseAdd(
        builder.Configuration["YouTube:UserAgent"] ??
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", acceptLanguage);
});

if (!string.IsNullOrWhiteSpace(youtubeProxyUrl))
{
    var youtubeProxy = new WebProxy(youtubeProxyUrl);
    youtubeClientBuilder.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        Proxy = youtubeProxy,
        UseProxy = true
    });
}

builder.Services.AddHttpClient<YandexMusicClient>(client =>
{
    var baseUrl = builder.Configuration["Yandex:BaseUrl"] ?? "https://api.music.yandex.net/";
    client.BaseAddress = new Uri(baseUrl);
    client.Timeout = TimeSpan.FromSeconds(builder.Configuration.GetDouble("Yandex:TimeoutSeconds", 20));
    client.DefaultRequestHeaders.TryAddWithoutValidation(
        "X-Yandex-Music-Client",
        builder.Configuration["Yandex:ClientHeader"] ?? "YandexMusicDesktopAppWindows/5.131.0");
    client.DefaultRequestHeaders.TryAddWithoutValidation(
        "User-Agent",
        builder.Configuration["Yandex:UserAgent"] ?? "Mozilla/5.0");
});

builder.Services.AddTransient<IMusicSource>(sp => sp.GetRequiredService<InternetArchiveSource>());
builder.Services.AddTransient<IMusicSource>(sp => sp.GetRequiredService<YouTubeSource>());
var recommendationOptions = new RadioRecommendationOptions(
    GenreWeight: builder.Configuration.GetDouble("Recommendation:GenreWeight", 0.28),
    TagWeight: builder.Configuration.GetDouble("Recommendation:TagWeight", 0.15),
    ArtistWeight: builder.Configuration.GetDouble("Recommendation:ArtistWeight", 0.15),
    BpmWeight: builder.Configuration.GetDouble("Recommendation:BpmWeight", 0.03),
    KeyWeight: builder.Configuration.GetDouble("Recommendation:KeyWeight", 0.02),
    PopularityWeight: builder.Configuration.GetDouble("Recommendation:PopularityWeight", 0.42),
    NegativeAffinityPopularityFactor: builder.Configuration.GetDouble("Recommendation:NegativeAffinityPopularityFactor", 0.2),
    ExplorationPopularityFloor: builder.Configuration.GetDouble("Recommendation:ExplorationPopularityFloor", 0.5),
    RecentArtistWindow: builder.Configuration.GetInt("Recommendation:RecentArtistWindow", 5),
    GenreTailWindow: builder.Configuration.GetInt("Recommendation:GenreTailWindow", 2),
    ExplorationSkipTop: builder.Configuration.GetInt("Recommendation:ExplorationSkipTop", 3),
    ExplorationPoolLimit: builder.Configuration.GetInt("Recommendation:ExplorationPoolLimit", 4),
    YouTubeSourceShare: builder.Configuration.GetDouble("Recommendation:YouTubeSourceShare", 0.85),
    SelectionJitter: builder.Configuration.GetDouble("Recommendation:SelectionJitter", 0.18));
builder.Services.AddSingleton(new RadioRecommendationEngine(
    builder.Configuration.GetDouble("Recommendation:ExplorationRate", 0.2),
    recommendationOptions));
builder.Services.AddSingleton<OpencodeRecommendationProvider>();
builder.Services.AddSingleton<OpencodeQueryExpansionService>();
builder.Services.AddSingleton<OpencodeUsageTracker>();
builder.Services.AddSingleton<RecommendationFeedService>();
builder.Services.AddScoped<CurrentUser>();
builder.Services.AddScoped<ICurrentUser>(services => services.GetRequiredService<CurrentUser>());
builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<FeedbackService>();
builder.Services.AddScoped<TrackResolverService>();
builder.Services.AddScoped<RadioService>();
builder.Services.AddScoped<YandexImportService>();

var frontendDistPath = ResolveFrontendDistPath(builder.Configuration, builder.Environment);
var app = builder.Build();

app.UseExceptionHandler();

if (!string.IsNullOrWhiteSpace(frontendDistPath))
{
    var frontendFileProvider = new PhysicalFileProvider(frontendDistPath);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = frontendFileProvider });
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = frontendFileProvider,
        OnPrepareResponse = context =>
        {
            if (!context.File.Name.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            context.Context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
            context.Context.Response.Headers.Pragma = "no-cache";
            context.Context.Response.Headers.Expires = "0";
        }
    });
}

app.UseMiddleware<ProfileResolutionMiddleware>();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.MapMusicApi();

if (!string.IsNullOrWhiteSpace(frontendDistPath))
{
    var indexFile = Path.Combine(frontendDistPath, "index.html");
    app.MapFallback(async context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        context.Response.ContentType = "text/html; charset=utf-8";
        context.Response.Headers.CacheControl = "no-cache, no-store, must-revalidate";
        context.Response.Headers.Pragma = "no-cache";
        context.Response.Headers.Expires = "0";
        await context.Response.SendFileAsync(indexFile);
    });
}

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.MigrateAsync();
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");

    var users = await db.Users.ToListAsync();
    var legacyUser = users.FirstOrDefault(user => user.Id == ApiEndpoints.LocalUserId);
    if (legacyUser is null)
    {
        legacyUser = new User
        {
            Id = ApiEndpoints.LocalUserId,
            IsLocal = true,
            CreatedAt = DateTime.UtcNow
        };
        db.Users.Add(legacyUser);
        users.Add(legacyUser);
    }

    foreach (var user in users)
    {
        if (string.IsNullOrWhiteSpace(user.ProfileKey))
        {
            user.ProfileKey = Guid.NewGuid().ToString("N");
        }
    }

    await db.SaveChangesAsync();
}

app.Run();

static string? ResolveFrontendDistPath(IConfiguration configuration, IHostEnvironment environment)
{
    var configuredPath = configuration["Frontend:DistPath"];
    var candidates = new List<string>();
    if (!string.IsNullOrWhiteSpace(configuredPath))
    {
        candidates.Add(Path.IsPathRooted(configuredPath)
            ? configuredPath
            : Path.Combine(environment.ContentRootPath, configuredPath));
    }

    candidates.Add(Path.Combine(environment.ContentRootPath, "wwwroot"));
    candidates.Add(Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", "..", "frontend", "dist")));

    foreach (var candidate in candidates)
    {
        var fullPath = Path.GetFullPath(candidate);
        if (File.Exists(Path.Combine(fullPath, "index.html")))
        {
            return fullPath;
        }
    }

    return null;
}

public partial class Program;
