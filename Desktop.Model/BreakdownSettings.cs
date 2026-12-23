using System.Globalization;

namespace AlmostCoach.Desktop.Model;

[Flags]
public enum BreakdownField
{
    Total = 1, Entry = 2, Mid = 4, Exit = 8,
    MinimumSpeed = 16, ExitSpeed = 32
}

public sealed class BreakdownSettings(string folder)
{
    public const BreakdownField Default = BreakdownField.Total | BreakdownField.Entry | BreakdownField.Mid | BreakdownField.Exit;
    private const BreakdownField All = Default | BreakdownField.MinimumSpeed | BreakdownField.ExitSpeed;
    private readonly string path = Path.Combine(folder, "corner-breakdown.txt");

    public static bool Valid(BreakdownField fields) => fields != 0 && (fields & ~All) == 0;

    public BreakdownField Load()
    {
        try
        {
            if (!File.Exists(path)) return Default;
            // Beta 3 saved throttle selections alongside the time and speed fields.
            var names = File.ReadAllText(path).Split(',', StringSplitOptions.TrimEntries)
                .Where(name => name is not ("Throttle10" or "Throttle95"));
            if (Enum.TryParse<BreakdownField>(string.Join(",", names), out var fields) && Valid(fields))
                return fields;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Default;
    }

    public void Save(BreakdownField fields)
    {
        if (!Valid(fields)) throw new ArgumentOutOfRangeException(nameof(fields));
        Directory.CreateDirectory(folder);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, fields.ToString());
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    // Use the displayed sign so rounding to zero always produces a neutral result.
    public static int Gain(BreakdownField field, string displayed)
    {
        int sign = displayed.StartsWith('+') ? 1 : displayed.StartsWith('-') ? -1 : 0;
        return (field & Default) != 0 ? -sign : sign;
    }

    public static string Value(BreakdownField field, CornerReview? r, DisplayUnits units = default)
    {
        double? delta = field switch
        {
            BreakdownField.Total => r?.Timing?.Total,
            BreakdownField.Entry => r?.Timing?.Entry,
            BreakdownField.Mid => r?.Timing?.Mid,
            BreakdownField.Exit => r?.Timing?.Exit,
            BreakdownField.MinimumSpeed => r?.Driver.MinimumKmh - r?.Reference.MinimumKmh,
            BreakdownField.ExitSpeed => r?.Driver.ExitKmh - r?.Reference.ExitKmh,
            _ => null
        };
        if (delta is not double value || !double.IsFinite(value)) return "—";
        if ((field & Default) != 0)
            return value.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture);
        return units.SpeedDelta(value);
    }
}
