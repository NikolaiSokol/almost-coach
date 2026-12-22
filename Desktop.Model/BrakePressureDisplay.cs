using System.Globalization;

namespace AlmostCoach.Desktop.Model;

public sealed record BrakePressureDisplay(string Driver, string Reference, bool Available)
{
    public static BrakePressureDisplay From(BrakePressure? pressure) => pressure is { } pair
        ? new(Format(pair.DriverPeak), Format(pair.ReferencePeak), true)
        : new("—", "—", false);

    private static string Format(double value) =>
        Math.Round((decimal)value * 100, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "%";
}
