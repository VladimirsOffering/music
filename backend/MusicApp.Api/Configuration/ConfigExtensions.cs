using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace MusicApp.Api.Configuration;

public static class ConfigExtensions
{
    public static int GetInt(this IConfiguration configuration, string key, int fallback)
    {
        var value = configuration[key];
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;
    }

    public static double GetDouble(this IConfiguration configuration, string key, double fallback)
    {
        var value = configuration[key];
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : fallback;
    }

    public static bool GetBool(this IConfiguration configuration, string key, bool fallback)
    {
        var value = configuration[key];
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        return value.Trim().ToLowerInvariant() switch
        {
            "true" or "1" or "yes" or "on" => true,
            "false" or "0" or "no" or "off" => false,
            _ => fallback
        };
    }

    public static string[] GetStringArray(this IConfiguration configuration, string key, string[] fallback)
    {
        var values = configuration.GetSection(key)
            .GetChildren()
            .Select(child => child.Value?.Trim())
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .ToArray();
        return values.Length > 0 ? values : fallback;
    }
}
