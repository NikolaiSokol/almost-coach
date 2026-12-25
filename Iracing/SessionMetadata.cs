using System.Globalization;
using System.Text;
using AlmostCoach;

namespace AlmostCoach.Iracing;

internal static class SessionMetadata
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static LiveSession Parse(byte[] bytes)
    {
        int end = Array.IndexOf(bytes, (byte)0);
        if (end < 0) end = bytes.Length;
        string yaml;
        try { yaml = StrictUtf8.GetString(bytes, 0, end); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            yaml = Encoding.GetEncoding(1252).GetString(bytes, 0, end);
        }
        return Parse(yaml);
    }

    internal static LiveSession Parse(string yaml)
    {
        var lines = yaml.TrimStart('\uFEFF').Replace("\r", "").Split('\n');
        var weekend = ReadSection(lines, "WeekendInfo");
        var drivers = ReadSection(lines, "DriverInfo");
        string trackName = weekend.GetValueOrDefault("TrackDisplayName") ?? "";
        string? configuration = weekend.GetValueOrDefault("TrackConfigName");
        // The SDK leaves TrackConfigName blank for Monza Grand Prix. TrackName still
        // identifies its documented monza/full layout independently of the reference.
        if (configuration == "" &&
            string.Equals(trackName, "Autodromo Nazionale Monza", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(weekend.GetValueOrDefault("TrackName"), "monza full", StringComparison.OrdinalIgnoreCase))
            configuration = "Grand Prix";
        var track = new Layout(trackName, configuration ?? "");
        int driverIndex = Integer(drivers.GetValueOrDefault("DriverCarIdx"), -1);
        return new LiveSession(track, Length(weekend.GetValueOrDefault("TrackLength")) ?? double.NaN,
            Length(weekend.GetValueOrDefault("TrackLengthOfficial")),
            ReadCar(lines, driverIndex, drivers.GetValueOrDefault("DriverCarScreenName")),
            // Zero is meaningful for solo practice. Unknown IDs must not
            // authorize the Active Reset heuristic.
            Integer(weekend.GetValueOrDefault("SessionID"), -1),
            Integer(weekend.GetValueOrDefault("SubSessionID"), -1));
    }

    private static Dictionary<string, string?> ReadSection(string[] lines, string name)
    {
        var data = new Dictionary<string, string?>(StringComparer.Ordinal);
        string header = name + ":";
        int start = Array.IndexOf(lines, header);
        if (start != Array.LastIndexOf(lines, header)) return data;
        int? indent = null;
        for (int i = start + 1; start >= 0 && i < lines.Length; i++)
        {
            string keyValue = lines[i].Trim();
            if (keyValue.Length == 0 || keyValue.StartsWith('#'))
                continue;
            int current = lines[i].Length - lines[i].TrimStart().Length;
            if (current == 0)
                break;
            indent ??= current;
            int separator = keyValue.IndexOf(':');
            if (current == indent && separator > 0 && !keyValue.StartsWith("- "))
            {
                string key = keyValue[..separator];
                // Duplicate keys are ambiguous. Keep the field unusable.
                if (!data.TryAdd(key, Scalar(keyValue[(separator + 1)..])))
                    data[key] = null;
            }
        }
        return data;
    }

    private static string? ReadCar(string[] lines, int playerIndex, string? fallback)
    {
        int start = Array.IndexOf(lines, "DriverInfo:");
        if (start < 0 || playerIndex < 0)
            return fallback;
        bool inDrivers = false;
        int index = -1;
        string? car = null;
        for (int i = start + 1; i < lines.Length; i++)
        {
            string field = lines[i].Trim();
            if (field.Length == 0 || field.StartsWith('#'))
                continue;
            if (!char.IsWhiteSpace(lines[i][0]))
                break;
            if (field == "Drivers:")
            {
                inDrivers = true;
                continue;
            }
            if (!inDrivers)
                continue;
            if (field.StartsWith("- ", StringComparison.Ordinal))
            {
                if (index == playerIndex && car is not null)
                    return car;
                index = -1;
                car = null;
                field = field[2..];
            }
            if (field.StartsWith("CarIdx:", StringComparison.Ordinal))
                index = Integer(Scalar(field[7..]), -1);
            if (field.StartsWith("CarScreenName:", StringComparison.Ordinal))
                car = Scalar(field[14..]);
        }

        return index == playerIndex && !string.IsNullOrWhiteSpace(car) ? car : fallback;
    }

    private static string Scalar(string text)
    {
        text = text.Trim();
        if (text.Length >= 2 && text[0] == '\'' && text[^1] == '\'')
            return text[1..^1].Replace("''", "'");
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            return text[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        return text.Split(" #", 2)[0].Trim();
    }

    private static int Integer(string? value, int fallback) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result) ? result : fallback;

    private static double? Length(string? value)
    {
        if (value is null)
            return null;
        var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            return null;
        double scale = parts[1] switch { "m" => 1, "km" => 1000, "mi" => 1609.344, _ => double.NaN };
        double metres = number * scale;
        return double.IsFinite(metres) && metres > 0 ? metres : null;
    }
}
