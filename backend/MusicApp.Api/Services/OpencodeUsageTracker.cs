using System.Collections.Concurrent;

namespace MusicApp.Api.Services;

public sealed record OpencodeTokenUsage(
    long Input,
    long Output,
    long Reasoning,
    long CacheRead,
    long CacheWrite)
{
    public static OpencodeTokenUsage Zero { get; } = new(0, 0, 0, 0, 0);

    public long Total => Input + Output + Reasoning + CacheRead + CacheWrite;

    public OpencodeTokenUsage Add(OpencodeTokenUsage other) => new(
        Input + other.Input,
        Output + other.Output,
        Reasoning + other.Reasoning,
        CacheRead + other.CacheRead,
        CacheWrite + other.CacheWrite);
}

public sealed class OpencodeUsageTracker
{
    private readonly ConcurrentDictionary<int, OpencodeTokenUsage> _usage = new();

    public void Add(int userId, OpencodeTokenUsage usage)
    {
        if (usage.Total <= 0)
        {
            return;
        }

        _usage.AddOrUpdate(userId, usage, (_, current) => current.Add(usage));
    }

    public OpencodeTokenUsage Get(int userId)
    {
        return _usage.TryGetValue(userId, out var usage) ? usage : OpencodeTokenUsage.Zero;
    }
}
