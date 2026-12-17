using Microsoft.EntityFrameworkCore;
using MusicApp.Api.Catalog;
using MusicApp.Api.Configuration;
using MusicApp.Api.Data;
using MusicApp.Api.Domain;
using MusicApp.Api.Recommendations;

namespace MusicApp.Api.Services;

public sealed class RecommendationFeedService
{
    private readonly int _targetBufferSize = 100;
    private readonly int _opencodeQueryCount = 10;
    private readonly int _opencodeLowWatermark = 15;
    private readonly int _recentLimit = 500;
    private readonly int _recentQueryLimit = 80;
    private readonly int _likedRecentLimit = 80;
    private readonly TimeSpan _algorithmRetryDelay = TimeSpan.FromMilliseconds(750);
    private readonly int _russianQuotaDivisor = 8;
    private readonly int _opencodeCooldownPartialSeconds = 30;
    private readonly int _opencodeCooldownEmptySeconds = 45;
    private readonly int _opencodeErrorCooldownSeconds = 60;
    private readonly TimeSpan _opencodeInitialWait;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly RadioRecommendationEngine _engine;
    private readonly OpencodeRecommendationProvider _opencode;
    private readonly OpencodeQueryExpansionService _opencodeQueries;
    private readonly OpencodeUsageTracker _opencodeUsage;
    private readonly ILogger<RecommendationFeedService> _logger;
    private readonly bool _opencodeEnabled;
    private readonly SemaphoreSlim _opencodeGate = new(1, 1);
    private readonly Dictionary<int, FeedState> _states = new();
    private readonly object _statesLock = new();

    public RecommendationFeedService(
        IServiceScopeFactory scopeFactory,
        RadioRecommendationEngine engine,
        OpencodeRecommendationProvider opencode,
        OpencodeQueryExpansionService opencodeQueries,
        OpencodeUsageTracker opencodeUsage,
        IConfiguration configuration,
        ILogger<RecommendationFeedService> logger)
    {
        _scopeFactory = scopeFactory;
        _engine = engine;
        _opencode = opencode;
        _opencodeQueries = opencodeQueries;
        _opencodeUsage = opencodeUsage;
        _logger = logger;
        _targetBufferSize = configuration.GetInt("Recommendation:TargetBufferSize", 100);
        _opencodeQueryCount = configuration.GetInt("Recommendation:OpencodeQueryCount", 10);
        _opencodeLowWatermark = configuration.GetInt("Recommendation:OpencodeLowWatermark", 15);
        _recentLimit = configuration.GetInt("Recommendation:RecentLimit", 500);
        _recentQueryLimit = configuration.GetInt("Recommendation:RecentQueryLimit", 80);
        _likedRecentLimit = configuration.GetInt("Recommendation:LikedRecentLimit", 80);
        _algorithmRetryDelay = TimeSpan.FromMilliseconds(
            configuration.GetDouble("Recommendation:AlgorithmRetryDelayMilliseconds", 750));
        _russianQuotaDivisor = Math.Max(1, configuration.GetInt("Recommendation:RussianQuotaDivisor", 8));
        _opencodeCooldownPartialSeconds = configuration.GetInt("Recommendation:OpencodeCooldownPartialSeconds", 30);
        _opencodeCooldownEmptySeconds = configuration.GetInt("Recommendation:OpencodeCooldownEmptySeconds", 45);
        _opencodeErrorCooldownSeconds = configuration.GetInt("Recommendation:OpencodeErrorCooldownSeconds", 60);
        _opencodeInitialWait = TimeSpan.FromSeconds(
            Math.Max(0, configuration.GetInt("Recommendation:OpencodeInitialWaitSeconds", 30)));
        var enabledValue = configuration["Recommendation:OpencodeEnabled"];
        _opencodeEnabled = !string.Equals(enabledValue, "false", StringComparison.OrdinalIgnoreCase) &&
                           !string.Equals(enabledValue, "0", StringComparison.Ordinal);
    }

