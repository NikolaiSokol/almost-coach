using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AlmostCoach.Desktop.Model;
using Microsoft.Win32;

namespace AlmostCoach.Desktop;

internal partial class BrakingOverlay : Window
{
    private const string EmptyFeedback = "—";
    private readonly OverlayPositionStore store;
    private readonly BrakePressureView? pressureView;
    private readonly BrakeTraceView? traceView;
    private readonly CornerView? cornerView;
    private readonly BreakdownView? breakdownView;
    private double traceScale = 1;
    private BrakingOverlay? initialNeighbour;
    private OverlayPosition? savedPosition;
    private HwndSource? source;
    private bool closed;
    private bool dragging;
    private bool dragged;
    private DesktopPoint dragCursor;
    private DesktopPoint dragWindow;
    private DesktopPoint lastDragPosition;

    internal BrakingOverlay(OverlayPositionStore store, OverlayModule module, BrakingOverlay? neighbour)
    {
        this.store = store;
        savedPosition = store.Load();
        initialNeighbour = neighbour;
        InitializeComponent();
        var size = MeasureLayout();
        Width = size.Width;
        Height = size.Height;
        if (module == OverlayModule.BrakePressure)
        {
            Title = "ALMOST COACH · Brake pressure";
            AutomationProperties.SetName(CloseOverlay, "Close brake pressure overlay");
            PointContent.Visibility = Visibility.Collapsed;
            pressureView = new BrakePressureView();
            OverlayContent.Children.Insert(0, pressureView);
            pressureView.Measure(new Size(Width - 4, double.PositiveInfinity));
            Height = Math.Ceiling(pressureView.DesiredSize.Height + 1);
        }
        if (module == OverlayModule.BrakeTrace)
        {
            Title = "ALMOST COACH · Brake trace";
            AutomationProperties.SetName(CloseOverlay, "Close brake trace overlay");
            PointContent.Visibility = Visibility.Collapsed;
            ((Border)Content).Background = (Brush)FindResource("TraceBrush");
            traceView = new BrakeTraceView();
            OverlayContent.Children.Insert(0, traceView);
            SetTraceSize(savedPosition?.Scale ?? 1);
            PreviewMouseWheel += ResizeTrace;
        }
        if (module is OverlayModule.CornerSpeed or OverlayModule.ThrottleTrace or OverlayModule.SteeringTrace)
        {
            bool chart = module != OverlayModule.CornerSpeed;
            bool steering = module == OverlayModule.SteeringTrace;
            string name = steering ? "Steering trace" : chart ? "Throttle trace" : "Corner speed";
            Title = $"ALMOST COACH · {name}";
            AutomationProperties.SetName(CloseOverlay, $"Close {name} overlay");
            PointContent.Visibility = Visibility.Collapsed;
            cornerView = new CornerView(chart, steering);
            OverlayContent.Children.Insert(0, cornerView);
            if (chart)
            {
                ((Border)Content).Background = (Brush)FindResource("TraceBrush");
                SetTraceSize(savedPosition?.Scale ?? 1);
                PreviewMouseWheel += ResizeTrace;
            }
            else
            {
                Width = 258;
                Height = 114;
            }
        }
        if (module == OverlayModule.Breakdown)
        {
            Title = "ALMOST COACH · Corner Breakdown";
            AutomationProperties.SetName(CloseOverlay, "Close Corner Breakdown");
            PointContent.Visibility = Visibility.Collapsed;
            Width = 312;
            breakdownView = new BreakdownView();
            OverlayContent.Children.Insert(0, breakdownView);
            PresentBreakdown(null, BreakdownSettings.Default);
        }
        SourceInitialized += (_, _) =>
        {
            source = (HwndSource)PresentationSource.FromVisual(this);
            source.AddHook(WindowMessage);
            OverlayWindows.PreventActivation(source.Handle);
        };
        Loaded += (_, _) => RestorePosition();
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    internal event Action? PositionSaveFailed;

    internal void Present(string? feedback)
    {
        string text = feedback ?? EmptyFeedback;
        if (Feedback.Text == text)
            return;
        Feedback.Text = text;
        Feedback.SetResourceReference(TextBlock.ForegroundProperty, feedback is null ? "OverlayMutedBrush" : "TextBrush");
    }

    internal void PresentPressure(BrakePressure? pressure) => pressureView?.Present(pressure);

    internal void PresentTrace(BrakeTrace? trace) => traceView?.Present(trace);

    internal void PresentCorner(CornerResult? result, DisplayUnits units) => cornerView?.Present(result, units);

    internal void PresentBreakdown(CornerReview? review, BreakdownField fields, DisplayUnits units = default)
    {
        if (breakdownView == null) return;
        breakdownView.Present(review, fields, units);
        breakdownView.Measure(new Size(Width - 4, double.PositiveInfinity));
        double height = Math.Ceiling(breakdownView.DesiredSize.Height) + 1;
        if (Height == height) return;
        Height = height;
        if (IsLoaded) Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RestorePosition));
    }

    private void SetTraceSize(double scale)
    {
        traceScale = scale;
        Width = Math.Round(360 * scale);
        Height = Math.Round(172 * scale);
    }

    private void ResizeTrace(object sender, MouseWheelEventArgs e)
    {
        if (dragging || !Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            return;
        e.Handled = true;
        SetTraceSize(Math.Clamp(traceScale + Math.Sign(e.Delta) * .1, .85, 2));
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(SavePlacement));
    }

    internal Size MeasureLayout()
    {
        var threshold = new MatchingSettings().WindowMetres;
        var sample = new FeedbackEvent(MatchKind.OnTarget, null, null, null, 0, 0,
            ComparisonEvidence.UniqueMatch, null, null, []);
        var messages = new List<string> { EmptyFeedback };
        foreach (var kind in new[] { MatchKind.OnTarget, MatchKind.ReferenceDidNotBrake, MatchKind.DriverDidNotBrake })
            messages.Add(FeedbackText.Format(sample with { Kind = kind }));
        for (int metres = 0; metres <= Math.Ceiling(threshold); metres++)
        {
            messages.Add(FeedbackText.Format(sample with { Kind = MatchKind.Early, DeltaMetres = -metres }));
            messages.Add(FeedbackText.Format(sample with { Kind = MatchKind.Late, DeltaMetres = metres }));
        }

        FormattedText Measure(TextBlock text, string value) =>
            new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch),
                text.FontSize, Brushes.White, null, TextFormattingMode.Ideal, 1.0);

        var imperial = new DisplayUnits(true);
        messages.Add(imperial.Feedback(sample with { Kind = MatchKind.Early, DeltaMetres = -threshold }));
        messages.Add(imperial.Feedback(sample with { Kind = MatchKind.Late, DeltaMetres = threshold }));
        var label = Measure(Label, Label.Text);
        var typeset = messages.Select(message => Measure(Feedback, message)).ToArray();
        // Border, left/right padding (the latter includes the close target), and a pixel for ink overhang.
        return new Size(Math.Ceiling(Math.Max(label.Width, typeset.Max(text => text.WidthIncludingTrailingWhitespace)) + 49),
            Math.Ceiling(label.Height + typeset.Max(text => text.Height) + 20));
    }

    private static IntPtr WindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == 0x0021) // WM_MOUSEACTIVATE
        {
            handled = true;
            return (IntPtr)3; // MA_NOACTIVATE, deliver the click.
        }
        return IntPtr.Zero;
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        if (CloseOverlay.IsMouseOver || source is null ||
            !OverlayWindows.TryCursor(out dragCursor) ||
            !OverlayWindows.TryRectangle(source.Handle, out var rect))
            return;
        dragging = true;
        dragged = false;
        lastDragPosition = dragWindow = new(rect.Left, rect.Top);
        CompositionTarget.Rendering += OnDragFrame;
        e.Handled = true;
    }

    private void OnDragFrame(object? sender, EventArgs e) => UpdateDrag();

    private void UpdateDrag()
    {
        if (!dragging || source is null)
            return;
        if (OverlayWindows.TryCursor(out var point))
        {
            var position = new DesktopPoint(dragWindow.X + point.X - dragCursor.X,
                dragWindow.Y + point.Y - dragCursor.Y);
            if (position != lastDragPosition)
            {
                dragged = true;
                OverlayWindows.Move(source.Handle, position);
                lastDragPosition = position;
            }
        }
        if (!OverlayWindows.LeftButtonDown())
            FinishDrag();
    }

    private void OnDragEnd(object sender, MouseButtonEventArgs e)
    {
        if (dragging)
            UpdateDrag();
    }

    private void FinishDrag()
    {
        dragging = false;
        CompositionTarget.Rendering -= OnDragFrame;
        if (dragged)
            SavePlacement();
    }

    private void SavePlacement()
    {
        if (source is null || !OverlayWindows.TryRectangle(source.Handle, out var rect))
            return;

        var monitor = OverlayWindows.Monitors().FirstOrDefault(item => item.Handle == OverlayWindows.NearestMonitor(source.Handle));
        if (monitor is null)
            return;
        savedPosition = OverlayPosition.Capture(monitor.Name, monitor.WorkArea, rect.Width, rect.Height,
            new(rect.Left, rect.Top)) with { Scale = traceScale };
        OverlayWindows.Move(source.Handle, OverlayPosition.Restore(savedPosition, monitor.Name, monitor.WorkArea,
            rect.Width, rect.Height, 0));

        if (!store.Save(savedPosition))
            PositionSaveFailed?.Invoke();
    }

    private void RestorePosition()
    {
        if (closed || dragging || source is null)
            return;
        var monitors = OverlayWindows.Monitors();
        var neighbour = initialNeighbour;
        initialNeighbour = null;
        if (savedPosition is null && neighbour?.source is { IsDisposed: false } nearby &&
            OverlayWindows.TryRectangle(nearby.Handle, out var bounds))
        {
            var adjacentMonitor = monitors.FirstOrDefault(item => item.Handle == OverlayWindows.NearestMonitor(nearby.Handle));
            if (adjacentMonitor is not null && TryPlaceAdjacent(adjacentMonitor, bounds, monitors))
                return;
        }
        var monitor = monitors.FirstOrDefault(item => StringComparer.OrdinalIgnoreCase.Equals(item.Name, savedPosition?.Monitor))
            ?? monitors.FirstOrDefault(item => item.Primary) ?? monitors.FirstOrDefault();
        if (monitor is null)
            return;

        // Let Windows update the HWND's per-monitor DPI before converting DIPs to physical pixels.
        if (monitor.Handle != OverlayWindows.NearestMonitor(source.Handle))
            OverlayWindows.Move(source.Handle, new(monitor.WorkArea.Left, monitor.WorkArea.Top));
        double scale = OverlayWindows.Scale(source.Handle);
        var point = OverlayPosition.Restore(savedPosition, monitor.Name, monitor.WorkArea,
            (int)Math.Round(Width * scale), (int)Math.Round(Height * scale), (int)Math.Round(20 * scale));
        OverlayWindows.Move(source.Handle, point);
    }

    private bool TryPlaceAdjacent(OverlayWindows.Monitor monitor, OverlayWindows.Rect bounds,
        IReadOnlyList<OverlayWindows.Monitor> monitors)
    {
        IntPtr handle = source!.Handle;
        if (monitor.Handle != OverlayWindows.NearestMonitor(handle))
            OverlayWindows.Move(handle, new(monitor.WorkArea.Left, monitor.WorkArea.Top));
        double scale = OverlayWindows.Scale(handle);
        int width = (int)Math.Round(Width * scale), height = (int)Math.Round(Height * scale);
        var neighbour = new WorkArea(bounds.Left, bounds.Top, bounds.Width, bounds.Height);
        var occupied = new List<WorkArea>();
        foreach (var widget in Application.Current.Windows.OfType<BrakingOverlay>())
            if (widget != this && widget.source is { IsDisposed: false } otherWindow &&
                OverlayWindows.TryRectangle(otherWindow.Handle, out var area))
                occupied.Add(new WorkArea(area.Left, area.Top, area.Width, area.Height));
        var point = OverlayPosition.FindAdjacent(monitor.WorkArea, neighbour, width, height, (int)Math.Round(10 * scale), occupied);
        if (point is null)
        {
            var other = monitors.FirstOrDefault(item => item.Handle != monitor.Handle);
            if (other is null)
                return false;
            monitor = other;
            OverlayWindows.Move(handle, new(monitor.WorkArea.Left, monitor.WorkArea.Top));
            scale = OverlayWindows.Scale(handle);
            width = (int)Math.Round(Width * scale);
            height = (int)Math.Round(Height * scale);
            point = OverlayPosition.Restore(null, monitor.Name, monitor.WorkArea, width, height, (int)Math.Round(20 * scale));
        }

        OverlayWindows.Move(handle, point.Value);
        savedPosition = OverlayPosition.Capture(monitor.Name, monitor.WorkArea, width, height, point.Value) with { Scale = traceScale };
        if (!store.Save(savedPosition))
            PositionSaveFailed?.Invoke();
        return true;
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(RestorePosition));

    private void OnCloseOverlay(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && dragging)
            FinishDrag();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        if (source is { IsDisposed: false })
            source.RemoveHook(WindowMessage);
        source = null;
        base.OnClosed(e);
    }
}
