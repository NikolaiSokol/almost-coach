using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal sealed class SummaryMap : Canvas
{
    internal event Action<SectionLoss>? OpenSection;
    internal Func<SectionLoss, bool>? CanOpen { get; init; }

    private void Link(FrameworkElement item, SectionLoss section)
    {
        if (CanOpen?.Invoke(section) == false) return;
        item.Cursor = System.Windows.Input.Cursors.Hand;
        item.MouseLeftButtonUp += (_, _) => OpenSection?.Invoke(section);
    }

    private readonly SessionSummary summary;
    private readonly SectionLoss[] losses;
    private readonly Point[] points;
    private readonly Func<MapPoint, Point> screen;
    private readonly Brush accent;
    private static readonly Brush muted = new SolidColorBrush(Color.FromRgb(82, 90, 99));

    internal SummaryMap(SessionSummary summary, SectionLoss[] losses)
    {
        this.summary = summary;
        this.losses = losses;
        Width = 460;
        Height = 200;
        accent = (Brush)FindResource("AccentBrush");
        var route = summary.Route;
        double left = route.Min(p => p.X), top = route.Min(p => p.Y);
        double w = route.Max(p => p.X) - left, h = route.Max(p => p.Y) - top;
        double zoom = Math.Min((Width - 56) / Math.Max(1, w), (Height - 56) / Math.Max(1, h));
        screen = p => new Point(Width / 2 + (p.X - left - w / 2) * zoom, Height / 2 + (p.Y - top - h / 2) * zoom);
        points = route.Select(screen).ToArray();
    }

    // Fixed visual scales, independent of which sections were completed in a session.
    internal static Brush ColorFor(SummaryMode mode, double? seconds)
    {
        if (seconds is not double value) return muted;
        var green = (SolidColorBrush)Application.Current.FindResource("GainBrush");
        var red = (SolidColorBrush)Application.Current.FindResource("LossBrush");
        var amber = Colors.Gold;
        static Brush Blend(Color a, Color b, double t)
        {
            t = Math.Clamp(t, 0, 1);
            byte Mix(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
            return new SolidColorBrush(Color.FromRgb(Mix(a.R, b.R), Mix(a.G, b.G), Mix(a.B, b.B)));
        }
        if (mode == SummaryMode.Pace)
            return value < 0 ? green : value == 0 ? Brushes.White : Blend(amber, red.Color, value / .4);
        return value < .1 ? Blend(green.Color, amber, (value - .05) / .05)
            : Blend(amber, red.Color, (value - .1) / .05);
    }

    private Polyline Line(IEnumerable<Point> path, Brush brush, double width)
    {
        var line = new Polyline { Points = new PointCollection(path), Stroke = brush, StrokeThickness = width,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        Children.Add(line);
        return line;
    }

    private void Place(UIElement item, double x, double y)
    {
        SetLeft(item, x);
        SetTop(item, y);
        Children.Add(item);
    }

    internal void ShowSections(DistanceUnit unit, SummaryMode mode, SectionLoss? active = null, bool compact = false)
    {
        Children.Clear();
        Line(points, muted, 5);
        var route = summary.Route;
        Point At(double metres)
        {
            int i = 0;
            return screen(TrackMap.Interpolate(route, metres, ref i));
        }
        var visible = mode == SummaryMode.Focus ? (active == null ? losses : new[] { active }) : summary.Sections;
        foreach (var x in visible)
        {
            var path = route.Where(p => p.Metres > x.Start && p.Metres < x.End).Select(screen)
                .Prepend(At(x.Start)).Append(At(x.End)).ToArray();
            var heat = SectionHeat.For(x, mode);
            var brush = mode == SummaryMode.Focus ? accent : ColorFor(mode, heat.Seconds);
            if (compact && active == x) Line(path, Brushes.White, 17).IsHitTestVisible = false;
            var line = Line(path, brush, active == x ? 11 : 7);
            Link(line, x);
            line.Opacity = compact && CanOpen?.Invoke(x) == false ? .32 : heat.Limited ? .58 : 1;
            string spread = x.Attempts < 3 ? "Needs 3 passes" : $"{x.Spread:0.000} s";
            line.ToolTip = $"{summary.Location(x, unit)}   ·   {x.Attempts} {(x.Attempts == 1 ? "pass" : "passes")}\n" +
                $"Median vs reference   {x.Delta:+0.000;-0.000;0.000} s\n" +
                $"Typical variation   {spread}" + (heat.Limited ? "\nLimited data" : "");
            ToolTipService.SetInitialShowDelay(line, 100);
            line.MouseEnter += (_, _) => line.StrokeThickness = 11;
            line.MouseLeave += (_, _) => line.StrokeThickness = active == x ? 11 : 7;
        }
        var occupied = new List<Rect>();
        var start = points[0];
        // A wrapped GPS export can join two different lanes at the line.
        // Keep the marker at zero but read its heading just beyond that join.
        var headingStart = points.Length > 2 ? points[1] : start;
        var forward = points.Skip(1).Select(p => p - headingStart).FirstOrDefault(v => v.LengthSquared >= 9);
        if (forward.LengthSquared > 0)
        {
            forward.Normalize();
            var side = new Vector(-forward.Y, forward.X);
            Children.Add(new Polygon
            {
                Points = new PointCollection { start + 11 * forward, start - 9 * forward + 8 * side,
                    start - 5 * forward, start - 9 * forward - 8 * side },
                Fill = new SolidColorBrush(Color.FromRgb(255, 82, 82)),
                Stroke = (Brush)FindResource("BackgroundBrush"), StrokeThickness = 1.5,
                StrokeLineJoin = PenLineJoin.Round, ToolTip = "Start / finish · Driving direction"
            });
            occupied.Add(new Rect(start.X - 12, start.Y - 12, 24, 24));
        }
        if (compact || mode != SummaryMode.Focus && active == null) return;
        foreach (var x in visible)
        {
            if (active != null && x != active) continue;
            var markerBrush = mode == SummaryMode.Focus ? accent : Brushes.White;
            if (x.Marker is not double metres) continue;
            Point anchor = At(metres);
            Place(new Ellipse { Width = 10, Height = 10, Fill = Brushes.Black, Stroke = markerBrush, StrokeThickness = 3, IsHitTestVisible = false },
                anchor.X - 5, anchor.Y - 5);
            var label = new TextBlock { Text = summary.Location(x, unit), FontWeight = FontWeights.SemiBold,
                FontSize = 13, Foreground = markerBrush, Background = Background, TextWrapping = TextWrapping.NoWrap };
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double w = label.DesiredSize.Width, h = label.DesiredSize.Height;
            // Prefer a nearby free spot over printing text across another bend.
            var rect = new[] { (0,-1), (0,1), (1,0), (-1,0), (1,-1), (-1,1), (1,1), (-1,-1) }
                .Select(d => new Rect(Math.Clamp(anchor.X - w/2 + d.Item1 * (w/2 + 10), 0, Width - w),
                    Math.Clamp(anchor.Y - h/2 + d.Item2 * (h/2 + 9), 0, Height - h), w, h))
                .MinBy(r =>
                {
                    var area = Rect.Inflate(r, 5, 5);
                    return occupied.Count(area.IntersectsWith) * 10000 + points.Count(area.Contains);
                });
            occupied.Add(rect);
            Link(label, x);
            Place(label, rect.X, rect.Y);
        }
    }
}
