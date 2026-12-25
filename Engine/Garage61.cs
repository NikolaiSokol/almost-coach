using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.VisualBasic.FileIO;

namespace AlmostCoach;

public static partial class Garage61
{
    [GeneratedRegex(@"^Garage 61 - (?<driver>.+?) - (?<car>.+?) - (?<track>.+) - (?<time>\d{2}\.\d{2}\.\d{3}) - (?<id>[0-9A-Z]{26})$", RegexOptions.IgnoreCase)]
    private static partial Regex ExportName();

    public static ImportedLap Read(string path, double sampleRateHz = 60)
    {
        double period = SamplePeriod(sampleRateHz);
        var samples = ReadSamples(path).ToArray();
        if (samples.Length < 2)
            throw new InvalidDataException($"{path}: at least two telemetry rows are required.");
        return new ImportedLap(new Lap(Array.AsReadOnly(samples), period), ParseClaim(path));
    }

    internal static double SamplePeriod(double sampleRateHz)
    {
        if (!double.IsFinite(sampleRateHz) || sampleRateHz <= 0 ||
            !double.IsFinite(1 / sampleRateHz))
            throw new ArgumentOutOfRangeException(nameof(sampleRateHz), "Sample rate must be finite and positive.");

        return 1 / sampleRateHz;
    }

    public static Lap ReadTelemetry(Stream stream)
    {
        using var csv = new TextFieldParser(stream);
        return new Lap(Array.AsReadOnly(ParseRows(csv, "Garage 61 CSV").ToArray()), SamplePeriod(60));
    }

    internal static IEnumerable<Sample> ReadSamples(string path)
    {
        using var csv = new TextFieldParser(path);
        foreach (var sample in ParseRows(csv, path))
            yield return sample;
    }

    private static IEnumerable<Sample> ParseRows(TextFieldParser csv, string path)
    {
        csv.SetDelimiters(",");
        csv.HasFieldsEnclosedInQuotes = true;
        var header = ReadFields() ?? [];
        int position = RequiredColumn(header, "LapDistPct", path);
        int brake = RequiredColumn(header, "Brake", path);
        // An ambiguous optional channel is unavailable. Never pick one of
        // two competing traces based on the order of columns in the file.
        int Optional(string name)
        {
            bool Matches(string h) => h.Equals(name, StringComparison.OrdinalIgnoreCase);
            int first = Array.FindIndex(header, Matches);
            return first == Array.FindLastIndex(header, Matches) ? first : -1;
        }
        int speed = Optional("Speed"), throttle = Optional("Throttle"), yaw = Optional("YawRate");
        int steering = Optional("SteeringWheelAngle");
        int lat = Optional("Lat"), lon = Optional("Lon");
        while (!csv.EndOfData)
        {
            long line = csv.LineNumber;
            var row = ReadFields()!;
            if (row.Length != header.Length)
                throw new InvalidDataException($"{path}, line {line}: expected {header.Length} fields, found {row.Length}.");
            double? Read(int index) => index >= 0 &&
                double.TryParse(row[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value) ? value : null;
            yield return new Sample(ReadFraction(row[position], "LapDistPct", path, line),
                ReadFraction(row[brake], "Brake", path, line))
            {
                SpeedMps = Read(speed) is double v && v >= 0 ? v : null,
                Throttle = Read(throttle) is double gas && gas is >= -1e-6 and <= 1.000001 ? Math.Clamp(gas, 0, 1) : null,
                YawRate = Read(yaw),
                Latitude = Read(lat) is double y && y is >= -90 and <= 90 ? y : null,
                Longitude = Read(lon) is double x && x is >= -180 and <= 180 ? x : null,
                SteeringRadians = Read(steering)
            };
        }

        string[]? ReadFields()
        {
            try { return csv.ReadFields(); }
            catch (MalformedLineException error)
            {
                throw new InvalidDataException($"{path}, line {error.LineNumber}: malformed CSV.", error);
            }
        }
    }

    private static int RequiredColumn(string[] header, string name, string path)
    {
        var matches = Enumerable.Range(0, header.Length)
            .Where(i => string.Equals(header[i], name, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length != 1)
            throw new InvalidDataException($"{path}, header: expected exactly one {name} column.");
        return matches[0];
    }

    private static double ReadFraction(string value, string column, string path, long line)
    {
        const double tolerance = 1e-6;
        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result) ||
            !double.IsFinite(result) || result < -tolerance || result > 1 + tolerance)
            throw new InvalidDataException($"{path}, line {line}: {column} must be a finite fraction between 0 and 1.");
        return Math.Clamp(result, 0, 1);
    }

    public static FilenameClaim? ParseClaim(string path)
    {
        var match = ExportName().Match(Path.GetFileNameWithoutExtension(path));
        if (!match.Success || !TimeSpan.TryParseExact(match.Groups["time"].Value,
            @"mm\.ss\.fff", CultureInfo.InvariantCulture, out var time))
            return null;

        string track = match.Groups["track"].Value.Trim();
        string? configuration = null;
        int split = track.LastIndexOf(" (", StringComparison.Ordinal);
        if (split > 0 && track.EndsWith(')'))
        {
            configuration = track[(split + 2)..^1].Trim();
            if (configuration.Length == 0)
                configuration = null;
            track = track[..split];
        }

        return new FilenameClaim(match.Groups["driver"].Value.Trim(), match.Groups["car"].Value.Trim(),
            track, configuration, time, match.Groups["id"].Value);
    }
}
