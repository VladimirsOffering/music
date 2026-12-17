using System.Text;
using System.Text.RegularExpressions;
using MusicApp.Api.Catalog;

namespace MusicApp.Api.Services;

public sealed record RecommendationCandidate(
    string Artist,
    string Title,
    IReadOnlyList<string> Genres,
    int DurationSeconds,
    string Origin,
    string Key,
    int? ExistingTrackId = null);

public static class RecommendationKeys
{
    private static readonly Regex BracketedSegment = new(
        @"\([^)]*\)|\[[^\]]*\]|\{[^}]*\}",
        RegexOptions.Compiled);

    private static readonly Regex FeatClause = new(
        @"\b(?:feat\.?|ft\.?|featuring)\b.*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex DashSeparator = new(
        @"\s+[-–—]\s+",
        RegexOptions.Compiled);

    private static readonly Regex PhraseSpaces = new(
        @"\s+",
        RegexOptions.Compiled);

    private static readonly HashSet<string> NoiseTokens = new(StringComparer.Ordinal)
    {
        "official", "video", "audio", "lyrics", "lyric", "remix", "remixes", "cover", "live",
        "slowed", "reverb", "sped", "speed", "nightcore", "bassboosted", "boosted", "8d",
        "visualizer", "hd", "hq", "4k", "1080p", "720p", "premiere", "clip", "remaster",
        "remastered", "version", "edit", "mix", "instrumental", "karaoke", "acoustic", "demo",
        "extended", "original", "full", "mv", "topic", "vevo", "prod", "upgrade", "preview",
        "официальный", "официальное", "официальная", "видео", "аудио", "клип", "премьера",
        "текст", "ремикс", "ремиксы", "кавер", "каверы", "ускоренная", "замедленная",
        "замедленный", "версия", "ремастер", "ремастеринг", "живой", "концерт"
    };

    private static readonly string[][] NoisePhrases =
    [
        ["slowed", "reverb"],
        ["slowed", "and", "reverb"],
        ["sped", "up"],
        ["speed", "up"],
        ["bass", "boosted"],
        ["official", "video"],
        ["official", "audio"],
        ["official", "music", "video"],
        ["music", "video"],
        ["lyrics", "video"],
        ["lyric", "video"],
        ["4k", "upgrade"],
        ["4k", "video"],
        ["cover", "version"],
        ["remix", "version"],
        ["премьера", "клипа"],
        ["официальный", "клип"],
        ["текст", "песни"]
    ];

    private static readonly HashSet<string> ExtensionTokens = new(StringComparer.Ordinal)
    {
        "part", "pt", "vol", "volume", "chapter", "act", "disc", "cd", "version", "edit"
    };

    private static readonly HashSet<string> ArtistSuffixTokens = new(StringComparer.Ordinal)
    {
        "topic", "vevo", "official", "records", "record", "recordings", "music", "channel",
        "tv", "label", "audio", "video", "lyrics"
    };

    public static string Create(string artist, string title)
    {
        var canonical = CanonicalTitle(artist, title);
        return canonical.Length == 0 ? "|" : canonical;
    }

    private static string CanonicalTitle(string? artist, string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var text = Prepare(title);
        text = BracketedSegment.Replace(text, " ");
        var pipeIndex = text.IndexOf('|');
        if (pipeIndex >= 0)
        {
            text = text[..pipeIndex];
        }

        text = FeatClause.Replace(text, " ");
        text = PhraseSpaces.Replace(text, " ").Trim();
        if (text.Length == 0)
        {
            return string.Empty;
        }

        var artistKey = CanonicalArtist(artist);
        var segments = DashSeparator.Split(text)
            .Select(NormalizeSegment)
            .Where(segment => segment.Length > 0)
            .ToList();
        if (segments.Count == 0)
        {
            return GenreCatalog.Normalize(text);
        }

        var artistIndex = -1;
        if (artistKey.Length > 0)
        {
            for (var index = 0; index < segments.Count; index++)
            {
                var segment = segments[index];
                if (segment == artistKey ||
                    (artistKey.Length >= 4 && segment.Contains(artistKey, StringComparison.Ordinal)) ||
                    (segment.Length >= 4 && artistKey.Contains(segment, StringComparison.Ordinal)))
                {
                    artistIndex = index;
                    break;
                }
            }
        }

        var candidates = artistIndex >= 0
            ? segments.Where((_, index) => index != artistIndex).ToList()
            : segments;
        if (candidates.Count == 0)
        {
            candidates = segments;
        }

        var chosen = candidates[^1];
        if (IsExtension(candidates))
        {
            chosen = candidates[0];
        }

        chosen = FeatClause.Replace(chosen, " ");
        chosen = NormalizeSegment(chosen);
        return chosen;
    }

    private static string CanonicalArtist(string? artist)
    {
        if (string.IsNullOrWhiteSpace(artist))
        {
            return string.Empty;
        }

        var text = Prepare(artist);
        text = BracketedSegment.Replace(text, " ");
        text = FeatClause.Replace(text, " ");
        var normalized = GenreCatalog.Normalize(text);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var changed = true;
        while (changed && tokens.Count > 0)
        {
            changed = false;
            var last = tokens[^1];
            if (ArtistSuffixTokens.Contains(last) && tokens.Count > 1)
            {
                tokens.RemoveAt(tokens.Count - 1);
                changed = true;
                continue;
            }

            foreach (var suffix in ArtistSuffixTokens)
            {
                if (last.Length > suffix.Length + 3 &&
                    last.EndsWith(suffix, StringComparison.Ordinal))
                {
                    tokens[^1] = last[..^suffix.Length];
                    changed = true;
                    break;
                }
            }
        }

        return string.Join(' ', tokens);
    }

    private static string NormalizeSegment(string segment)
    {
        var normalized = GenreCatalog.Normalize(segment);
        if (normalized.Length == 0)
        {
            return string.Empty;
        }

        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var changed = true;
        while (changed && tokens.Count > 0)
        {
            changed = false;
            foreach (var phrase in NoisePhrases)
            {
                if (tokens.Count > phrase.Length && EndsWith(tokens, phrase))
                {
                    tokens.RemoveRange(tokens.Count - phrase.Length, phrase.Length);
                    changed = true;
                    break;
                }
            }

            if (changed)
            {
                continue;
            }

            if (tokens.Count > 1 && NoiseTokens.Contains(tokens[^1]))
            {
                tokens.RemoveAt(tokens.Count - 1);
                changed = true;
            }
        }

        if (tokens.Count > 0 && tokens.All(NoiseTokens.Contains))
        {
            return string.Empty;
        }

        return string.Join(' ', tokens);
    }

    private static bool IsExtension(List<string> candidates)
    {
        if (candidates.Count < 2)
        {
            return false;
        }

        var lastTokens = candidates[^1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (lastTokens.Length == 0)
        {
            return false;
        }

        return ExtensionTokens.Contains(lastTokens[0]) ||
               lastTokens.All(token => token.All(char.IsDigit));
    }

    private static bool EndsWith(List<string> tokens, string[] phrase)
    {
        var start = tokens.Count - phrase.Length;
        for (var index = 0; index < phrase.Length; index++)
        {
            if (!string.Equals(tokens[start + index], phrase[index], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string Prepare(string value)
    {
        return PhraseSpaces.Replace(
                value.Normalize(NormalizationForm.FormKC).ToLowerInvariant().Replace('ё', 'е'),
                " ")
            .Trim();
    }
}
