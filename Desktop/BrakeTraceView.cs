using AlmostCoach.Desktop.Model;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace AlmostCoach.Desktop;

internal sealed class BrakeTraceView : FrameworkElement
{
    private BrakeTrace? trace;

    internal void Present(BrakeTrace? value)
    {
        if (ReferenceEquals(trace, value))
            return;
        trace = value;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var accent = (Brush)FindResource("AccentBrush");
        var muted = (Brush)FindResource("OverlayMutedBrush");
        var reference = (Brush)FindResource("ReferenceBrush");
        var rule = new Pen((Brush)FindResource("OverlayRuleBrush"), 1);
        var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string text, Brush brush, double x, double y, double size = 12, double align = 0)
        {
            var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                face, size, brush, dpi);
            dc.DrawText(label, new Point(x - label.Width * align, y));
        }

        bool split = trace?.PreviousZone != null;
        const double top = 36;
        double left = 14, right = ActualWidth - 14, bottom = ActualHeight - 25;
        if (!split) Label("BRAKE TRACE", muted, 12, 8);
        foreach (double y in new[] { top, (top + bottom) / 2, bottom })
            dc.DrawLine(rule, new Point(left, y), new Point(right, y));
        if (trace is null)
        {
            Label("—", muted, (left + right) / 2, (top + bottom) / 2 - 18, 24, .5);
            return;
        }

        double span = 0;
        if (trace.PreviousZone is { } previous)
        {
            double middle = ActualWidth / 2;
            dc.DrawLine(rule, new Point(middle, 6), new Point(middle, bottom));
            right = middle - 12;
            Plot(previous);
            left = middle + 12;
            right = ActualWidth - 14;
        }
        Plot(trace);

        void Plot(BrakeTrace zone)
        {
            double duration = Math.Max(zone.Driver[^1].Seconds, zone.Reference[^1].Seconds);
            double step = duration <= 1 ? .25 : duration <= 2 ? .5 : Math.Ceiling(duration / 5);
            int divisions = (int)Math.Ceiling(duration / step);
            span = divisions * step;
            for (int i = 0; i <= divisions; i++)
            {
                double x = left + (right - left) * i / divisions;
                if (i > 0 && i < divisions)
                {
                    dc.DrawLine(rule, new Point(x, top), new Point(x, bottom));
                    if (split) continue;
                }
                Label($"{i * step:0.##} s", muted, x, bottom + 4, 10, i == 0 ? 0 : i == divisions ? 1 : .5);
            }
            Curve(zone.Reference, reference, 3.5, false);
            Curve(zone.Driver, accent, 2, true);
            var peaks = BrakePressureDisplay.From(new BrakePressure(zone.Driver.Max(p => p.Brake), zone.Reference.Max(p => p.Brake)));
            // Leave room for the hover close button, even with two zones at minimum scale.
            double end = Math.Min(right, ActualWidth - 32);
            // Keep both halves in the same format, using the narrower right half.
            bool compact = split && ActualWidth / 2 - 12 - 32 < 160;
            double size = split || ActualWidth < 330 ? 12 : 14;
            double marker = size - 4;
            double Legend(string text, Brush color, double x)
            {
                var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    face, size, Brushes.White, dpi);
                double start = x - label.Width - marker - 5;
                dc.DrawRoundedRectangle(color, null, new Rect(start, 16 - marker / 2, marker, marker), 2, 2);
                dc.DrawText(label, new Point(x - label.Width, 16 - label.Height / 2));
                return start - (compact ? 10 : 16);
            }
            double next = Legend(compact ? peaks.Reference : $"REF {peaks.Reference}", reference, end);
            Legend(compact ? peaks.Driver : $"YOU {peaks.Driver}", accent, next);
        }

        void Curve(IReadOnlyList<BrakeTracePoint> points, Brush color, double width, bool fill)
        {
            Point Map(BrakeTracePoint p) => new(left + (right - left) * p.Seconds / span,
                bottom - (bottom - top) * p.Brake);
            var path = new StreamGeometry();
            using (var ctx = path.Open())
            {
                ctx.BeginFigure(Map(points[0]), fill, false);
                for (int i = 1; i < points.Count; i++)
                    ctx.LineTo(Map(points[i]), true, true);
                if (fill)
                {
                    ctx.LineTo(new Point(Map(points[^1]).X, bottom), false, false);
                    ctx.LineTo(new Point(left, bottom), false, false);
                }
            }
            path.Freeze();
            var pen = new Pen(color, width) { LineJoin = PenLineJoin.Round };
            dc.DrawGeometry(fill ? new LinearGradientBrush(Color.FromArgb(52, 163, 230, 53),
                Color.FromArgb(4, 163, 230, 53), 90) : null, pen, path);
            dc.DrawEllipse(color, null, Map(points[^1]), 3, 3);
        }

    }
}
