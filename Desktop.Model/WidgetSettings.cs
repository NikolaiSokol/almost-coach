namespace AlmostCoach.Desktop.Model;

// The selection is a preference. Window visibility and coaching are never restored on startup.
public sealed class WidgetSettings(string folder)
{
    public const OverlayModule Default = OverlayModule.BrakingPoint;
    private static readonly OverlayModule All = Enum.GetValues<OverlayModule>()
        .Aggregate(OverlayModule.None, (mask, module) => mask | module);
    private readonly string path = Path.Combine(folder, "widgets.txt");

    public OverlayModule Load()
    {
        try
        {
            if (File.Exists(path) && Enum.TryParse<OverlayModule>(File.ReadAllText(path), out var value)
                && (value & ~All) == 0) return value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return Default;
    }

    public void Save(OverlayModule modules)
    {
        if ((modules & ~All) != 0) throw new ArgumentOutOfRangeException(nameof(modules));
        Directory.CreateDirectory(folder);
        string temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temp, modules.ToString());
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }
}
