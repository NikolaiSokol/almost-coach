using System.IO;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal sealed class SummaryWindow : Window
{
    internal string? RecordingPath { get; init; }
    internal SummaryWindow(SessionSummary s, DisplayUnits display, DistanceUnit unit, Action<DistanceUnit> saveUnit, Lap? reference = null)
    {
        Title = "ALMOST COACH · Session Summary";
        Width = 564;
        MaxHeight = SystemParameters.WorkArea.Height - 16;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        Background = (Brush)FindResource("BackgroundBrush");
        FontFamily = new FontFamily("Segoe UI");
        SourceInitialized += (_, _) => MainWindow.DarkCaption(this);

        var body = new StackPanel { Margin = new Thickness(20, 18, 20, 10) };
        Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        TextBlock Text(string value, double size = 13, string color = "TextBrush", bool bold = false)
            => new() { Text = value, FontSize = size, Foreground = (Brush)FindResource(color),
                FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new Thickness(0, 2, 0, 2) };
        StackPanel Card(string title)
        {
            var panel = new StackPanel();
            body.Children.Add(new Border { Style = (Style)FindResource("Panel"), Child = panel });
            panel.Children.Add(Text(title, 14, bold: true));
            return panel;
        }
        static string Time(double? seconds) => seconds is double t && t >= 0 && t < 86400
            ? TimeSpan.FromMilliseconds(Math.Round(t * 1000)).ToString(t >= 3600 ? @"h\:mm\:ss\.fff" : @"mm\:ss\.fff") : "—";
        static string Delta(double d) => FormattableString.Invariant($"{d:+0.000;-0.000;0.000} s");
        body.Children.Add(Text("Session Summary", 22, bold: true));
        body.Children.Add(Text(s.Track + " · " + s.Car));
        var meta = Text($"{s.Ended.LocalDateTime:g}   ·   {s.Laps} full {(s.Laps == 1 ? "lap" : "laps")}   ·   {s.Attempts} corner {(s.Attempts == 1 ? "pass" : "passes")}", 12, "MutedBrush");
        meta.Margin = new Thickness(0, 2, 0, 14);
        body.Children.Add(meta);

        var laps = Card("Lap times");
        var times = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 6) };
        laps.Children.Add(times);
        foreach (var (name, value) in new[] { ("Best", s.Best), ("Reference", s.ReferenceSeconds), ("Potential", s.Potential) })
            times.Children.Add(new StackPanel { Children = { Text(name, 12, "MutedBrush"),
                Text(Time(value), 20, name == "Best" ? "AccentBrush" : "TextBrush", true) } });
        if (s.Best is double best && s.ReferenceSeconds is double target)
            laps.Children.Add(Text($"{Delta(best - target)} vs {s.Reference}"));
        laps.Children.Add(Text(s.Laps < 2 ? "Potential needs two continuous full laps." :
            "Potential adds your best time for each third of the track.", 12, "MutedBrush"));

        var recurring = s.Sections.Where(x => x.Attempts >= 3).ToArray();
        var losses = s.RecurringLosses();
        var largest = losses.MaxBy(x => x.Delta);
        var mode = losses.Length == 0 && s.Sections.Length > 0 ? SummaryMode.Pace : SummaryMode.Focus;
        var focus = Card("Track analysis");
        var updates = new List<Action>();
        SummaryMap? map = null;
        var header = new DockPanel();
        var title = focus.Children[0];
        focus.Children.Remove(title);
        focus.Children.Add(header);
        var units = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(units, Dock.Right);
        header.Children.Add(units);

        Button Choice(StackPanel parent, string label, Func<bool> selected, Action select)
        {
            var button = new Button { Content = label, Padding = new Thickness(8, 4, 8, 4),
                Margin = new Thickness(0, 0, 4, 0), MinWidth = 36 };
            parent.Children.Add(button);
            updates.Add(() => button.SetResourceReference(BorderBrushProperty, selected() ? "AccentBrush" : "BorderBrush"));
            button.Click += (_, _) =>
            {
                select();
                foreach (var update in updates) update();
            };
            return button;
        }

        var hint = Text("Click a section or row to compare racing lines from an iRacing .ibt recording.", 12, "MutedBrush");
        hint.TextWrapping = TextWrapping.Wrap;
        var browse = new Button { Content = "Choose .ibt", Visibility = Visibility.Collapsed, Margin = new Thickness(0, 5, 0, 0) };
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "telemetry");
        var stop = new CancellationTokenSource();
        var token = stop.Token;
        Closed += (_, _) => { stop.Cancel(); stop.Dispose(); };
        RecordingReview? review = null;
        SectionLoss? requested = null;
        bool loading = false;

        async void OpenLine(SectionLoss section, string? path = null)
        {
            if (loading || token.IsCancellationRequested) return;
            requested = section;
            if (s.Recording == null || reference == null || s.Route is not { Length: > 1 })
            {
                hint.Text = s.Recording == null ? "This older summary has no recording links. Drive a new session with disk telemetry enabled." :
                    "Load the original GPS reference before reviewing racing lines.";
                return;
            }
            loading = true;
            browse.Visibility = Visibility.Collapsed;
            try
            {
                if (review == null || path != null)
                {
                    hint.Text = "Checking recorded GPS passes…";
                    review = await Task.Run(() =>
                    {
                        IEnumerable<string> files = (path ?? RecordingPath) is string selected ? [selected] : Directory.Exists(folder)
                            ? new DirectoryInfo(folder).EnumerateFiles("*.ibt").OrderByDescending(x => x.LastWriteTimeUtc)
                                .Take(64).Select(x => x.FullName) : [];
                        return RecordingReview.Load(s, reference, files, token);
                    }, token);
                }
                if (token.IsCancellationRequested) return;
                if (!review.Lines.Any(x => x.Section.Section == section.Section))
                {
                    hint.Text = "No continuous GPS pass for this section. Try another section or recording.";
                    browse.Visibility = Visibility.Visible;
                    return;
                }
                hint.Text = "Click another section to compare racing lines.";
                new LineWindow(s, review, section.Section, display, unit) { Owner = this }.ShowDialog();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                hint.Text = error.Message;
                browse.Visibility = Visibility.Visible;
            }
            finally { loading = false; }
        }
        browse.Click += (_, _) =>
        {
            var dialog = new OpenFileDialog { Filter = "iRacing telemetry|*.ibt", InitialDirectory = folder };
            if (requested != null && dialog.ShowDialog(this) == true) OpenLine(requested, dialog.FileName);
        };

        if (s.Sections.Length > 0)
        {
            var modes = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(modes);
            foreach (var choice in Enum.GetValues<SummaryMode>())
                Choice(modes, choice.ToString(), () => mode == choice, () => mode = choice);
            if (s.LengthMetres > 0)
            {
                foreach (var (choice, name) in new[] { (DistanceUnit.Kilometres, "km"), (DistanceUnit.Miles, "mi"), (DistanceUnit.Percent, "%") })
                    Choice(units, name, () => unit == choice, () => { unit = choice; saveUnit(unit); }).ToolTip = choice.ToString();
                if (s.Route is { Length: > 1 })
                {
                    map = new SummaryMap(s, losses);
                    map.OpenSection += x => OpenLine(x);
                    focus.Children.Add(new Viewbox { Child = map, MaxHeight = 200 });
                    updates.Add(() => map.ShowSections(unit, mode));
                }
            }
        }
        else header.Children.Add(title);
        if (s.Sections.Length > 0)
        {
            focus.Children.Add(hint);
            focus.Children.Add(browse);
        }

        void Link(FrameworkElement item, SectionLoss loss)
        {
            item.Cursor = System.Windows.Input.Cursors.Hand;
            item.MouseLeftButtonUp += (_, _) => OpenLine(loss);
            if (map == null) return;
            item.MouseEnter += (_, _) => map.ShowSections(unit, mode, loss);
            item.MouseLeave += (_, _) => map.ShowSections(unit, mode);
        }

        var overview = new StackPanel();
        var details = new StackPanel();
        focus.Children.Add(overview);
        focus.Children.Add(details);
        updates.Add(() =>
        {
            overview.Visibility = mode == SummaryMode.Focus ? Visibility.Visible : Visibility.Collapsed;
            details.Visibility = mode == SummaryMode.Focus ? Visibility.Collapsed : Visibility.Visible;
            if (mode == SummaryMode.Focus) return;
            details.Children.Clear();
            bool pace = mode == SummaryMode.Pace;
            var legend = new WrapPanel { Margin = new Thickness(0, 6, 0, 3) };
            details.Children.Add(legend);
            void Key(double value, string label)
            {
                var key = Text("●  " + label, 12);
                key.Foreground = SummaryMap.ColorFor(mode, value);
                key.Margin = new Thickness(0, 0, 14, 0);
                legend.Children.Add(key);
            }
            Key(pace ? -.1 : .05, pace ? "Faster" : "≤ 0.050 s");
            if (pace) Key(0, "Even");
            Key(pace ? .001 : .1, pace ? "Small loss" : "0.100 s");
            Key(pace ? .4 : .15, pace ? "≥ +0.400 s" : "≥ 0.150 s");
            details.Children.Add(Text(pace ? "Median time vs reference. Grey sections have no timed pass."
                : "Typical deviation from your median time. Lower is steadier.", 12, "MutedBrush"));
            if (s.Sections.Any(x => SectionHeat.For(x, mode).Limited))
                details.Children.Add(Text(pace ? "Faded · 1–2 passes, limited data." : "Faded · 3–5 passes, limited data.", 12, "MutedBrush"));
            if (!pace && recurring.Length == 0)
            {
                details.Children.Add(Text("Complete 3 passes of the same section to see variation."));
                return;
            }
            if (!pace && s.Sections.Any(x => x.Attempts < 3))
                details.Children.Add(Text("Grey sections need at least 3 timed passes.", 12, "MutedBrush"));

            Grid Row()
            {
                var row = new Grid { Margin = new Thickness(0, 4, 0, 0), Background = Brushes.Transparent };
                foreach (int weight in new[] { 24, 22, 30, 24 })
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
                details.Children.Add(row);
                return row;
            }
            void Add(Grid row, int col, TextBlock text)
            {
                Grid.SetColumn(text, col);
                row.Children.Add(text);
            }
            var heading = Row();
            Add(heading, 0, Text("Location", 12, "MutedBrush"));
            Add(heading, 1, Text(pace ? "Delta" : "Variation", 12, "MutedBrush"));
            Add(heading, 2, Text("Passes", 12, "MutedBrush"));
            double max = s.Sections.Max(x => Math.Abs(SectionHeat.For(x, mode).Seconds ?? 0));
            foreach (var section in s.Sections.OrderBy(x => x.Marker ?? x.Start).ThenBy(x => x.Section))
            {
                var row = Row();
                var heat = SectionHeat.For(section, mode);
                bool missing = heat.Seconds == null;
                var color = SummaryMap.ColorFor(mode, heat.Seconds);
                var mark = Text("●  " + s.Location(section, unit), 13, bold: true);
                mark.Foreground = missing ? (Brush)FindResource("MutedBrush") : color;
                Add(row, 0, mark);
                Add(row, 1, Text(missing ? "—" : pace ? Delta(section.Delta) : $"{section.Spread:0.000} s", 13, bold: true));
                Add(row, 2, Text(section.Attempts + (heat.Limited ? "  ·  Limited" : missing ? "  ·  Needs 3" : ""), 12, "MutedBrush"));
                if (heat.Seconds is double seconds && max > 0)
                {
                    var bar = new Border { Width = 98 * Math.Abs(seconds) / max, Height = 5,
                        Background = color, Opacity = heat.Limited ? .58 : 1, CornerRadius = new CornerRadius(3),
                        HorizontalAlignment = HorizontalAlignment.Left };
                    Grid.SetColumn(bar, 3);
                    row.Children.Add(bar);
                }
                Link(row, section);
            }
        });
        overview.Children.Add(Text("Recurring time loss", 14, bold: true));
        overview.Children.Add(Text("Median vs reference · biggest phase loss · slower passes", 12, "MutedBrush"));
        if (losses.Length == 0)
            overview.Children.Add(Text(recurring.Length == 0 ? "Drive the same section at least three times to see patterns."
                : "No repeated loss in the measured sections."));
        foreach (var x in losses)
        {
            var row = new Grid { Margin = new Thickness(0, 9, 0, 2) };
            foreach (int weight in new[] { 22, 24, 34, 20 })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            void Cell(int column, TextBlock label) { Grid.SetColumn(label, column); row.Children.Add(label); }
            var location = Text("", 14, bold: true);
            updates.Add(() => location.Text = s.Location(x, unit));
            Cell(0, location);
            Cell(1, Text(Delta(x.Delta), 14, x == largest ? "NoticeBrush" : "TextBrush", x == largest));
            Cell(2, Text(x.PhaseDelta >= .0005 ? $"{x.Phase}  {Delta(x.PhaseDelta)}" : "—"));
            Cell(3, Text($"{x.Slower} of {x.Attempts}", 13, "MutedBrush"));
            var item = new StackPanel { Background = Brushes.Transparent };
            item.Children.Add(row);
            item.Children.Add(Text($"Minimum {display.SpeedDelta(x.MinimumKmh)}   ·   Exit {display.SpeedDelta(x.ExitKmh)}", 12, "MutedBrush"));
            overview.Children.Add(item);
            Link(item, x);
        }
        var spread = recurring.MaxBy(x => x.Spread);
        var trend = recurring.Where(x => x.Trend.HasValue).MaxBy(x => Math.Abs(x.Trend!.Value));
        if (spread?.Spread >= .0005 || Math.Abs(trend?.Trend ?? 0) >= .0005)
        {
            var notes = Card("Consistency");
            void Note(SectionLoss loss, string message)
            {
                var label = Text("");
                updates.Add(() => label.Text = $"{s.Location(loss, unit)} · {message}");
                notes.Children.Add(label);
                Link(label, loss);
            }
            if (spread?.Spread >= .0005)
                Note(spread, $"Most variable, typically {spread.Spread:F3} s from the median." +
                    (spread.Attempts < 6 ? " Limited data." : ""));
            if (trend?.Trend is double change && Math.Abs(change) >= .0005)
                Note(trend, $"{Math.Abs(change):F3} s {(change < 0 ? "faster" : "slower")} over the last 3 passes vs the previous 3.");
        }
        foreach (var update in updates) update();
        if (s.LengthMetres > 0)
            body.Children.Add(Text("Locations mark minimum reference speed. " + (map == null
                ? "Map unavailable. Import a reference with Lat and Lon for your next drive."
                : "Hover over a row to highlight the full section."), 12, "MutedBrush"));
        body.Children.Add(Text("Passes include partial laps and practice attempts.", 12, "MutedBrush"));
    }
}
