using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

// Static examples only. No SDK subscription, saved telemetry or live overlay state.
internal sealed class ModulePreview : FrameworkElement
{
    public static readonly DependencyProperty ModuleProperty = DependencyProperty.Register(nameof(Module),
        typeof(OverlayModule), typeof(ModulePreview), new FrameworkPropertyMetadata(OverlayModule.None,
            FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty UnitsProperty = DependencyProperty.Register(nameof(Units),
        typeof(DisplayUnits), typeof(ModulePreview), new FrameworkPropertyMetadata(default(DisplayUnits),
            FrameworkPropertyMetadataOptions.AffectsRender));

    public OverlayModule Module
    {
        get => (OverlayModule)GetValue(ModuleProperty);
        set => SetValue(ModuleProperty, value);
    }

    public DisplayUnits Units
    {
        get => (DisplayUnits)GetValue(UnitsProperty);
        set => SetValue(UnitsProperty, value);
    }

    private static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal,
        FontWeights.SemiBold, FontStretches.Normal);

    protected override void OnRender(DrawingContext dc)
    {
        var driver = (Brush)FindResource("AccentBrush");
        var reference = (Brush)FindResource("ReferenceBrush");
        var muted = (Brush)FindResource("OverlayMutedBrush");
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        void Label(string value, double x, double size, Brush? color = null)
        {
            var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                Face, size, color ?? Brushes.White, dpi);
            dc.DrawText(text, new Point(x, (ActualHeight - text.Height) / 2));
        }

        void Pair(string a, string b, bool speed)
        {
            double second = ActualWidth * (speed ? .36 : .46);
            dc.DrawRoundedRectangle(driver, null, new Rect(0, 11, 8, 8), 2, 2);
            dc.DrawRoundedRectangle(reference, null, new Rect(second, 11, 8, 8), 2, 2);
            Label(a, 14, 17);
            Label(b, second + 14, 17);
            if (speed) Label(Units.SpeedLabel, ActualWidth - 32, 11, muted);
        }

        void Trace(string path, Brush brush)
        {
            var curve = Geometry.Parse(path).Clone();
            curve.Transform = new ScaleTransform(ActualWidth / 180, ActualHeight / 30);
            dc.DrawGeometry(null, new Pen(brush, 1.9) { LineJoin = PenLineJoin.Round }, curve);
        }

        switch (Module)
        {
            case OverlayModule.BrakingPoint:
                Label(Units.Distance(4) + " late", 0, 18);
                break;
            case OverlayModule.BrakePressure:
                Pair("91%", "78%", false);
                break;
            case OverlayModule.CornerSpeed:
                Pair($"{Units.Speed(146):F0}", $"{Units.Speed(151):F0}", true);
                break;
            case OverlayModule.BrakeTrace:
                Trace("M0 28 Q9 9 20 8 C60 6 83 8 96 16 S135 24 160 28", reference);
                Trace("M0 28 Q11 -3 24 3 Q35 7 58 5 C110 4 102 19 138 22 L167 28", driver);
                break;
            case OverlayModule.ThrottleTrace:
                Trace("M0 28 H45 L47 17 49 28 H66 C74 27 78 3 88 3 H180", reference);
                Trace("M0 28 H97 Q104 28 110 11 Q114 7 124 7 L132 3 H180", driver);
                break;
            case OverlayModule.SteeringTrace:
                Trace("M0 4 C40 6 40 26 68 26 S98 10 122 8 L180 4", reference);
                Trace("M0 4 C42 3 55 28 83 28 S90 11 134 6 L180 4", driver);
                break;
        }
    }
}
