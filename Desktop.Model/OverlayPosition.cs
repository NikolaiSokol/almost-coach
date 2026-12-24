using System.Text.Json;
using System.Text.Json.Serialization;

namespace AlmostCoach.Desktop.Model;

public readonly record struct DesktopPoint(int X, int Y);

public readonly record struct WorkArea(int Left, int Top, int Width, int Height);

public sealed record OverlayPosition(string Monitor, double Horizontal, double Vertical)
{
    public double Scale { get; init; } = 1;

    [JsonIgnore]
    public bool IsValid => !string.IsNullOrWhiteSpace(Monitor) &&
        Horizontal is >= 0 and <= 1 && Vertical is >= 0 and <= 1 && Scale is >= .85 and <= 2;

    public static OverlayPosition Capture(string monitor, WorkArea work, int width, int height, DesktopPoint point) =>
        new(monitor,
            Fraction((double)point.X - work.Left, Available(work.Width, width)),
            Fraction((double)point.Y - work.Top, Available(work.Height, height)));

    public static DesktopPoint Restore(OverlayPosition? position, string monitor, WorkArea work,
        int width, int height, int defaultInset)
    {
        int dx = Available(work.Width, width);
        int dy = Available(work.Height, height);
        if (position?.IsValid != true || !StringComparer.OrdinalIgnoreCase.Equals(position.Monitor, monitor))
            return new(work.Left + Math.Max(0, dx - defaultInset), work.Top + Math.Min(dy, defaultInset));
        return new(work.Left + (int)Math.Round(dx * position.Horizontal),
            work.Top + (int)Math.Round(dy * position.Vertical));
    }

    public static DesktopPoint? FindAdjacent(WorkArea work, WorkArea neighbour, int width, int height, int gap,
        IReadOnlyList<WorkArea>? occupied = null)
    {
        int right = work.Left + work.Width;
        int bottom = work.Top + work.Height;
        if (width > work.Width || height > work.Height)
            return null;

        int alignX = Math.Clamp(neighbour.Left, work.Left, right - width);
        int alignY = Math.Clamp(neighbour.Top, work.Top, bottom - height);
        var candidates = new DesktopPoint[]
        {
            new(alignX, neighbour.Top + neighbour.Height + gap),
            new(alignX, neighbour.Top - height - gap),
            new(neighbour.Left - width - gap, alignY),
            new(neighbour.Left + neighbour.Width + gap, alignY)
        };
        var blocked = (occupied ?? []).Append(neighbour).Distinct().ToArray();
        bool Fits(DesktopPoint point) =>
            point.X >= work.Left && point.X + width <= right && point.Y >= work.Top && point.Y + height <= bottom &&
            blocked.All(area => point.X + width <= area.Left || point.X >= area.Left + area.Width ||
                                point.Y + height <= area.Top || point.Y >= area.Top + area.Height);
        foreach (var point in candidates)
            if (Fits(point)) return point;

        // A free rectangle can always slide up and left until it reaches an edge.
        // Try those corners before falling back to another monitor.
        var xs = blocked.Select(a => a.Left + a.Width).Prepend(work.Left).Distinct().ToArray();
        var ys = blocked.Select(a => a.Top + a.Height).Prepend(work.Top).Distinct().ToArray();
        foreach (int padding in new[] { gap, 0 })
            foreach (int y in ys)
                foreach (int x in xs)
                {
                    var point = new DesktopPoint(x + padding, y + padding);
                    if (Fits(point)) return point;
                }
        return null;
    }

    private static int Available(int span, int size) => Math.Max(0, span - size);

    private static double Fraction(double offset, int available) =>
        available == 0 ? 0 : Math.Clamp(offset / available, 0, 1);
}

public sealed class OverlayPositionStore(string path)
{
    public OverlayPosition? Load()
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length > 4096)
                return null;
            var position = JsonSerializer.Deserialize<OverlayPosition>(file);
            return position?.IsValid == true ? position : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    public bool Save(OverlayPosition position)
    {
        if (!position.IsValid)
            return false;

        string? temp = null;
        try
        {
            string directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(directory);
            temp = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
            using (var file = File.Create(temp))
                JsonSerializer.Serialize(file, position);
            File.Move(temp, path, overwrite: true);
            temp = null;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
