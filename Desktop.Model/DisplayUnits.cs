using System.Globalization;

namespace AlmostCoach.Desktop.Model;

public enum UnitPreference { Auto, Metric, Imperial }

public readonly record struct DisplayUnits(bool Imperial)
{
    public static DisplayUnits Resolve(UnitPreference preference, int? sdk) =>
        new(preference == UnitPreference.Imperial || preference == UnitPreference.Auto && sdk == 0);

    public string SpeedLabel => Imperial ? "mph" : "km/h";
    public double Speed(double kmh) => Imperial ? kmh / 1.609344 : kmh;
    public string SpeedDelta(double kmh) =>
        Speed(kmh).ToString("+0;-0;0", CultureInfo.InvariantCulture) + " " + SpeedLabel;
    public string Distance(double metres) => Imperial ? $"{metres / 0.3048:F0} ft" : $"{metres:F0} m";

    public string Feedback(FeedbackEvent item) => item.Kind switch
    {
        MatchKind.Early => Distance(Math.Abs(item.DeltaMetres!.Value)) + " early",
        MatchKind.Late => Distance(item.DeltaMetres!.Value) + " late",
        _ => FeedbackText.Format(item)
    };
}

public sealed class UnitSettings(string folder)
{
    private readonly string path = Path.Combine(folder, "units.txt");
    public UnitPreference Load()
    {
        try
        {
            if (File.Exists(path) && Enum.TryParse<UnitPreference>(File.ReadAllText(path), out var value)
                && Enum.IsDefined(value)) return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return UnitPreference.Auto;
    }

    public void Save(UnitPreference value)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(path, value.ToString());
    }
}
