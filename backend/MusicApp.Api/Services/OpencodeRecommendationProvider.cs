using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicApp.Api.Services;

public sealed record OpencodeGenerationResult(
    IReadOnlyList<RecommendationCandidate> Candidates,
    OpencodeTokenUsage Usage);

public sealed record OpencodeQueryGenerationResult(
    IReadOnlyList<string> Queries,
    OpencodeTokenUsage Usage);

public sealed partial class OpencodeRecommendationProvider
{
    public const int MaxExtraPromptLength = 300;

    private const string QueryTaskPrompt = """
        Ты музыкальный рекомендательный агент. Придумай {{count}} коротких поисковых запросов для музыкального каталога (YouTube и Internet Archive).
        Запросы могут описывать жанр, настроение, эпоху, похожих исполнителей или конкретных исполнителей и песни. Поиск и проверка треков выполняются отдельным кодом, поэтому не нужно перечислять треки списком.
        Составь подборку по вкусу пользователя: примерно 60-70% запросов про популярные треки, близкие к любимым жанрам и исполнителям, и 30-40% свежих, но похожих по духу.
        Не повторяй запросы.
        Вкус пользователя:
        {{taste}}
        {{excluded}}
        """;

    private const string OutputContract = """
        Ответь строго одним JSON-массивом строк без Markdown, без пояснений и без комментариев. Пример:
        ["запрос 1", "запрос 2", "запрос 3"]
        """;

    private readonly ILogger<OpencodeRecommendationProvider> _logger;
    private readonly string? _executablePath;
    private readonly int _timeoutSeconds;

    public OpencodeRecommendationProvider(
        IConfiguration configuration,
        ILogger<OpencodeRecommendationProvider> logger)
    {
        _logger = logger;
        _timeoutSeconds = int.TryParse(configuration["Recommendation:OpencodeTimeoutSeconds"], out var timeout) && timeout > 0
            ? timeout
            : 90;
        _executablePath = FindExecutable(configuration["Recommendation:OpencodePath"]);
    }

    public bool IsAvailable => _executablePath is not null;

    public async Task<OpencodeQueryGenerationResult> GenerateQueriesAsync(
        string tasteSummary,
        IReadOnlyList<string> excludedQueries,
        int count,
        string? extraPrompt,
        CancellationToken cancellationToken)
    {
        if (_executablePath is null || count <= 0)
        {
            return new OpencodeQueryGenerationResult([], OpencodeTokenUsage.Zero);
        }

        var workDirectory = Path.Combine(Path.GetTempPath(), "Volna", "opencode-work");
        Directory.CreateDirectory(workDirectory);

        var startInfo = new ProcessStartInfo
        {
            FileName = _executablePath,
            WorkingDirectory = workDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--pure");
        startInfo.ArgumentList.Add("--format");
        startInfo.ArgumentList.Add("json");
        startInfo.ArgumentList.Add(BuildQueryPrompt(tasteSummary, excludedQueries, count, extraPrompt));

        using var process = Process.Start(startInfo)
                           ?? throw new InvalidOperationException("Не удалось запустить opencode.");
        var standardOutput = process.StandardOutput.ReadToEndAsync();
        var standardError = process.StandardError.ReadToEndAsync();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_timeoutSeconds));
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
            {
                _logger.LogDebug(ex, "Failed to kill opencode process after timeout");
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }

