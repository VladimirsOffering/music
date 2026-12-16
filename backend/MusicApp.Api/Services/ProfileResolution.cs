using System.Net;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Configuration;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;

namespace MusicApp.Api.Services;

public interface ICurrentUser
{
    int UserId { get; }
}

public sealed class CurrentUser : ICurrentUser
{
    public int UserId { get; set; }
}

public sealed partial class ProfileResolutionMiddleware(
    RequestDelegate next,
    ILogger<ProfileResolutionMiddleware> logger)
{
    public const string CookieName = "volna_profile";
    public const string HeaderName = "X-Profile-Id";
    public const int LegacyUserId = 1;

    public async Task InvokeAsync(HttpContext context, AppDbContext db, IConfiguration configuration)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        var cookieName = configuration["Profile:CookieName"] ?? CookieName;
        var headerName = configuration["Profile:HeaderName"] ?? HeaderName;
        var cookieMaxAgeDays = configuration.GetInt("Profile:CookieMaxAgeDays", 365);
        var cancellationToken = context.RequestAborted;
        var headerValue = context.Request.Headers[headerName].FirstOrDefault()?.Trim();
        var headerProvided = !string.IsNullOrWhiteSpace(headerValue);
        var cookieValue = context.Request.Cookies[cookieName]?.Trim();
        var token = headerProvided ? headerValue : cookieValue;

        User? user = null;
        if (!string.IsNullOrWhiteSpace(token) && IsValidKey(token))
        {
            user = await db.Users.FirstOrDefaultAsync(item => item.ProfileKey == token, cancellationToken);
        }

        if (user is null && headerProvided && IsValidKey(headerValue!))
        {
            user = new User
            {
                ProfileKey = headerValue!,
                IsLocal = false,
                CreatedAt = DateTime.UtcNow
            };
            db.Users.Add(user);
            await db.SaveChangesAsync(cancellationToken);
        }

        if (user is null)
        {
            var remote = context.Connection.RemoteIpAddress;
            if (remote is not null && remote.IsIPv4MappedToIPv6)
            {
                remote = remote.MapToIPv4();
            }

            var isLocalRequest = remote is null || IPAddress.IsLoopback(remote);
            if (isLocalRequest)
            {
                user = await db.Users.FirstOrDefaultAsync(item => item.Id == LegacyUserId, cancellationToken);
                if (user is null)
                {
                    user = new User
                    {
                        Id = LegacyUserId,
                        ProfileKey = NewKey(),
                        IsLocal = true,
                        CreatedAt = DateTime.UtcNow
                    };
                    db.Users.Add(user);
                }
                else if (string.IsNullOrWhiteSpace(user.ProfileKey))
                {
                    user.ProfileKey = NewKey();
                }

                await db.SaveChangesAsync(cancellationToken);
            }
            else
            {
                user = new User
                {
                    ProfileKey = NewKey(),
                    IsLocal = false,
                    CreatedAt = DateTime.UtcNow
                };
                db.Users.Add(user);
                await db.SaveChangesAsync(cancellationToken);
            }
        }

        if (user is null || string.IsNullOrWhiteSpace(user.ProfileKey))
        {
            logger.LogError("Failed to resolve a user profile for {Path}", context.Request.Path);
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            return;
        }

        context.RequestServices.GetRequiredService<CurrentUser>().UserId = user.Id;

        if (!string.Equals(cookieValue, user.ProfileKey, StringComparison.Ordinal))
        {
            context.Response.Cookies.Append(cookieName, user.ProfileKey, new CookieOptions
            {
                HttpOnly = true,
                IsEssential = true,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                MaxAge = TimeSpan.FromDays(cookieMaxAgeDays)
            });
        }

        await next(context);
    }

    private static string NewKey()
    {
        return Guid.NewGuid().ToString("N");
    }

    private static bool IsValidKey(string value)
    {
        return KeyPattern().IsMatch(value);
    }

    [GeneratedRegex(@"^[A-Za-z0-9_-]{8,64}$")]
    private static partial Regex KeyPattern();
}
