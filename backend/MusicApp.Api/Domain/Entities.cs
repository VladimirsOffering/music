namespace MusicApp.Api.Domain;

public class User
{
    public int Id { get; set; }
    public string? ProfileKey { get; set; }
    public string? OpencodePrompt { get; set; }
    public bool IsLocal { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Track
{
    public int Id { get; set; }
    public MusicSource Source { get; set; }
    public string SourceKey { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Artist { get; set; } = string.Empty;
    public string? Album { get; set; }
    public string? ArtworkUrl { get; set; }
    public int DurationSeconds { get; set; }
    public string? StreamUrl { get; set; }
    public string? SourcePageUrl { get; set; }
    public double Popularity { get; set; }
    public double? Bpm { get; set; }
    public string? MusicalKey { get; set; }
    public string? LicenseUrl { get; set; }
    public string? RawGenre { get; set; }
    public DateTime? UnavailableUntil { get; set; }
    public DateTime LastSyncedAt { get; set; } = DateTime.UtcNow;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<TrackGenre> Genres { get; set; } = [];
    public List<TrackTag> Tags { get; set; } = [];
    public List<Feedback> Feedbacks { get; set; } = [];
}

public class TrackGenre
{
    public int TrackId { get; set; }
    public Track? Track { get; set; }
    public string Genre { get; set; } = string.Empty;
}

public class TrackTag
{
    public int TrackId { get; set; }
    public Track? Track { get; set; }
    public string Tag { get; set; } = string.Empty;
    public double Weight { get; set; } = 1;
}

public class Feedback
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public int TrackId { get; set; }
    public Track? Track { get; set; }
    public int Value { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public static class FeedbackValues
{
    public const int Dislike = -1;
    public const int Like = 1;
}

public class RadioSession
{
    public Guid Id { get; set; }
    public int UserId { get; set; }
    public User? User { get; set; }
    public MusicSource Sources { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public List<RadioQueueItem> Items { get; set; } = [];
}

public class RadioQueueItem
{
    public int Id { get; set; }
    public Guid SessionId { get; set; }
    public RadioSession? Session { get; set; }
    public int TrackId { get; set; }
    public Track? Track { get; set; }
    public int Position { get; set; }
    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;
}

public class SourceGenreState
{
    public MusicSource Source { get; set; }
    public string Genre { get; set; } = string.Empty;
    public DateTime LastSyncedAt { get; set; }
    public string? LastError { get; set; }
}