            throw new TimeoutException("opencode не ответил вовремя.");
        }

        var output = await standardOutput;
        var error = await standardError;
        if (process.ExitCode != 0)
        {
            _logger.LogWarning("opencode exited with code {ExitCode}: {Error}", process.ExitCode, Truncate(error, 500));
            throw new InvalidOperationException("opencode завершился с ошибкой.");
        }

        return ParseQueryPlanOutput(output, count);
    }

    public static OpencodeQueryGenerationResult ParseQueryPlanOutput(string output, int count)
    {
        var text = new StringBuilder();
        var usage = CollectEvents(output, text, out var cleanOutput);
        var queries = ParseQueries(text.ToString(), count);
        if (queries.Count == 0)
        {
            queries = ParseQueries(cleanOutput, count);
        }

        return new OpencodeQueryGenerationResult(queries, usage);
    }

    public static OpencodeGenerationResult ParseOutput(string output, int count)
    {
        var text = new StringBuilder();
        var usage = CollectEvents(output, text, out var cleanOutput);
        var candidates = ParseCandidates(text.ToString(), count);
        if (candidates.Count == 0)
        {
            candidates = ParseCandidates(cleanOutput, count);
        }

        return new OpencodeGenerationResult(candidates, usage);
    }

    private static OpencodeTokenUsage CollectEvents(string output, StringBuilder text, out string cleanOutput)
    {
        var usage = OpencodeTokenUsage.Zero;
        cleanOutput = AnsiEscape().Replace(output, string.Empty);

        foreach (var rawLine in cleanOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || (line[0] != '{' && line[0] != '['))
            {
                continue;
            }

            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                usage = usage.Add(ExtractUsage(root));
                CollectText(root, text);
            }
            catch (JsonException)
            {
            }
        }

        return usage;
    }

    private static IReadOnlyList<string> ParseQueries(string text, int count)
    {
        if (count <= 0 || string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var clean = AnsiEscape().Replace(text, string.Empty);
        var start = clean.IndexOf('[');
        while (start >= 0)
        {
            var end = FindMatchingBracket(clean, start);
            if (end > start)
            {
                var parsed = TryParseQueryArray(clean.Substring(start, end - start + 1), count);
                if (parsed.Count > 0)
                {
                    return parsed;
                }
            }

            start = clean.IndexOf('[', start + 1);
        }

        return [];
    }

    private static IReadOnlyList<string> TryParseQueryArray(string json, int count)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                string? query;
                if (item.ValueKind == JsonValueKind.String)
                {
                    query = item.GetString();
                }
                else if (item.ValueKind == JsonValueKind.Object)
                {
                    query = ReadString(item, "query") ?? ReadString(item, "text") ?? ReadString(item, "prompt");
                }
                else
                {
                    continue;
                }

                if (string.IsNullOrWhiteSpace(query))
                {
                    continue;
                }

                var normalized = string.Join(" ", query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim();
                if (normalized.Length < 2 || normalized.Length > 160 || !seen.Add(normalized))
                {
                    continue;
                }

                result.Add(normalized);
                if (result.Count >= count)
                {
                    break;
                }
            }

            return result;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static OpencodeTokenUsage ExtractUsage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return OpencodeTokenUsage.Zero;
        }

        var eventType = ReadString(root, "type");
        var part = FindPart(root);
        var partType = part is { } partValue ? ReadString(partValue, "type") : null;
        var isStepFinish =
            string.Equals(eventType, "step_finish", StringComparison.Ordinal) ||
            string.Equals(eventType, "step-finish", StringComparison.Ordinal) ||
            string.Equals(partType, "step-finish", StringComparison.Ordinal) ||
            string.Equals(partType, "step_finish", StringComparison.Ordinal);
        if (!isStepFinish)
        {
            return OpencodeTokenUsage.Zero;
        }

        JsonElement tokens;
        if (part is { } partObject && TryGetObject(partObject, "tokens", out var partTokens))
        {
            tokens = partTokens;
        }
        else if (TryGetObject(root, "tokens", out var rootTokens))
        {
            tokens = rootTokens;
        }
        else
        {
            return OpencodeTokenUsage.Zero;
        }

        TryGetObject(tokens, "cache", out var cache);
        var input = ReadLong(tokens, "input");
        var output = ReadLong(tokens, "output");
        var reasoning = ReadLong(tokens, "reasoning");
        var cacheRead = cache.ValueKind == JsonValueKind.Object ? ReadLong(cache, "read") : ReadLong(tokens, "cacheRead");
        var cacheWrite = cache.ValueKind == JsonValueKind.Object ? ReadLong(cache, "write") : ReadLong(tokens, "cacheWrite");

        return new OpencodeTokenUsage(input, output, reasoning, cacheRead, cacheWrite);
    }

    private static void CollectText(JsonElement root, StringBuilder builder)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var rootType = ReadString(root, "type");
        var part = FindPart(root);
        if (part is not { } partValue)
        {
            if (string.Equals(rootType, "text", StringComparison.Ordinal) &&
                root.TryGetProperty("text", out var rootText) &&
                rootText.ValueKind == JsonValueKind.String)
            {
                builder.Append(rootText.GetString());
            }

            return;
        }

        var partType = ReadString(partValue, "type");
        if ((string.Equals(partType, "text", StringComparison.Ordinal) ||
             string.Equals(rootType, "text", StringComparison.Ordinal)) &&
            partValue.TryGetProperty("text", out var partText) &&
            partText.ValueKind == JsonValueKind.String)
        {
            builder.Append(partText.GetString());
        }
    }

    private static JsonElement? FindPart(JsonElement root)
    {
        if (TryGetObject(root, "part", out var part))
        {
            return part;
        }

        if (TryGetObject(root, "properties", out var properties) &&
            TryGetObject(properties, "part", out var nestedPart))
        {
            return nestedPart;
        }

        return null;
    }

    private static JsonElement? TryGetObject(JsonElement element, string propertyName)
    {
        if (TryGetObject(element, propertyName, out var value))
        {
            return value;
        }

        return null;
    }

    private static bool TryGetObject(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty(propertyName, out value) &&
            value.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        value = default;
        return false;
    }

    private static long ReadLong(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) || value.ValueKind != JsonValueKind.Number)
        {
            return 0;
        }

        if (value.TryGetInt64(out var integer))
        {
            return Math.Max(0, integer);
        }

        if (value.TryGetDouble(out var number) && double.IsFinite(number))
        {
            return Math.Max(0, (long)Math.Round(number));
        }

        return 0;
    }

    public static string BuildQueryPrompt(
        string tasteSummary,
        IReadOnlyList<string> excludedQueries,
        int count,
        string? extraPrompt)
    {
        var excludedBlock = excludedQueries.Count > 0
            ? "Не повторяй эти запросы: " + string.Join("; ", excludedQueries.Take(60))
            : string.Empty;
        var basePrompt = QueryTaskPrompt
            .Replace("{{count}}", count.ToString(), StringComparison.Ordinal)
            .Replace("{{taste}}", tasteSummary, StringComparison.Ordinal)
            .Replace("{{excluded}}", excludedBlock, StringComparison.Ordinal)
            .TrimEnd();

        var builder = new StringBuilder(basePrompt);
        builder.AppendLine();
        builder.AppendLine();

        var extra = extraPrompt?.Trim();
        if (!string.IsNullOrWhiteSpace(extra))
        {
            if (extra.Length > MaxExtraPromptLength)
            {
                extra = extra[..MaxExtraPromptLength];
            }

            builder.AppendLine("Дополнительные пожелания пользователя (обязательны к учёту: подборка должна в первую очередь соответствовать им, не предлагай треки, которые им противоречат):");
            builder.AppendLine(extra);
            builder.AppendLine();
        }

        builder.AppendLine(OutputContract.TrimEnd());
        return builder.ToString();
    }

    private static IReadOnlyList<RecommendationCandidate> ParseCandidates(string output, int count)
    {
        var clean = AnsiEscape().Replace(output, string.Empty);
        var start = clean.IndexOf('[');
        while (start >= 0)
        {
            var end = FindMatchingBracket(clean, start);
            if (end > start)
            {
                var parsed = TryParseArray(clean.Substring(start, end - start + 1), count);
                if (parsed.Count > 0)
                {
                    return parsed;
                }
            }

            start = clean.IndexOf('[', start + 1);
        }

        return [];
    }

    private static IReadOnlyList<RecommendationCandidate> TryParseArray(string json, int count)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var result = new List<RecommendationCandidate>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var artist = ReadString(item, "artist");
                var title = ReadString(item, "title");
                if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(title))
                {
                    continue;
                }

                var key = RecommendationKeys.Create(artist, title);
                if (key == "|" || !seen.Add(key))
                {
                    continue;
                }

                var genre = ReadString(item, "genre");
                var genres = string.IsNullOrWhiteSpace(genre) ? Array.Empty<string>() : new[] { genre.Trim() };
                result.Add(new RecommendationCandidate(
                    artist.Trim(),
                    title.Trim(),
                    genres,
                    0,
                    "opencode",
                    key));

                if (result.Count >= count)
                {
                    break;
                }
            }

            return result;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string? ReadString(JsonElement element, string propertyName)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (!property.Name.Equals(propertyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }

            if (property.Value.ValueKind == JsonValueKind.Array)
            {
                var first = property.Value.EnumerateArray()
                    .Select(item => item.ValueKind == JsonValueKind.String ? item.GetString() : null)
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
                return first;
            }
        }

        return null;
    }

    private static int FindMatchingBracket(string text, int start)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var index = start; index < text.Length; index++)
        {
            var ch = text[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (ch == '"')
            {
                inString = true;
            }
            else if (ch == '[')
            {
                depth++;
            }
            else if (ch == ']')
            {
                depth--;
                if (depth == 0)
                {
                    return index;
                }
            }
        }

        return -1;
    }

    private static string? FindExecutable(string? configuredPath)
    {
        if (IsExecutable(configuredPath))
        {
            return configuredPath;
        }

        var configured = Environment.GetEnvironmentVariable("OPENCODE_PATH");
        if (IsExecutable(configured))
        {
            return configured;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsWindows())
        {
            var npmDirectory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "npm",
                "node_modules",
                "opencode-ai",
                "bin",
                "opencode.exe");
            if (IsExecutable(npmDirectory))
            {
                return npmDirectory;
            }
        }
        else
        {
            var commonCandidates = new[]
            {
                Path.Combine(home, ".opencode", "bin", "opencode"),
                Path.Combine(home, ".local", "bin", "opencode"),
                "/usr/local/bin/opencode",
                "/usr/bin/opencode"
            };
            foreach (var candidate in commonCandidates)
            {
                if (IsExecutable(candidate))
                {
                    return candidate;
                }
            }
        }

        var executableNames = OperatingSystem.IsWindows()
            ? new[] { "opencode.exe" }
            : new[] { "opencode" };
        var pathDirectories = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (var directory in pathDirectories)
        {
            var trimmed = directory.Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                continue;
            }

            foreach (var name in executableNames)
            {
                var candidate = Path.Combine(trimmed, name);
                if (IsExecutable(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static bool IsExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return true;
        }
    }

    private static string Truncate(string value, int maxLength)
    {
        return value.Length <= maxLength ? value : value[..maxLength];
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex AnsiEscape();
}
