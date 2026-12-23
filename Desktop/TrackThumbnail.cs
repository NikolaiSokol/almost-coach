using System.Windows;
using System.Windows.Media;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal sealed class TrackThumbnail : FrameworkElement
{
    public static readonly DependencyProperty RouteProperty = DependencyProperty.Register(nameof(Route),
        typeof(MapPoint[]), typeof(TrackThumbnail), new FrameworkPropertyMetadata(null,
            FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public MapPoint[]? Route
    {
        get => (MapPoint[]?)GetValue(RouteProperty);
        set => SetValue(RouteProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize) =>
        Route is { Length: > 1 } ? new Size(118, 60) : default;

    protected override void OnRender(DrawingContext dc)
    {
        if (Route is not { Length: > 1 } route || ActualWidth < 10 || ActualHeight < 10) return;
        double left = route.Min(p => p.X), top = route.Min(p => p.Y);
        double w = route.Max(p => p.X) - left, h = route.Max(p => p.Y) - top;
        double zoom = Math.Min((ActualWidth - 10) / w, (ActualHeight - 10) / h);
        Point Project(MapPoint p) => new((ActualWidth - w * zoom) / 2 + (p.X - left) * zoom,
            (ActualHeight - h * zoom) / 2 + (p.Y - top) * zoom);
        var outline = new StreamGeometry();
        using (var context = outline.Open())
        {
            context.BeginFigure(Project(route[0]), false, true);
            context.PolyLineTo(route.Skip(1).Select(Project).ToArray(), true, true);
        }
        dc.DrawGeometry(null, new Pen((Brush)FindResource("OverlayMutedBrush"), 2.3), outline);
        dc.DrawEllipse((Brush)FindResource("AccentBrush"), null, Project(route[0]), 3, 3);
    }
}
