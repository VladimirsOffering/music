using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Domain;

namespace MusicApp.Api.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
{
    public DbSet<User> Users => Set<User>();
    public DbSet<Track> Tracks => Set<Track>();
    public DbSet<TrackGenre> TrackGenres => Set<TrackGenre>();
    public DbSet<TrackTag> TrackTags => Set<TrackTag>();
    public DbSet<Feedback> Feedbacks => Set<Feedback>();
    public DbSet<RadioSession> RadioSessions => Set<RadioSession>();
    public DbSet<RadioQueueItem> RadioQueueItems => Set<RadioQueueItem>();
    public DbSet<SourceGenreState> SourceGenreStates => Set<SourceGenreState>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.ProfileKey).HasMaxLength(64);
            entity.HasIndex(x => x.ProfileKey).IsUnique();
            entity.Property(x => x.OpencodePrompt).HasMaxLength(300);
            entity.Property(x => x.IsLocal).HasDefaultValue(true);
        });

        modelBuilder.Entity<Track>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Source).HasConversion<int>();
            entity.Property(x => x.SourceKey).HasMaxLength(600).IsRequired();
            entity.Property(x => x.Title).HasMaxLength(600).IsRequired();
            entity.Property(x => x.Artist).HasMaxLength(400).IsRequired();
            entity.Property(x => x.Album).HasMaxLength(600);
            entity.Property(x => x.ArtworkUrl).HasMaxLength(2000);
            entity.Property(x => x.StreamUrl).HasMaxLength(2500);
            entity.Property(x => x.SourcePageUrl).HasMaxLength(2500);
            entity.Property(x => x.LicenseUrl).HasMaxLength(1200);
            entity.Property(x => x.MusicalKey).HasMaxLength(24);
            entity.Property(x => x.RawGenre).HasMaxLength(600);
            entity.HasIndex(x => new { x.Source, x.SourceKey }).IsUnique();
            entity.HasIndex(x => x.Popularity);
        });

        modelBuilder.Entity<TrackGenre>(entity =>
        {
            entity.HasKey(x => new { x.TrackId, x.Genre });
            entity.Property(x => x.Genre).HasMaxLength(50).IsRequired();
            entity.HasOne(x => x.Track)
                .WithMany(x => x.Genres)
                .HasForeignKey(x => x.TrackId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => x.Genre);
        });

        modelBuilder.Entity<TrackTag>(entity =>
        {
            entity.HasKey(x => new { x.TrackId, x.Tag });
            entity.Property(x => x.Tag).HasMaxLength(120).IsRequired();
            entity.HasOne(x => x.Track)
                .WithMany(x => x.Tags)
                .HasForeignKey(x => x.TrackId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => x.Tag);
        });

        modelBuilder.Entity<Feedback>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Track)
                .WithMany(x => x.Feedbacks)
                .HasForeignKey(x => x.TrackId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.UserId, x.TrackId }).IsUnique();
            entity.HasIndex(x => new { x.UserId, x.Value });
        });

        modelBuilder.Entity<RadioSession>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Sources).HasConversion<int>();
            entity.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.UserId, x.IsActive });
        });

        modelBuilder.Entity<RadioQueueItem>(entity =>
        {
            entity.HasKey(x => x.Id);
            entity.HasOne(x => x.Session)
                .WithMany(x => x.Items)
                .HasForeignKey(x => x.SessionId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(x => x.Track)
                .WithMany()
                .HasForeignKey(x => x.TrackId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.HasIndex(x => new { x.SessionId, x.Position });
        });

        modelBuilder.Entity<SourceGenreState>(entity =>
        {
            entity.HasKey(x => new { x.Source, x.Genre });
            entity.Property(x => x.Source).HasConversion<int>();
            entity.Property(x => x.Genre).HasMaxLength(50).IsRequired();
            entity.Property(x => x.LastError).HasMaxLength(1000);
        });
    }
}
