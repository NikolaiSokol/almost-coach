using AlmostCoach.Desktop.Model;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AlmostCoach.Desktop;

internal sealed class CornerView(bool chart, bool steering = false) : FrameworkElement
{
    private CornerResult? result;
    private DisplayUnits units;

    internal void Present(CornerResult? value, DisplayUnits display)
    {
        if (ReferenceEquals(result, value) && units == display) return;
        units = display;
        result = value;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var lime = (Brush)FindResource("AccentBrush");
        var muted = (Brush)FindResource("OverlayMutedBrush");
        var referenceBrush = (Brush)FindResource("ReferenceBrush");
        var rule = new Pen((Brush)FindResource("OverlayRuleBrush"), 1);
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Text(string s, Brush brush, double x, double y, double size = 12, double align = 0)
        {
            var t = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, brush, dpi);
            dc.DrawText(t, new Point(x - t.Width * align, y));
        }

        if (!chart)
        {
            Text("CORNER SPEED", muted, 12, 7);
            Text(units.SpeedLabel, muted, 213, 7, 11, 1);
            dc.DrawLine(rule, new(12, 28), new(240, 28));
            dc.DrawRoundedRectangle(lime, null, new Rect(110, 36, 9, 9), 2, 2);
            dc.DrawRoundedRectangle(referenceBrush, null, new Rect(188, 36, 9, 9), 2, 2);
            Text("YOU", Brushes.White, 124, 32, 11);
            Text("REF", Brushes.White, 202, 32, 11);
            void Row(string name, double y, double? you, double? reference)
            {
                Text(name, muted, 12, y + 6, 13);
                Text(you.HasValue ? units.Speed(you.Value).ToString("F0") : "—", you.HasValue ? Brushes.White : muted, 129, y, 21, .5);
                Text(reference.HasValue ? units.Speed(reference.Value).ToString("F0") : "—", reference.HasValue ? Brushes.White : muted, 207, y, 21, .5);
            }
            Row("Min", 46, result?.Driver.MinimumKmh, result?.Reference.MinimumKmh);
            Row("Exit", 76, result?.Driver.ExitKmh, result?.Reference.ExitKmh);
            return;
        }

        Text(steering ? "STEERING TRACE" : "THROTTLE TRACE", muted, 12, 8);
        dc.DrawRoundedRectangle(lime, null, new Rect(ActualWidth - 138, 11, 10, 10), 2, 2);
        dc.DrawRoundedRectangle(referenceBrush, null, new Rect(ActualWidth - 78, 11, 10, 10), 2, 2);
        Text("YOU", Brushes.White, ActualWidth - 122, 7, 13);
        Text("REF", Brushes.White, ActualWidth - 62, 7, 13);
        double left = 42, right = ActualWidth - 16, top = 36, bottom = ActualHeight - 26;
        var points = steering ? result?.Steering : result?.Throttle;
        double peak = steering && points is { Count: > 0 }
            ? points.Max(p => Math.Max(Math.Abs(p.Driver), Math.Abs(p.Reference))) : 0;
        double limit = Math.Max(45, Math.Ceiling(peak / 45) * 45);
        foreach (int percent in new[] { 0, 50, 100 })
        {
            double y = bottom - (bottom - top) * percent / 100;
            string label = steering ? $"{(percent - 50) * limit / 50:+0;-0;0}°" : percent + "%";
            Text(label, muted, left - 6, y - 7, 10, 1);
            dc.DrawLine(steering && percent == 50 ? new Pen(muted, 1) : rule, new(left, y), new(right, y));
        }
        if (points is not { Count: > 1 })
        {
            Text("—", muted, ActualWidth / 2, (top + bottom) / 2 - 17, 24, .5);
            return;
        }

        double distance = points[^1].Metres;
        for (int i = 0; i <= 4; i++)
        {
            double x = left + (right - left) * i / 4;
            dc.DrawLine(rule, new(x, top), new(x, bottom));
            Text(units.Distance(distance * i / 4), muted, x, bottom + 5, 10, i == 4 ? 1 : .5);
        }
        void Curve(bool driver)
        {
            Point Map(TracePoint p)
            {
                double value = driver ? p.Driver : p.Reference;
                double normalized = steering ? .5 + value / (2 * limit) : value;
                return new(left + (right - left) * p.Metres / distance, bottom - (bottom - top) * normalized);
            }
            bool fill = driver && !steering;
            var path = new StreamGeometry();
            using (var ctx = path.Open())
            {
                ctx.BeginFigure(Map(points[0]), fill, false);
                for (int i = 1; i < points.Count; i++) ctx.LineTo(Map(points[i]), true, true);
                if (fill)
                {
                    ctx.LineTo(new(right, bottom), false, false);
                    ctx.LineTo(new(left, bottom), false, false);
                }
            }
            dc.DrawGeometry(fill ? new SolidColorBrush(Color.FromArgb(32, 163, 230, 53)) : null,
                new Pen(driver ? lime : referenceBrush, driver ? 2 : 3.5), path);
        }
        Curve(false);
        Curve(true);
    }
}
