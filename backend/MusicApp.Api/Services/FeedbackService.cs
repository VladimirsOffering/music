using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Contracts;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;

namespace MusicApp.Api.Services;

public sealed class FeedbackService(AppDbContext db, CatalogService catalog)
{
    public async Task<TrackDto?> SetFeedbackAsync(
        int trackId,
        string? value,
        int userId,
        CancellationToken cancellationToken)
    {
        var track = await db.Tracks
            .Include(t => t.Genres)
            .FirstOrDefaultAsync(t => t.Id == trackId, cancellationToken);
        if (track is null)
        {
            return null;
        }

        var desired = ParseValue(value);
        var existing = await db.Feedbacks
            .FirstOrDefaultAsync(f => f.UserId == userId && f.TrackId == trackId, cancellationToken);

        if (desired is null)
        {
            if (existing is not null)
            {
                db.Feedbacks.Remove(existing);
            }
        }
        else if (existing is null)
        {
            db.Feedbacks.Add(new Feedback
            {
                UserId = userId,
                TrackId = trackId,
                Value = desired.Value,
                UpdatedAt = DateTime.UtcNow
            });
        }
        else
        {
            existing.Value = desired.Value;
            existing.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(cancellationToken);
        var mapped = await catalog.MapTracksAsync([track], userId, cancellationToken);
        return mapped[0];
    }

    public async Task<IReadOnlyList<TrackDto>> GetLibraryAsync(
        bool hidden,
        int userId,
        CancellationToken cancellationToken)
    {
        var targetValue = hidden ? FeedbackValues.Dislike : FeedbackValues.Like;
        var rows = await db.Feedbacks
            .AsNoTracking()
            .Where(f => f.UserId == userId && f.Value == targetValue)
            .OrderByDescending(f => f.UpdatedAt)
            .Select(f => new { f.TrackId, f.UpdatedAt })
            .ToListAsync(cancellationToken);

        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.Select(r => r.TrackId).ToList();
        var tracks = await db.Tracks
            .AsNoTracking()
            .Include(t => t.Genres)
            .Where(t => ids.Contains(t.Id))
            .ToListAsync(cancellationToken);
        var byId = tracks.ToDictionary(t => t.Id);
        var ordered = rows
            .Where(r => byId.ContainsKey(r.TrackId))
            .Select(r => byId[r.TrackId])
            .ToList();

        return await catalog.MapTracksAsync(ordered, userId, cancellationToken);
    }

    private static int? ParseValue(string? value)
    {
        return value?.Trim().ToLowerInvariant() switch
        {
            "like" => FeedbackValues.Like,
            "dislike" => FeedbackValues.Dislike,
            "none" or "" or null => null,
            _ => throw new ArgumentException("Оценка должна быть like, dislike или none.")
        };
    }
}
