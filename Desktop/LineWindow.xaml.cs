using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal partial class LineWindow : Window
{
    private readonly SessionSummary summary;
    private readonly IReadOnlyList<DrivingLine> sections;
    private readonly DisplayUnits display;
    private readonly DistanceUnit unit;
    private int index, pass;
    private bool wantTypical = true;
    private DrivingLine Current => sections[index];
    private LinePass Selected => wantTypical && Current.Typical != null ? Current.Typical : Current.Passes[pass];
    private Brush Accent => (Brush)FindResource("AccentBrush");
    private Brush Blue => (Brush)FindResource("ReferenceBrush");

    internal LineWindow(SessionSummary summary, RecordingReview review, int section, DisplayUnits display, DistanceUnit unit)
    {
        InitializeComponent();
        this.summary = summary;
        this.display = display;
        this.unit = unit;
        sections = review.Lines;
        MaxHeight = SystemParameters.WorkArea.Height - 16;
        MaxWidth = SystemParameters.WorkArea.Width - 16;
        Track.Text = summary.Track;
        ReferenceName.Text = summary.Reference;
        SourceInitialized += (_, _) => MainWindow.DarkCaption(this);
        ChangeSection(Enumerable.Range(0, sections.Count).First(i => sections[i].Section.Section == section));
    }

    private void ChangeSection(int target)
    {
        var previous = !wantTypical ? Selected : null;
        index = (target + sections.Count) % sections.Count;
        int same = previous?.LapTime == null ? -1 :
            Array.FindIndex(Current.Passes, p => p.Lap == previous.Lap && p.LapTime == previous.LapTime);
        pass = same >= 0 ? same : Math.Max(0, Current.BestIndex);
        zoom = 1;
        pan = default;
        var points = Current.Passes.Append(Current.Reference).SelectMany(p => p.Points).Concat(Current.Band).ToArray();
        bounds = new Rect(new Point(points.Min(p => p.X), points.Min(p => p.Y)),
            new Point(points.Max(p => p.X), points.Max(p => p.Y)));
        Refresh();
    }

    private void PrevSection(object sender, RoutedEventArgs e) => ChangeSection(index - 1);
    private void NextSection(object sender, RoutedEventArgs e) => ChangeSection(index + 1);
    private void ShowTypical(object sender, RoutedEventArgs e) { wantTypical = true; Refresh(); }
    private void ShowLap(object sender, RoutedEventArgs e) { wantTypical = false; Refresh(); }
    private void PrevLap(object sender, RoutedEventArgs e) => SelectPass((pass + Current.Passes.Length - 1) % Current.Passes.Length);
    private void NextLap(object sender, RoutedEventArgs e) => SelectPass((pass + 1) % Current.Passes.Length);
    private void BestLap(object sender, RoutedEventArgs e) => SelectPass(Current.BestIndex);

    private void SelectPass(int selected)
    {
        if (selected < 0) return;
        wantTypical = false;
        pass = selected;
        Refresh();
    }

    private void ToggleDetails(object sender, RoutedEventArgs e)
    {
        bool show = Graphs.Visibility != Visibility.Visible;
        Graphs.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Details.Content = show ? "Hide details" : "Show details";
        if (show) { DrawGraphs(); Graphs.BringIntoView(); }
    }

    private void Refresh()
    {
        var line = Current;
        var selected = Selected;
        bool typical = ReferenceEquals(selected, line.Typical);
        Location.Text = "Racing line · " + summary.Location(line.Section, unit);
        Typical.IsEnabled = line.Typical != null;
        Typical.SetResourceReference(BorderBrushProperty, typical ? "AccentBrush" : "BorderBrush");
        Single.SetResourceReference(BorderBrushProperty, typical ? "BorderBrush" : "AccentBrush");
        Count.Visibility = typical ? Visibility.Visible : Visibility.Collapsed;
        Count.Text = $"{line.Passes.Length} of {line.Section.Attempts} passes with GPS";
        LapControls.Visibility = typical ? Visibility.Collapsed : Visibility.Visible;
        Best.IsEnabled = line.BestIndex >= 0;
        Driver.Text = typical ? "Your median" : "Your line";
        string time = selected.LapTime is double t ? TimeSpan.FromMilliseconds(Math.Round(t * 1000)).ToString(@"m\:ss\.fff") : "partial";
        LapName.Text = $"Lap {selected.Lap} · {time}";
        Caption.Text = typical ? "Calculated median. The band covers the middle 80% of positions." :
            $"Recorded pass {pass + 1} of {line.Passes.Length}." +
            (line.Typical == null ? " Typical needs 3 valid passes." : pass == line.BestIndex ? " Fastest available full lap." : "");
        Changes.Children.Clear();
        string[] names = ["Braking onset", "Brake fully released", "Throttle from 10%", "Full throttle"];
        for (int j = 0; j < names.Length; j++)
        {
            string value = "—";
            if (selected.Events[j] is double a && line.Reference.Events[j] is double b)
            {
                double diff = (a - b) / (display.Imperial ? .3048 : 1);
                value = Math.Abs(diff) < .05 ? "Same point" :
                    $"{Math.Abs(diff):F1} {(display.Imperial ? "ft" : "m")} {(diff < 0 ? "earlier" : "later")}";
            }
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
            row.Children.Add(new TextBlock { Text = names[j], FontSize = 14 });
            row.Children.Add(new TextBlock { Text = value, TextAlignment = TextAlignment.Right, FontSize = 14,
                FontWeight = FontWeights.SemiBold });
            if (value == "—") row.ToolTip = "No comparable event or insufficient coverage.";
            Changes.Children.Add(row);
        }
        DrawMap();
        if (Graphs.Visibility == Visibility.Visible) DrawGraphs();
    }

    private static void Stroke(Canvas canvas, IEnumerable<Point> path, Brush brush, double width) =>
        canvas.Children.Add(new Polyline { Points = new PointCollection(path), Stroke = brush, StrokeThickness = width,
            StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });

    private static readonly Point Centre = new(227, 126);
    private Rect bounds;
    private double zoom = 1;
    private Vector pan;
    private Point drag;

    private void ZoomWheel(object sender, MouseWheelEventArgs e)
    {
        ZoomAt(zoom * Math.Pow(1.3, e.Delta / 120d), e.GetPosition(Plot));
        e.Handled = true;
    }

    private void ZoomIn(object sender, RoutedEventArgs e)
    {
        // The centre of a hairpin can be empty. Keep a point on the trace in view.
        var nearest = Selected.Points.Select(Project).MinBy(p => (p - Centre).LengthSquared);
        ZoomAt(zoom * 1.5, nearest);
    }
    private void ZoomOut(object sender, RoutedEventArgs e) => ZoomAt(zoom / 1.5, Centre);
    private void FitMap(object sender, RoutedEventArgs e) => ZoomAt(1, Centre);

    private void ZoomAt(double target, Point anchor)
    {
        target = Math.Clamp(target, 1, 24);
        pan = (anchor - Centre) + (pan - (anchor - Centre)) * (target / zoom);
        zoom = target;
        DrawMap();
    }

    private void BeginPan(object sender, MouseButtonEventArgs e)
    {
        if (zoom <= 1) return;
        drag = e.GetPosition(Plot);
        Plot.CaptureMouse();
    }

    private void EndPan(object sender, MouseButtonEventArgs e) => Plot.ReleaseMouseCapture();

    private void PanMap(object sender, MouseEventArgs e)
    {
        if (!Plot.IsMouseCaptured) return;
        var point = e.GetPosition(Plot);
        pan += point - drag;
        drag = point;
        DrawMap();
    }

    private double MapScale => zoom * Math.Min(410 / Math.Max(1, bounds.Width), 200 / Math.Max(1, bounds.Height));
    private Point Project(LinePoint p) => Centre + pan + new Vector(p.X - bounds.Left - bounds.Width / 2,
        p.Y - bounds.Top - bounds.Height / 2) * MapScale;

    private void DrawMap()
    {
        Plot.Children.Clear();
        var line = Current;
        double scale = MapScale;
        if (zoom == 1) pan = default;
        else
        {
            // A hairpin's bounding box can contain a whole viewport of empty space.
            // Apply the smallest translation that keeps a sample inside the plot.
            Vector Correction(LinePoint sample)
            {
                var p = Project(sample);
                return new Vector(Math.Clamp(p.X, 32, 422) - p.X, Math.Clamp(p.Y, 28, 210) - p.Y);
            }
            pan += Selected.Points.Select(Correction).MinBy(v => v.LengthSquared);
        }
        Minus.IsEnabled = zoom > 1;
        Plus.IsEnabled = zoom < 24;
        ScaleText.Text = $"{zoom:0.#}×";
        Plot.Cursor = zoom > 1 ? Cursors.SizeAll : Cursors.Arrow;
        if (ReferenceEquals(Selected, line.Typical))
            Plot.Children.Add(new Polygon { Points = new PointCollection(line.Band.Select(Project)), Fill = Accent, Opacity = .36 });
        Stroke(Plot, line.Reference.Points.Select(Project), Blue, 2.1);
        var trace = Selected.Points.Select(Project).ToArray();
        Stroke(Plot, trace, Accent, 2);
        var arrows = new[] { trace.Length / 10, trace.Length * 9 / 10 };
        if (zoom > 1 && !arrows.Any(i => trace[i].X is > 12 and < 442 && trace[i].Y is > 12 and < 227))
            arrows = [Enumerable.Range(3, trace.Length - 3).MinBy(i => (trace[i] - Centre).LengthSquared)];
        foreach (int index in arrows)
        {
            Point p = trace[index];
            Vector v = p - trace[index - 3];
            if (v.Length < .1) continue;
            v.Normalize();
            var n = new Vector(-v.Y, v.X);
            Stroke(Plot, [p - 8 * v + 4 * n, p, p - 8 * v - 4 * n], Accent, 2);
        }
        double unitSize = display.Imperial ? .3048 : 1;
        double metres = unitSize * new[] { 1, 2, 5, 10, 20, 50, 100, 200, 500 }
            .MinBy(m => Math.Abs(m * unitSize * scale - 48));
        double half = metres * scale / 2;
        Stroke(Plot, [new(227 - half, 235), new(227 + half, 235)], Brushes.LightGray, 1.4);
        var label = new TextBlock { Text = display.Distance(metres), TextAlignment = TextAlignment.Center, Width = 454, FontSize = 11 };
        Canvas.SetTop(label, 238);
        Plot.Children.Add(label);
    }

    private void DrawGraphs()
    {
        void Draw(Canvas canvas, Func<LinePoint, double?> value)
        {
            canvas.Children.Clear();
            foreach (int y in new[] { 6, 38, 70 })
                Stroke(canvas, [new(0, y), new(454, y)], (Brush)FindResource("OverlayRuleBrush"), 1);
            foreach (var (pass, color) in new[] { (Current.Reference, Blue), (Selected, Accent) })
            {
                if (pass.Points.Any(p => value(p) == null)) continue;
                Stroke(canvas, pass.Points.Select((p, i) => new Point(454d * i / (pass.Points.Length - 1),
                    70 - value(p)!.Value * 64)), color, 2);
            }
        }
        Draw(Brake, p => p.Brake);
        Draw(Gas, p => p.Gas);
        GraphNote.Text = $"{display.Distance(Current.Section.Start)} – {display.Distance(Current.Section.End)} · 0–100% by track position." +
            (Current.Reference.Points.Any(p => p.Gas == null) ? " No reference throttle." : "") +
            (Current.Reference.Events[0] < Current.Section.Start || Selected.Events[0] < Current.Section.Start
                ? " Braking began before the chart starts." : "");
    }
}
