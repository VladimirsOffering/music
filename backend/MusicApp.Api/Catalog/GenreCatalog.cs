using System.Text;

namespace MusicApp.Api.Catalog;

public sealed record GenreDefinition(
    string Slug,
    string Name,
    string YouTubeQuery,
    string[] IaTerms,
    string[] Aliases,
    string[]? YouTubeExtraQueries = null);

public static class GenreCatalog
{
    public const string OtherSlug = "other";

    public static readonly IReadOnlyList<GenreDefinition> All =
    [
        new(
            "electronic",
            "Electronic",
            "electronic music mix",
            ["electronic", "electronica", "techno"],
            ["electronic", "electronica", "electronics", "techno", "house", "deep house", "tech house", "idm", "synthwave", "synthpop", "electro", "edm", "dance", "dubstep", "drum and bass", "drum bass", "dnb", "trance", "downtempo", "chillout", "glitch", "breakbeat", "lo fi", "lofi", "folktronic", "электронная", "электроника", "техно"]),
        new(
            "rock",
            "Rock",
            "rock songs",
            ["rock", "punk rock", "indie rock"],
            ["rock", "rusrock", "indie rock", "postpunk", "post punk", "industrial", "alternative", "alternative rock", "punk", "punk rock", "hard rock", "classic rock", "garage rock", "post rock", "psychedelic", "psychedelic rock", "grunge", "shoegaze", "emo", "math rock", "prog rock", "progressive rock", "soft rock", "surf rock", "рок"]),
        new(
            "pop",
            "Pop",
            "pop music hits",
            ["pop", "synthpop", "indie pop"],
            ["pop", "ruspop", "synth pop", "synthpop", "k pop", "kpop", "indie pop", "power pop", "dream pop", "electropop", "dance pop", "поп", "попса"]),
        new(
            "hip-hop",
            "Hip-Hop",
            "hip hop rap music",
            ["hip hop", "rap", "trip hop"],
            ["hip hop", "hiphop", "rusrap", "rap", "trap", "boom bap", "grime", "drill", "phonk", "lo fi hip hop", "lofi hip hop", "хип хоп", "рэп"]),
        new(
            "rnb-soul",
            "R&B / Soul",
            "rnb soul music",
            ["rnb", "soul", "funk"],
            ["r b", "rnb", "r and b", "rhythm and blues", "soul", "neo soul", "motown", "funk", "disco", "gospel", "соул", "фанк"]),
        new(
            "jazz",
            "Jazz",
            "jazz music",
            ["jazz", "smooth jazz", "bebop"],
            ["jazz", "smooth jazz", "bebop", "bop", "swing", "big band", "jazz fusion", "fusion", "free jazz", "acid jazz", "nu jazz", "ragtime", "джаз"]),
        new(
            "classical",
            "Classical",
            "classical music",
            ["classical", "orchestral", "piano"],
            ["classical", "baroque", "romantic", "opera", "orchestral", "symphony", "chamber", "piano", "piano solo", "concerto", "choral", "medieval", "renaissance", "классика", "классическая", "оркестр"]),
        new(
            "folk-acoustic",
            "Folk / Acoustic",
            "folk acoustic songs",
            ["folk", "acoustic", "singer songwriter"],
            ["folk", "acoustic", "singer songwriter", "americana", "country", "bluegrass", "celtic", "world", "folk acoustic", "фолк", "акустика", "кантри"]),
        new(
            "ambient",
            "Ambient",
            "ambient music",
            ["ambient", "drone", "soundscape"],
            ["ambient", "drone", "soundscape", "new age", "space music", "relaxation", "meditative", "эмбиент"]),
        new(
            "metal",
            "Metal",
            "metal music",
            ["metal", "heavy metal", "death metal"],
            ["metal", "heavy metal", "death metal", "black metal", "thrash metal", "doom metal", "power metal", "metalcore", "hardcore", "grindcore", "progressive metal", "symphonic metal", "nu metal", "метал"]),
        new(
            "reggae",
            "Reggae",
            "reggae music",
            ["reggae", "dub", "ska"],
            ["reggae", "dub", "ska", "dancehall", "roots reggae", "ragga", "rocksteady", "регги"]),
        new(
            "latin",
            "Latin",
            "latin music",
            ["latin", "salsa", "bossa nova"],
            ["latin", "salsa", "bossa nova", "samba", "merengue", "bachata", "reggaeton", "cumbia", "flamenco", "tango", "mambo", "латина", "латинская"]),
        new(
            "blues",
            "Blues",
            "blues music",
            ["blues", "delta blues", "chicago blues"],
            ["blues", "delta blues", "chicago blues", "electric blues", "blues rock", "boogie woogie", "блюз"]),
        new(
            "soundtrack",
            "Soundtrack",
            "soundtrack music",
            ["soundtrack", "film score", "game music"],
            ["soundtrack", "score", "film score", "movie", "cinema", "game music", "video game", "ost", "theatrical", "musical", "incidental", "trailer", "саундтрек"]),
        new(
            "russian",
            "Русское",
            "русские хиты",
            ["русские хиты", "русский рок", "русская музыка"],
            ["russian", "rusrap", "rusrock", "ruspop", "rusestrada", "ruschanson", "русское", "русская", "русские", "русский", "русскоязычная", "русскоязычный", "russian pop", "russian rock", "russian rap", "россия"],
            ["популярные русские песни", "русский рок хиты", "русский рэп хиты", "русская поп музыка"]),
    ];

