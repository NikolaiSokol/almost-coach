using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

// The model resamples both passes at the same track distances. One index drives
// the map, both graphs and their numeric readouts, even at high map zoom.
internal sealed class ReviewPlots : Grid
{
    private readonly Brush lime, blue, muted, rule, surface;
    private readonly Surface map, brake, gas, axis;
    private readonly Button minus, plus, fit;
    private readonly TextBlock driver = Label(), position = Label(), status = Label();
    private readonly TextBlock[] values = [Label(), Label(), Label(), Label()];
    private DrivingLine? line;
    private LinePass selected = null!;
    private DisplayUnits units;
    private int index, marker = -1;
    private bool beforeSection;
    private Rect bounds;
    private double zoom = 1;
    private Vector pan;
    private Point grab;
    private bool dragging;

    internal bool Pinned { get; private set; }
    internal event Action? PinChanged;

    private sealed class Surface(string name, Action<DrawingContext> draw) : FrameworkElement
    {
        protected override void OnInitialized(EventArgs e)
        {
            base.OnInitialized(e);
            AutomationProperties.SetName(this, name);
        }

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
            if (ActualWidth > 56 && ActualHeight > 14) draw(dc);
        }
    }

    private static TextBlock Label(string text = "", double size = 13) => new()
    {
        Text = text, FontSize = size, FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center
    };

    public ReviewPlots()
    {
        lime = (Brush)FindResource("AccentBrush");
        blue = (Brush)FindResource("ReferenceBrush");
        muted = (Brush)FindResource("OverlayMutedBrush");
        rule = (Brush)FindResource("OverlayRuleBrush");
        surface = (Brush)FindResource("ReviewTile");
        MinHeight = 285;

        ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
        ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star) });
        RowDefinitions.Add(new() { Height = GridLength.Auto });
        RowDefinitions.Add(new());
        var legend = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        SetColumnSpan(legend, 2);
        Children.Add(legend);
        status.Foreground = muted;
        status.FontWeight = FontWeights.Normal;
        position.Margin = new Thickness(7, 0, 0, 0);
        driver.Margin = new Thickness(0, 0, 18, 0);
        legend.Children.Add(LegendKey(driver, lime));
        legend.Children.Add(LegendKey(Label("Reference"), blue));
        legend.Children.Add(new StackPanel { HorizontalAlignment = HorizontalAlignment.Right,
            Orientation = Orientation.Horizontal, Children = { status, position } });

        var left = Card(0);
        minus = ZoomButton("−", "Zoom out", () => Zoom(zoom / 1.5, Centre));
        plus = ZoomButton("+", "Zoom in", () => Zoom(zoom * 1.5, ZoomAnchor()));
        fit = ZoomButton("Fit", "Fit entire line", () => Zoom(1, Centre));
        Add(left, Header("Racing line", minus, plus, fit), 0, true);
        map = Plot("Racing line", PaintMap);
        Add(left, map, 1, false);
        map.MouseWheel += (_, e) =>
        {
            Zoom(zoom * Math.Pow(1.3, e.Delta / 120d), e.GetPosition(map));
            e.Handled = true;
        };

        var right = Card(1);
        brake = Plot("Brake by track position", dc => PaintGraph(dc, false));
        gas = Plot("Throttle by track position", dc => PaintGraph(dc, true));
        Add(right, Header("Brake", LegendKey(values[0], lime), LegendKey(values[1], blue)), 0, true);
        Add(right, brake, 1, false);
        Add(right, Header("Throttle", LegendKey(values[2], lime), LegendKey(values[3], blue)), 2, true);
        Add(right, gas, 3, false);
        axis = new Surface("Distance", dc => { if (line != null) PaintAxis(dc); }) { Height = 18 };
        Add(right, axis, 4, true);
        values[0].Margin = values[2].Margin = new Thickness(0, 0, 12, 0);
        foreach (var value in values)
        {
            value.FontSize = 15;
            value.MinWidth = 57;
        }
    }

    private static void Add(Grid panel, FrameworkElement child, int row, bool auto)
    {
        panel.RowDefinitions.Add(new() { Height = auto ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
        SetRow(child, row);
        panel.Children.Add(child);
    }

    private Grid Card(int column)
    {
        var content = new Grid();
        var frame = new Border
        {
            Background = surface, Padding = new Thickness(14, 12, 14, 10), Child = content, CornerRadius = new(9),
            Margin = column == 0 ? new Thickness(0, 0, 6, 0) : new Thickness(6, 0, 0, 0)
        };
        SetColumn(frame, column);
        SetRow(frame, 1);
        Children.Add(frame);
        return content;
    }

    private StackPanel LegendKey(TextBlock text, Brush color) => new()
    {
        Orientation = Orientation.Horizontal,
        Children = { new Border { Background = color, Width = 9, Height = 9, CornerRadius = new(color == lime ? 5 : 1),
            Margin = new Thickness(0, 0, 6, 0) }, text }
    };

    private static DockPanel Header(string title, params FrameworkElement[] items)
    {
        var row = new DockPanel();
        row.Children.Add(Label(title, 15));
        var tools = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var item in items) tools.Children.Add(item);
        row.Children.Add(tools);
        return row;
    }

    private Button ZoomButton(string glyph, string tip, Action action)
    {
        var b = new Button
        {
            Content = glyph, FontSize = glyph == "Fit" ? 13 : 16, Background = surface, BorderBrush = rule,
            MinWidth = 29, Height = 28, Padding = new Thickness(7, 0, 7, 0), Margin = new Thickness(4, 0, 0, 0), ToolTip = tip
        };
        AutomationProperties.SetName(b, tip);
        b.Click += (_, _) => action();
        return b;
    }

    private Surface Plot(string name, Action<DrawingContext> paint)
    {
        var plot = new Surface(name, dc => { if (line != null) paint(dc); })
        {
            ClipToBounds = true, Cursor = Cursors.Cross, Focusable = true
        };
        plot.MouseLeftButtonDown += Begin;
        plot.MouseLeftButtonUp += End;
        plot.MouseMove += Move;
        plot.KeyDown += HandleKey;
        return plot;
    }

    private void SetPin(bool pin)
    {
        if (pin == Pinned) return;
        Pinned = pin;
        PinChanged?.Invoke();
    }

    private int Last => selected.Points.Length - 1;
    private double At(double fraction) => line!.Section.Start + fraction * (line.Section.End - line.Section.Start);
    private double Fraction(double metres) => (metres - line!.Section.Start) / (line.Section.End - line.Section.Start);
    private bool Typical => ReferenceEquals(selected, line!.Typical);

    internal void Present(DrivingLine target, LinePass pass, DisplayUnits display)
    {
        bool changed = !ReferenceEquals(target, line);
        line = target;
        selected = pass;
        units = display;
        driver.Text = Typical ? "Your median" : $"You · Lap {pass.Lap}";
        if (changed)
        {
            marker = -1;
            beforeSection = false;
            SetPin(false);
            index = Last / 2;
            zoom = 1;
            pan = default;
            bounds = Rect.Empty;
            foreach (var point in target.Passes.Append(target.Reference).SelectMany(p => p.Points).Concat(target.Band))
                bounds.Union(new Point(point.X, point.Y));
        }
        if (marker >= 0 && pass.Events[marker] == null) { marker = -1; beforeSection = false; }
        axis.InvalidateVisual();
        Refresh();
    }

    internal void Locate(int eventIndex)
    {
        if (line == null) return;
        marker = -1;
        beforeSection = false;
        if (eventIndex is >= 0 and < 4 && selected.Events[eventIndex] != null &&
            line.Reference.Events[eventIndex] is double metres)
        {
            marker = eventIndex;
            SetPin(false);
            zoom = 1;
            pan = default;
            // Onset can precede the sampled section. Never invent a first-point measurement.
            beforeSection = metres < line.Section.Start;
            index = beforeSection ? Last / 2 : Math.Clamp((int)Math.Round(Fraction(metres) * Last), 0, Last);
        }
        Refresh();
    }

    private void Refresh()
    {
        minus.IsEnabled = fit.IsEnabled = zoom > 1;
        plus.IsEnabled = zoom < 24;
        status.Text = beforeSection ? "" : Pinned ? "Pinned" : "Track position";
        double distance = At((double)index / Last);
        position.Text = beforeSection ? "Before section" : units.Imperial ? $"{distance / .3048:F1} ft" : $"{distance:F1} m";
        string Input(double? v) => beforeSection || v == null ? "—" : v.Value switch
        {
            >= .9999 => "100%", >= .9995 => "<100%", <= 0 => "0%", < .0005 => "<0.1%", _ => $"{100 * v.Value:F1}%"
        };
        var you = selected.Points[index];
        var reference = line!.Reference.Points[index];
        values[0].Text = Input(you.Brake);
        values[1].Text = Input(reference.Brake);
        values[2].Text = Input(you.Gas);
        values[3].Text = Input(reference.Gas);
        map.InvalidateVisual();
        brake.InvalidateVisual();
        gas.InvalidateVisual();
    }

    private void Begin(object sender, MouseButtonEventArgs e)
    {
        if (line == null || sender is not Surface target) return;
        target.Focus();
        grab = e.GetPosition(target);
        dragging = false;
        target.CaptureMouse();
        e.Handled = true;
    }

    private void Move(object sender, MouseEventArgs e)
    {
        if (line == null || sender is not Surface target) return;
        Point point = e.GetPosition(target);
        if (target.IsMouseCaptured)
        {
            var shift = point - grab;
            if (!dragging && Math.Abs(shift.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(shift.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragging = true;
            grab = point;
            if (target == map && zoom > 1)
            {
                pan += shift;
                map.InvalidateVisual();
                return;
            }
        }
        if (!Pinned || dragging && target.IsMouseCaptured) Scrub(target, point);
    }

    private void End(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Surface target || !target.IsMouseCaptured) return;
        target.ReleaseMouseCapture();
        if (!dragging)
        {
            SetPin(!Pinned);
            Scrub(target, e.GetPosition(target), true);
        }
        e.Handled = true;
    }

    private void HandleKey(object sender, KeyEventArgs e)
    {
        if (line == null) return;
        if (e.Key is Key.Left or Key.Right)
        {
            int dir = e.Key == Key.Left ? -1 : 1;
            int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 8 : 1;
            index = Math.Clamp(index + dir * step, 0, Last);
            beforeSection = false;
            SetPin(true);
            Follow();
        }
        else if (e.Key == Key.Escape && Pinned) SetPin(false);
        else if (e.Key is Key.Enter or Key.Space && !beforeSection) SetPin(!Pinned);
        else return;
        e.Handled = true;
        Refresh();
    }

    private void Scrub(Surface target, Point point, bool force = false)
    {
        int next;
        if (target == map)
        {
            next = index;
            double nearest = double.MaxValue;
            for (int i = 0; i <= Last; i++)
            {
                double d = Math.Min((Project(selected.Points[i]) - point).LengthSquared,
                    (Project(line!.Reference.Points[i]) - point).LengthSquared);
                if (d < nearest) { nearest = d; next = i; }
            }
        }
        else
        {
            var rect = GraphBounds(target);
            double fraction = Math.Clamp((point.X - rect.Left) / rect.Width, 0, 1);
            next = (int)Math.Round(fraction * Last);
        }
        if (!force && !beforeSection && next == index) return;
        index = next;
        beforeSection = false;
        if (target != map) Follow();
        Refresh();
    }

    private Point Centre => new(map.ActualWidth / 2, map.ActualHeight / 2 - 8);
    private double Scale => zoom * Math.Min(Math.Max(1, map.ActualWidth - 40) / Math.Max(1, bounds.Width),
        Math.Max(1, map.ActualHeight - 56) / Math.Max(1, bounds.Height));
    private Point Project(LinePoint p) => Centre + pan + new Vector(p.X - bounds.Left - bounds.Width / 2,
        p.Y - bounds.Top - bounds.Height / 2) * Scale;

    private Point ZoomAnchor()
    {
        if (line == null || beforeSection) return Centre;
        var cursor = Project(selected.Points[index]);
        return new Rect(map.RenderSize).Contains(cursor) ? cursor : Centre;
    }

    private void Zoom(double factor, Point anchor)
    {
        if (line == null) return;
        factor = Math.Clamp(factor, 1, 24);
        if (factor == zoom) return;
        pan = factor == 1 ? default : anchor - Centre + (pan - (anchor - Centre)) * (factor / zoom);
        zoom = factor;
        Refresh();
    }

    private void Follow()
    {
        if (zoom > 1) pan += Centre - Project(selected.Points[index]);
    }

    private static readonly Typeface Font = new("Segoe UI");
    private void Text(DrawingContext dc, string value, double x, double y, double align = 0)
    {
        var t = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Font, 11.5,
            muted, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(t, new(x - align * t.Width, y - t.Height / 2));
    }

    private static void Path(DrawingContext dc, IEnumerable<Point> points, Brush brush, double width = 0)
    {
        var path = new StreamGeometry();
        using (var ctx = path.Open())
        {
            bool first = true;
            foreach (var point in points)
            {
                if (first) ctx.BeginFigure(point, width == 0, width == 0);
                else ctx.LineTo(point, true, true);
                first = false;
            }
        }
        path.Freeze();
        if (width == 0) dc.DrawGeometry(brush, null, path);
        else dc.DrawGeometry(null, new Pen(brush, width) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round }, path);
    }

    private void Mark(DrawingContext dc, Point point, bool own)
    {
        var pen = new Pen((Brush)FindResource("OverlayBrush"), 1.5);
        if (own) dc.DrawEllipse(lime, pen, point, 4.3, 4.3);
        else dc.DrawRoundedRectangle(blue, pen, new Rect(point.X - 5.5, point.Y - 5.5, 11, 11), 1.8, 1.8);
    }

    private (double From, double To) Range()
    {
        if (marker < 0) return (0, 0);
        double a = Fraction(selected.Events[marker]!.Value), b = Fraction(line!.Reference.Events[marker]!.Value);
        return (Math.Clamp(Math.Min(a, b), 0, 1), Math.Clamp(Math.Max(a, b), 0, 1));
    }

    private void PaintMap(DrawingContext dc)
    {
        double width = map.ActualWidth, height = map.ActualHeight;
        if (zoom > 1)
        {
            // Inside a hairpin the centre of the bounding rectangle can be empty.
            // Apply the minimum correction that keeps part of the line in view.
            Vector Correction(LinePoint sample)
            {
                var p = Project(sample);
                return new Vector(Math.Clamp(p.X, 16, width - 16) - p.X, Math.Clamp(p.Y, 12, Math.Max(12, height - 19)) - p.Y);
            }
            pan += selected.Points.Select(Correction).MinBy(v => v.LengthSquared);
        }
        var trace = selected.Points.Select(Project).ToArray();
        var reference = line!.Reference.Points.Select(Project).ToArray();
        var (from, to) = Range();
        int start = (int)Math.Round(from * Last), end = (int)Math.Round(to * Last);
        if (end > start)
        {
            dc.PushOpacity(.12);
            Path(dc, reference[start..(end + 1)], Brushes.White, 15);
            dc.Pop();
        }
        if (Typical)
        {
            dc.PushOpacity(.30);
            Path(dc, line.Band.Select(Project), lime);
            dc.Pop();
        }
        Path(dc, reference, blue, 3.2);
        Path(dc, trace, lime, 2.4);

        bool arrow = false;
        void Direction(int i)
        {
            Point p = trace[i];
            Vector v = p - trace[i - 2];
            if (p.X < 8 || p.X > width - 8 || p.Y < 8 || p.Y > height - 8 || v.Length < .1) return;
            v.Normalize();
            var n = new Vector(-v.Y, v.X);
            Path(dc, [p - 8 * v + 4 * n, p, p - 8 * v - 4 * n], lime, 2.3);
            arrow = true;
        }
        Direction(Last / 6);
        Direction(Last * 5 / 6);
        if (!arrow) Direction(Enumerable.Range(2, Last - 1).MinBy(i => (trace[i] - Centre).LengthSquared));
        if (!beforeSection)
        {
            dc.DrawLine(new Pen(muted, 1), reference[index], trace[index]);
            Mark(dc, reference[index], false);
            Mark(dc, trace[index], true);
        }

        double unit = units.Imperial ? .3048 : 1;
        double length = 1;
        while (length * unit * Scale > 70) length /= 10;
        while (length * unit * Scale < 7) length *= 10;
        length *= new[] { 1d, 2, 5, 10 }.MinBy(v => Math.Abs(length * v * unit * Scale - 53));
        double right = 3 + length * unit * Scale;
        Path(dc, [new(3, height - 8), new(3, height - 4), new(right, height - 4), new(right, height - 8)], muted, 1.4);
        Text(dc, $"{length:0.###} {(units.Imperial ? "ft" : "m")}", 3, height - 18);
        Text(dc, $"{zoom:0.#}×", width - 2, height - 10, 1);
    }

    private static Rect GraphBounds(Surface panel) => new(35, 10, Math.Max(1, panel.ActualWidth - 43),
        Math.Max(1, panel.ActualHeight - 20));

    private void PaintGraph(DrawingContext dc, bool throttle)
    {
        var r = GraphBounds(throttle ? gas : brake);
        double X(double fraction) => r.Left + fraction * r.Width;
        double Y(double value) => r.Bottom - value * r.Height;
        double? Input(LinePoint p) => throttle ? p.Gas : p.Brake;
        var grid = new Pen(rule, 1);
        for (int i = 0; i <= 2; i++)
        {
            double y = Y(i / 2d);
            Text(dc, (i * 50).ToString(), r.Left - 7, y, 1);
            dc.DrawLine(grid, new(r.Left, y), new(r.Right, y));
        }
        var thirds = new Pen(rule, 1) { DashStyle = DashStyles.Dash };
        for (int i = 1; i < 3; i++)
        {
            double x = X(i / 3d);
            dc.DrawLine(thirds, new(x, r.Top), new(x, r.Bottom));
        }

        if (marker >= 0 && (marker >= 2) == throttle)
        {
            var (from, to) = Range();
            dc.PushOpacity(.09);
            dc.DrawRectangle(Brushes.White, null, new Rect(X(from), r.Top - 3, X(to) - X(from), r.Height + 6));
            dc.Pop();
        }
        void Curve(LinePass pass, Brush color)
        {
            // A missing reference sample breaks the line. Never bridge the gap
            // or drop the rest of an otherwise measurable trace.
            int start = 0;
            for (int i = 0; i <= pass.Points.Length; i++)
            {
                if (i < pass.Points.Length && Input(pass.Points[i]) != null) continue;
                if (i - start > 1)
                    Path(dc, Enumerable.Range(start, i - start).Select(j =>
                        new Point(X((double)j / Last), Y(Input(pass.Points[j])!.Value))), color, 2.4);
                start = i + 1;
            }
        }
        Curve(line!.Reference, blue);
        Curve(selected, lime);
        if (!beforeSection)
        {
            double x = X((double)index / Last);
            dc.DrawLine(new Pen(muted, 1.2), new(x, r.Top - 5), new(x, r.Bottom + 5));
            if (Input(line.Reference.Points[index]) is double b) Mark(dc, new(x, Y(b)), false);
            if (Input(selected.Points[index]) is double a) Mark(dc, new(x, Y(a)), true);
        }
    }

    private void PaintAxis(DrawingContext dc)
    {
        var r = GraphBounds(axis);
        for (int i = 0; i <= 3; i++)
        {
            double fraction = i / 3d;
            Text(dc, units.Distance(At(fraction)), r.Left + fraction * r.Width, 9, i == 0 ? 0 : i == 3 ? 1 : .5);
        }
    }
}
