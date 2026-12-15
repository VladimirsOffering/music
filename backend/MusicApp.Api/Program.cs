using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Endpoints;
using MusicApp.Api.Recommendations;
using MusicApp.Api.Services;
using MusicApp.Api.Sources;

var builder = WebApplication.CreateBuilder(args);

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

builder.Services.AddHttpClient<InternetArchiveSource>(client =>
{
    client.BaseAddress = new Uri("https://archive.org/");
    client.Timeout = TimeSpan.FromSeconds(20);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("MusicApp/1.0 (local music player)");
});

builder.Services.AddHttpClient("AudioProxy", client =>
{
    client.Timeout = Timeout.InfiniteTimeSpan;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("MusicApp/1.0 (local music player)");
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = true,
    AutomaticDecompression = DecompressionMethods.None,
    PooledConnectionLifetime = TimeSpan.FromMinutes(5)
});

builder.Services.AddSingleton<EdgeYouTubeGateway>();

var youtubeProxyUrl = builder.Configuration["YouTube:ProxyUrl"];
var youtubeClientBuilder = builder.Services.AddHttpClient<YouTubeSource>(client =>
{
    client.BaseAddress = new Uri("https://www.youtube.com/");
    client.Timeout = TimeSpan.FromSeconds(6);
    client.DefaultRequestHeaders.UserAgent.ParseAdd(
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
    client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "ru-RU,ru;q=0.9,en;q=0.8");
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
    client.BaseAddress = new Uri("https://api.music.yandex.net/");
    client.Timeout = TimeSpan.FromSeconds(20);
    client.DefaultRequestHeaders.TryAddWithoutValidation(
        "X-Yandex-Music-Client",
        "YandexMusicDesktopAppWindows/5.131.0");
    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0");
});

builder.Services.AddTransient<IMusicSource>(sp => sp.GetRequiredService<InternetArchiveSource>());
builder.Services.AddTransient<IMusicSource>(sp => sp.GetRequiredService<YouTubeSource>());
builder.Services.AddSingleton(new RadioRecommendationEngine(0.2));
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