    private static readonly Dictionary<string, GenreDefinition> BySlug =
        All.ToDictionary(x => x.Slug, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string[]> NormalizedAliases =
        All.ToDictionary(
            x => x.Slug,
            x => x.Aliases.Select(Normalize).Where(a => a.Length > 0).Distinct().ToArray(),
            StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, int> Order =
        All.Select((x, index) => (x.Slug, index)).ToDictionary(x => x.Slug, x => x.index, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "with", "from", "this", "that", "you", "your", "are", "was", "were", "not", "but",
        "all", "can", "out", "off", "get", "how", "why", "who", "what", "when", "where", "will", "have", "has",
        "had", "its", "into", "over", "under", "about", "more", "most", "new", "best", "top", "music", "song",
        "songs", "track", "tracks", "album", "official", "video", "audio", "clip", "live", "mix", "remix", "feat",
        "ft", "full", "hd", "hq", "lyrics", "version", "original", "records", "record", "label", "playlist",
        "для", "как", "что", "это", "или", "его", "она", "они", "оно", "все", "всё", "уже", "без", "под", "над",
        "при", "про", "так", "там", "тут", "где", "когда", "если", "чтобы", "этот", "эта", "эти", "того", "тоже",
        "есть", "быть", "был", "была", "были", "будет", "можно", "очень", "самый", "самая", "самые", "свой",
        "своя", "свои", "нас", "вас", "них", "него", "нее", "ней", "ним", "ними", "мне", "меня", "тебя", "тебе",
        "песня", "песни", "музыка", "клип", "премьера", "трек", "треки", "альбом", "сборник", "лучшие",
        "официальный", "официальное", "видео", "слушать", "онлайн", "бесплатно"
    };

    public static GenreDefinition? Find(string? slug)
    {
        if (string.IsNullOrWhiteSpace(slug))
        {
            return null;
        }

        return BySlug.GetValueOrDefault(slug.Trim());
    }

    public static string Label(string slug)
    {
        if (slug.Equals(OtherSlug, StringComparison.OrdinalIgnoreCase))
        {
            return "Other";
        }

        return Find(slug)?.Name ?? slug;
    }

    public static bool ContainsCyrillic(params string?[] values)
    {
        foreach (var value in values)
        {
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            foreach (var ch in value)
            {
                if (ch is >= '\u0400' and <= '\u04FF')
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(value.Length);
        var pendingSpace = false;

        foreach (var ch in value.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (pendingSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                }

                builder.Append(ch);
                pendingSpace = false;
            }
            else
            {
                pendingSpace = true;
            }
        }

        return builder.ToString();
    }

    public static IReadOnlyList<string> MapGenres(IEnumerable<string> rawValues)
    {
        var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in rawValues)
        {
            var normalized = Normalize(raw);
            if (normalized.Length == 0)
            {
                continue;
            }

            foreach (var genre in All)
            {
                if (matched.Contains(genre.Slug))
                {
                    continue;
                }

                if (NormalizedAliases[genre.Slug].Any(alias => ContainsPhrase(normalized, alias)))
                {
                    matched.Add(genre.Slug);
                }
            }
        }

        return All.Where(g => matched.Contains(g.Slug)).Select(g => g.Slug).ToList();
    }

    public static IReadOnlyList<string> MapGenres(string? rawValue)
    {
        return MapGenres(string.IsNullOrWhiteSpace(rawValue) ? [] : [rawValue]);
    }

    public static IReadOnlyList<string> ResolveGenres(IEnumerable<string> rawValues, string? requiredSlug = null)
    {
        var values = rawValues.Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        if (!string.IsNullOrWhiteSpace(requiredSlug))
        {
            values.Add(requiredSlug);
        }

        var mapped = MapGenres(values)
            .Where(x => !x.Equals(OtherSlug, StringComparison.OrdinalIgnoreCase))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (mapped.Count == 0)
        {
            return [OtherSlug];
        }

        return All.Where(g => mapped.Contains(g.Slug)).Select(g => g.Slug).ToList();
    }

    public static IReadOnlyList<string> BuildTags(params string?[] texts)
    {
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var text in texts)
        {
            var normalized = Normalize(text);
            if (normalized.Length == 0)
            {
                continue;
            }

            foreach (var token in normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (token.Length < 3 || token.All(char.IsDigit) || StopWords.Contains(token))
                {
                    continue;
                }

                if (seen.Add(token))
                {
                    tags.Add(token);
                    if (tags.Count >= 12)
                    {
                        return tags;
                    }
                }
            }
        }

        return tags;
    }

    public static int GenreOrder(string slug)
    {
        return Order.TryGetValue(slug, out var index) ? index : int.MaxValue;
    }

    private static bool ContainsPhrase(string text, string phrase)
    {
        return text.Equals(phrase, StringComparison.Ordinal)
               || text.StartsWith(phrase + " ", StringComparison.Ordinal)
               || text.EndsWith(" " + phrase, StringComparison.Ordinal)
               || text.Contains(" " + phrase + " ", StringComparison.Ordinal);
    }
}
