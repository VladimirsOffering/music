namespace MusicApp.Api.Domain;

[Flags]
public enum MusicSource
{
    None = 0,
    InternetArchive = 1,
    YouTube = 2
}

public static class MusicSources
{
    public const MusicSource All = MusicSource.InternetArchive | MusicSource.YouTube;

    public static string ToId(MusicSource source) => source switch
    {
        MusicSource.InternetArchive => "internetArchive",
        MusicSource.YouTube => "youtube",
        _ => throw new ArgumentOutOfRangeException(nameof(source))
    };

    public static string ToName(MusicSource source) => source switch
    {
        MusicSource.InternetArchive => "Internet Archive",
        MusicSource.YouTube => "YouTube",
        _ => source.ToString()
    };

    public static bool TryParseId(string? value, out MusicSource source)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "internetarchive":
            case "internet-archive":
            case "ia":
            case "archive":
                source = MusicSource.InternetArchive;
                return true;
            case "youtube":
            case "yt":
                source = MusicSource.YouTube;
                return true;
            default:
                source = MusicSource.None;
                return false;
        }
    }

    public static MusicSource ParseList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return All;
        }

        var result = MusicSource.None;
        foreach (var part in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (TryParseId(part, out var source))
            {
                result |= source;
            }
        }

        return result == MusicSource.None ? All : result;
    }

    public static MusicSource ParseList(IEnumerable<string>? values)
    {
        if (values is null)
        {
            return All;
        }

        var result = MusicSource.None;
        foreach (var value in values)
        {
            if (TryParseId(value, out var source))
            {
                result |= source;
            }
        }

        return result == MusicSource.None ? All : result;
    }

    public static IReadOnlyList<string> ToIds(MusicSource sources)
    {
        var ids = new List<string>();
        if (sources.HasFlag(MusicSource.InternetArchive))
        {
            ids.Add(ToId(MusicSource.InternetArchive));
        }

        if (sources.HasFlag(MusicSource.YouTube))
        {
            ids.Add(ToId(MusicSource.YouTube));
        }

        return ids;
    }

    public static IReadOnlyList<MusicSource> Split(MusicSource sources)
    {
        var list = new List<MusicSource>();
        if (sources.HasFlag(MusicSource.InternetArchive))
        {
            list.Add(MusicSource.InternetArchive);
        }

        if (sources.HasFlag(MusicSource.YouTube))
        {
            list.Add(MusicSource.YouTube);
        }

        return list;
    }
}