    public async Task<IReadOnlyList<RecommendationCandidate>> TakeCandidatesAsync(
        int userId,
        MusicSource selectedSources,
        int count,
        CancellationToken cancellationToken,
        double? selectionJitter = null)
    {
        if (count <= 0)
        {
            return [];
        }

        var state = GetState(userId);
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsurePersistedHistoryLoadedAsync(state, userId, cancellationToken);
            state.LastSources = selectedSources;
            await FillFromAlgorithmAsync(state, userId, selectedSources, cancellationToken, selectionJitter);

            var taken = new List<RecommendationCandidate>();
            while (taken.Count < count && state.Buffer.Count > 0)
            {
                var candidate = state.Buffer[0];
                state.Buffer.RemoveAt(0);
                taken.Add(candidate);
                state.Recent.Enqueue(candidate.Key);
                while (state.Recent.Count > _recentLimit)
                {
                    var oldKey = state.Recent.Dequeue();
                    if (!state.Buffer.Any(item => item.Key == oldKey))
                    {
                        state.Known.Remove(oldKey);
                    }
                }
            }

            if (taken.Count > 0)
            {
                await FillFromAlgorithmAsync(state, userId, selectedSources, cancellationToken, selectionJitter);
            }

            TryStartOpencode(state, userId, selectedSources);
            return taken;
        }
        finally
        {
            state.Gate.Release();
        }
    }

    public async Task ResetHistoryAsync(int userId, CancellationToken cancellationToken)
    {
        var state = GetState(userId);
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            state.PersistedHistoryLoaded = true;
            state.Recent.Clear();
            state.Known.Clear();
            state.Buffer.Clear();
            ResetOpencodeState(state);
            if (state.LastSources is MusicSource sources)
            {
                TryStartOpencode(state, userId, sources);
            }
        }
        finally
        {
            state.Gate.Release();
        }
    }

    public async Task ResetForPromptAsync(int userId, CancellationToken cancellationToken)
    {
        var state = GetState(userId);
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsurePersistedHistoryLoadedAsync(state, userId, cancellationToken);
            ResetBuffer(state);
            state.RecentQueries.Clear();
            ResetOpencodeState(state);
            if (state.LastSources is MusicSource sources)
            {
                TryStartOpencode(state, userId, sources);
            }
        }
        finally
        {
            state.Gate.Release();
        }
    }

    public async Task ResetForNewStreamAsync(
        int userId,
        MusicSource selectedSources,
        CancellationToken cancellationToken)
    {
        var state = GetState(userId);
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            await EnsurePersistedHistoryLoadedAsync(state, userId, cancellationToken);
            ResetBuffer(state);
            state.LastSources = selectedSources;
            ResetOpencodeState(state);
            TryStartOpencode(state, userId, selectedSources);
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private async Task EnsurePersistedHistoryLoadedAsync(
        FeedState state,
        int userId,
        CancellationToken cancellationToken)
    {
        if (state.PersistedHistoryLoaded)
        {
            return;
        }

        state.PersistedHistoryLoaded = true;
        if (state.Recent.Count > 0)
        {
            return;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var recentRows = await db.RadioQueueItems
            .AsNoTracking()
            .Where(item => item.Session != null &&
                           item.Session.UserId == userId &&
                           item.Track != null)
            .OrderByDescending(item => item.GeneratedAt)
            .ThenByDescending(item => item.Id)
            .Take(_recentLimit)
            .Select(item => new { item.TrackId, item.Track!.Artist, item.Track.Title })
            .ToListAsync(cancellationToken);

        foreach (var row in recentRows.AsEnumerable().Reverse())
        {
            var key = RecommendationKeys.Create(row.Artist, row.Title);
            if (key != "|" && state.Known.Add(key))
            {
                state.Recent.Enqueue(key);
            }

            if (row.TrackId > 0)
            {
                state.LikedRecent.Enqueue(row.TrackId);
            }
        }

        while (state.LikedRecent.Count > _likedRecentLimit)
        {
            state.LikedRecent.Dequeue();
        }
    }

    private static void ResetBuffer(FeedState state)
    {
        var bufferKeys = state.Buffer.Select(candidate => candidate.Key).ToList();
        state.Buffer.Clear();
        var recent = state.Recent.ToHashSet(StringComparer.Ordinal);
        foreach (var key in bufferKeys)
        {
            if (!recent.Contains(key))
            {
                state.Known.Remove(key);
            }
        }

        state.LastAlgorithmAttemptUtc = DateTime.MinValue;
        state.LastAlgorithmProduced = 0;
    }

    private static void ResetOpencodeState(FeedState state)
    {
        state.OpencodeCancel?.Cancel();
        state.OpencodeCancel = null;
        state.OpencodeCooldownUntil = DateTime.MinValue;
        state.OpencodeVersion++;
        state.OpencodeRestartPending = true;
    }

    public async Task WaitForOpencodeBatchAsync(int userId, CancellationToken cancellationToken)
    {
        if (!_opencodeEnabled || _opencodeInitialWait <= TimeSpan.Zero)
        {
            return;
        }

        var state = GetState(userId);
        var deadline = DateTime.UtcNow + _opencodeInitialWait;
        while (true)
        {
            Task? task;
            await state.Gate.WaitAsync(cancellationToken);
            try
            {
                if (!_opencode.IsAvailable || !state.OpencodeInFlight)
                {
                    return;
                }

                task = state.OpencodeCurrentTask;
            }
            finally
            {
                state.Gate.Release();
            }

            if (task is null)
            {
                return;
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return;
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(remaining);
            try
            {
                await task.WaitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch
            {
                // The previous batch was cancelled or failed; loop to wait for a restarted batch if any.
            }
        }
    }

    public async Task<IReadOnlyList<RecommendationCandidate>> TakeLikedCandidatesAsync(
        int userId,
        MusicSource selectedSources,
        int count,
        CancellationToken cancellationToken)
    {
        if (count <= 0)
        {
            return [];
        }

        var state = GetState(userId);
        await state.Gate.WaitAsync(cancellationToken);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var likedIds = await db.Feedbacks
                .AsNoTracking()
                .Where(feedback => feedback.UserId == userId && feedback.Value == FeedbackValues.Like)
                .Select(feedback => feedback.TrackId)
                .ToListAsync(cancellationToken);
            if (likedIds.Count == 0)
            {
                return [];
            }

            var sourceList = MusicSources.Split(selectedSources).ToList();
            var now = DateTime.UtcNow;
            var likedTracks = await db.Tracks
                .AsNoTracking()
                .Include(track => track.Genres)
                .Include(track => track.Tags)
                .AsSplitQuery()
                .Where(track => likedIds.Contains(track.Id) &&
                                sourceList.Contains(track.Source) &&
                                (track.UnavailableUntil == null || track.UnavailableUntil <= now))
                .ToListAsync(cancellationToken);
            if (likedTracks.Count == 0)
            {
                return [];
            }

            var recentIds = state.LikedRecent.ToHashSet();
            var fresh = likedTracks.Where(track => !recentIds.Contains(track.Id)).ToList();
            if (fresh.Count == 0)
            {
                state.LikedRecent.Clear();
                fresh = likedTracks;
            }

            var feedback = await LoadFeedbackAsync(db, userId, cancellationToken);
            var chosen = _engine.GenerateBatch(
                fresh.Select(RadioService.ToFeatures).ToList(),
                feedback,
                new RadioHistory([]),
                selectedSources,
                count,
                random: null,
                quotas: null);
            var byId = fresh.ToDictionary(track => track.Id);
            var result = new List<RecommendationCandidate>();

            foreach (var feature in chosen)
            {
                if (!byId.TryGetValue(feature.TrackId, out var track))
                {
                    continue;
                }

                var key = RecommendationKeys.Create(track.Artist, track.Title);
                result.Add(new RecommendationCandidate(
                    track.Artist,
                    track.Title,
                    track.Genres.Select(genre => genre.Genre).OrderBy(GenreCatalog.GenreOrder).ToList(),
                    track.DurationSeconds,
                    "liked",
                    key,
                    track.Id));
                state.LikedRecent.Enqueue(track.Id);
                while (state.LikedRecent.Count > _likedRecentLimit)
                {
                    state.LikedRecent.Dequeue();
                }
            }

            return result;
        }
        finally
        {
            state.Gate.Release();
        }
    }

    private async Task FillFromAlgorithmAsync(
        FeedState state,
        int userId,
        MusicSource selectedSources,
        CancellationToken cancellationToken,
        double? selectionJitter = null)
    {
        var needed = _targetBufferSize - state.Buffer.Count;
        if (needed <= 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        if (state.LastAlgorithmProduced == 0 &&
            now - state.LastAlgorithmAttemptUtc < _algorithmRetryDelay)
        {
            return;
        }

        state.LastAlgorithmAttemptUtc = now;
        var added = 0;

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var catalog = scope.ServiceProvider.GetRequiredService<CatalogService>();

        var feedback = await LoadFeedbackAsync(db, userId, cancellationToken);
        var likedKeys = await LoadLikedKeysAsync(db, userId, cancellationToken);
        var pool = await catalog.GetRadioCandidatesAsync(selectedSources, userId, cancellationToken);
        var unseenTracks = pool
            .Where(track =>
            {
                var key = RecommendationKeys.Create(track.Artist, track.Title);
                return key != "|" && !likedKeys.Contains(key) && !state.Known.Contains(key);
            })
            .ToList();
        if (unseenTracks.Count == 0)
        {
            state.LastAlgorithmProduced = 0;
            return;
        }

        var trackById = unseenTracks.ToDictionary(track => track.Id);
        var features = unseenTracks.Select(RadioService.ToFeatures).ToList();
        var russianQuota = Math.Max(1, needed / _russianQuotaDivisor);
        var chosen = _engine.GenerateBatch(
            features,
            feedback,
            new RadioHistory([]),
            selectedSources,
            needed,
            random: null,
            quotas: [new GenreQuota("russian", russianQuota)],
            selectionJitter: selectionJitter);

        foreach (var feature in chosen)
        {
            if (!trackById.TryGetValue(feature.TrackId, out var track))
            {
                continue;
            }

            var key = RecommendationKeys.Create(track.Artist, track.Title);
            if (key == "|" || !state.Known.Add(key))
            {
                continue;
            }

            var genres = track.Genres
                .Select(genre => genre.Genre)
                .OrderBy(GenreCatalog.GenreOrder)
                .ToList();
            state.Buffer.Add(new RecommendationCandidate(
                track.Artist,
                track.Title,
                genres,
                track.DurationSeconds,
                "algorithm",
                key));
            added++;
        }

        state.LastAlgorithmProduced = added;
    }

    private void TryStartOpencode(FeedState state, int userId, MusicSource selectedSources)
    {
        if (!_opencodeEnabled || !_opencode.IsAvailable)
        {
            state.OpencodeRestartPending = false;
            return;
        }

        if (state.OpencodeInFlight)
        {
            return;
        }

        if (DateTime.UtcNow < state.OpencodeCooldownUntil)
        {
            return;
        }

        var opencodeCount = state.Buffer.Count(candidate => candidate.Origin == "opencode");
        if (opencodeCount >= _opencodeLowWatermark)
        {
            return;
        }

        var cancel = new CancellationTokenSource();
        state.OpencodeCancel = cancel;
        state.OpencodeInFlight = true;
        state.OpencodeRestartPending = false;
        var version = state.OpencodeVersion;
        var excludedQueries = state.RecentQueries.ToList();
        state.OpencodeCurrentTask = Task.Run(() => GenerateOpencodeBatchAsync(
            userId,
            selectedSources,
            excludedQueries,
            state,
            version,
            cancel.Token));
    }

    private async Task GenerateOpencodeBatchAsync(
        int userId,
        MusicSource selectedSources,
        IReadOnlyList<string> excludedQueries,
        FeedState state,
        int version,
        CancellationToken cancellationToken)
    {
        try
        {
            string tasteSummary;
            HashSet<string> likedKeys;
            string? extraPrompt;
            using (var scope = _scopeFactory.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var feedback = await LoadFeedbackAsync(db, userId, cancellationToken);
                var profile = _engine.BuildProfile(feedback);
                tasteSummary = BuildTasteSummary(profile, feedback);
                likedKeys = await LoadLikedKeysAsync(db, userId, cancellationToken);
                extraPrompt = await db.Users
                    .AsNoTracking()
                    .Where(user => user.Id == userId)
                    .Select(user => user.OpencodePrompt)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            OpencodeQueryGenerationResult plan;
            await _opencodeGate.WaitAsync(cancellationToken);
            try
            {
                plan = await _opencode.GenerateQueriesAsync(
                    tasteSummary,
                    excludedQueries,
                    _opencodeQueryCount,
                    extraPrompt,
                    cancellationToken);
            }
            finally
            {
                _opencodeGate.Release();
            }

            _opencodeUsage.Add(userId, plan.Usage);
            var queries = plan.Queries;
            var generated = queries.Count > 0
                ? await _opencodeQueries.ExpandAsync(queries, selectedSources, userId, cancellationToken)
                : [];
            var added = 0;

            await state.Gate.WaitAsync(cancellationToken);
            try
            {
                if (state.OpencodeVersion != version)
                {
                    return;
                }

                var newCandidates = new List<RecommendationCandidate>();
                foreach (var candidate in generated)
                {
                    var key = RecommendationKeys.Create(candidate.Artist, candidate.Title);
                    if (key == "|" || likedKeys.Contains(key) || !state.Known.Add(key))
                    {
                        continue;
                    }

                    newCandidates.Add(candidate with { Key = key });
                    added++;
                }

                foreach (var query in queries)
                {
                    var normalized = query.Trim();
                    if (normalized.Length == 0 ||
                        state.RecentQueries.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    state.RecentQueries.Enqueue(normalized);
                    while (state.RecentQueries.Count > _recentQueryLimit)
                    {
                        state.RecentQueries.Dequeue();
                    }
                }

                if (newCandidates.Count > 0)
                {
                    state.Buffer.InsertRange(0, newCandidates);
                }

                while (state.Buffer.Count > _targetBufferSize)
                {
                    var removed = state.Buffer[^1];
                    state.Buffer.RemoveAt(state.Buffer.Count - 1);
                    if (!state.Recent.Contains(removed.Key))
                    {
                        state.Known.Remove(removed.Key);
                    }
                }

                state.OpencodeCooldownUntil = added >= _opencodeLowWatermark
                    ? DateTime.MinValue
                    : DateTime.UtcNow.AddSeconds(added > 0 ? _opencodeCooldownPartialSeconds : _opencodeCooldownEmptySeconds);
            }
            finally
            {
                state.Gate.Release();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "opencode recommendation batch failed");
            if (state.OpencodeVersion == version)
            {
                state.OpencodeCooldownUntil = DateTime.UtcNow.AddSeconds(_opencodeErrorCooldownSeconds);
            }
        }
        finally
        {
            await state.Gate.WaitAsync(CancellationToken.None);
            try
            {
                state.OpencodeInFlight = false;
                state.OpencodeCurrentTask = null;
                if (state.OpencodeRestartPending && state.LastSources is MusicSource sources)
                {
                    TryStartOpencode(state, userId, sources);
                }
            }
            finally
            {
                state.Gate.Release();
            }
        }
    }

    private static string BuildTasteSummary(
        TasteProfile profile,
        IReadOnlyList<FeedbackSample> feedback)
    {
        var parts = new List<string>();
        var likedGenres = profile.GenreAffinity
            .Where(pair => pair.Value > 0)
            .OrderByDescending(pair => pair.Value)
            .Take(8)
            .Select(pair => pair.Key)
            .ToList();
        if (likedGenres.Count > 0)
        {
            parts.Add("Любимые жанры: " + string.Join(", ", likedGenres));
        }

        var likedTags = profile.TagAffinity
            .Where(pair => pair.Value > 0)
            .OrderByDescending(pair => pair.Value)
            .Take(10)
            .Select(pair => pair.Key)
            .ToList();
        if (likedTags.Count > 0)
        {
            parts.Add("Любимые теги: " + string.Join(", ", likedTags));
        }

        var likedArtists = profile.ArtistAffinity
            .Where(pair => pair.Value > 0)
            .OrderByDescending(pair => pair.Value)
            .Take(12)
            .Select(pair => pair.Key)
            .ToList();
        if (likedArtists.Count > 0)
        {
            parts.Add("Любимые исполнители: " + string.Join(", ", likedArtists));
        }

        var dislikedGenres = profile.GenreAffinity
            .Where(pair => pair.Value < 0)
            .OrderBy(pair => pair.Value)
            .Take(5)
            .Select(pair => pair.Key)
            .ToList();
        if (dislikedGenres.Count > 0)
        {
            parts.Add("Нежелательные жанры: " + string.Join(", ", dislikedGenres));
        }

        var likedSamples = feedback
            .Where(sample => sample.Value > 0)
            .Select(sample => sample.Features.ArtistKey)
            .Where(artist => !string.IsNullOrWhiteSpace(artist))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();
        if (likedSamples.Count > 0)
        {
            parts.Add("Примеры понравившихся исполнителей: " + string.Join(", ", likedSamples));
        }

        if (parts.Count == 0)
        {
            parts.Add("Оценок пока нет; ориентируйся на популярные треки разных жанров.");
        }

        return string.Join('\n', parts);
    }

    private static async Task<HashSet<string>> LoadLikedKeysAsync(
        AppDbContext db,
        int userId,
        CancellationToken cancellationToken)
    {
        var likedIds = await db.Feedbacks
            .AsNoTracking()
            .Where(feedback => feedback.UserId == userId && feedback.Value == FeedbackValues.Like)
            .Select(feedback => feedback.TrackId)
            .ToListAsync(cancellationToken);
        if (likedIds.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        var rows = await db.Tracks
            .AsNoTracking()
            .Where(track => likedIds.Contains(track.Id))
            .Select(track => new { track.Artist, track.Title })
            .ToListAsync(cancellationToken);
        return rows
            .Select(row => RecommendationKeys.Create(row.Artist, row.Title))
            .Where(key => key != "|")
            .ToHashSet(StringComparer.Ordinal);
    }

    private static async Task<IReadOnlyList<FeedbackSample>> LoadFeedbackAsync(
        AppDbContext db,
        int userId,
        CancellationToken cancellationToken)
    {
        var rows = await db.Feedbacks
            .AsNoTracking()
            .Where(feedback => feedback.UserId == userId &&
                               (feedback.Value == FeedbackValues.Like || feedback.Value == FeedbackValues.Dislike))
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return [];
        }

        var ids = rows.Select(feedback => feedback.TrackId).Distinct().ToList();
        var tracks = await db.Tracks
            .AsNoTracking()
            .Include(track => track.Genres)
            .Include(track => track.Tags)
            .AsSplitQuery()
            .Where(track => ids.Contains(track.Id))
            .ToListAsync(cancellationToken);
        var byId = tracks.ToDictionary(track => track.Id);

        return rows
            .Where(feedback => byId.ContainsKey(feedback.TrackId))
            .Select(feedback => new FeedbackSample(RadioService.ToFeatures(byId[feedback.TrackId]), feedback.Value))
            .ToList();
    }

    private FeedState GetState(int userId)
    {
        lock (_statesLock)
        {
            if (!_states.TryGetValue(userId, out var state))
            {
                state = new FeedState();
                _states[userId] = state;
            }

            return state;
        }
    }

    private sealed class FeedState
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public List<RecommendationCandidate> Buffer { get; } = [];
        public Queue<string> Recent { get; } = new();
        public Queue<string> RecentQueries { get; } = new();
        public Queue<int> LikedRecent { get; } = new();
        public HashSet<string> Known { get; } = new(StringComparer.Ordinal);
        public bool PersistedHistoryLoaded { get; set; }
        public bool OpencodeInFlight { get; set; }
        public bool OpencodeRestartPending { get; set; }
        public int OpencodeVersion { get; set; }
        public CancellationTokenSource? OpencodeCancel { get; set; }
        public Task? OpencodeCurrentTask { get; set; }
        public MusicSource? LastSources { get; set; }
        public DateTime OpencodeCooldownUntil { get; set; } = DateTime.MinValue;
        public DateTime LastAlgorithmAttemptUtc { get; set; } = DateTime.MinValue;
        public int LastAlgorithmProduced { get; set; }
    }
}
