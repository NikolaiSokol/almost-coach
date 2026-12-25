using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal partial class SectionReview : UserControl
{
    private enum View { Typical, BestLap, BestSection, Pass }

    private readonly SessionSummary summary;
    private readonly DisplayUnits display;
    private readonly DistanceUnit unit;
    private readonly SummaryMap map;
    private readonly Dictionary<int, DrivingLine> lines;
    private readonly int[] sectionOrder;
    private readonly Dictionary<int, Button> buttons = [];
    private DrivingLine line = null!;
    private LinePass selected = null!;
    private int pass, marker = -1;
    private View preferred = View.Typical;
    private View current;
    internal event Action? ReturnToSummary;

    internal void FitHeight(double height)
    {
        bool compact = height < 695;
        TopBar.Padding = new Thickness(0, compact ? 5 : 11, 0, compact ? 5 : 11);
        Workspace.Margin = new Thickness(0, compact ? 7 : 14, 0, 0);
        Timing.Padding = new Thickness(0, compact ? 5 : 10, 0, compact ? 5 : 10);
        Timing.Margin = new Thickness(0, compact ? 7 : 12, 0, compact ? 7 : 12);
        Events.Margin = new Thickness(0, compact ? 6 : 11, 0, 0);
        foreach (var button in buttons.Values)
            button.Padding = new Thickness(7, compact ? 6 : 8, 7, compact ? 6 : 8);
    }

    internal SectionReview(SessionSummary summary, RecordingReview review, int section,
        DisplayUnits display, DistanceUnit unit)
    {
        InitializeComponent();
        this.summary = summary;
        this.display = display;
        this.unit = unit;
        lines = review.Lines.ToDictionary(l => l.Section.Section);
        sectionOrder = review.Lines.OrderBy(l => l.Section.Marker ?? l.Section.Start).Select(l => l.Section.Section).ToArray();
        PrevSection.IsEnabled = NextSection.IsEnabled = sectionOrder.Length > 1;
        map = new SummaryMap(summary, []) { CanOpen = s => lines.ContainsKey(s.Section) };
        map.OpenSection += s => ShowSection(s.Section);
        Route.Child = map;
        Track.Text = summary.Track;
        Track.ToolTip = summary.Track;
        Car.Text = summary.Car;
        Car.ToolTip = summary.Car;
        Laps.Text = summary.Laps == 1 ? "1 full lap" : $"{summary.Laps} full laps";
        Passes.Text = summary.Attempts == 1 ? "1 corner pass" : $"{summary.Attempts} corner passes";
        BestTime.Text = Time(summary.Best);
        ReferenceTime.Text = Time(summary.ReferenceSeconds);
        ReferenceTime.ToolTip = summary.Reference;
        Plots.PinChanged += UpdateHint;
        UpdateHint();
        BuildRows();
        ShowSection(section);
        Loaded += (_, _) => buttons[line.Section.Section].BringIntoView();
    }

    private static string Time(double? time) => time is double t and >= 0 and < 86400 ?
        TimeSpan.FromMilliseconds(Math.Round(t * 1000)).ToString(t >= 3600 ? @"h\:mm\:ss\.fff" : @"m\:ss\.fff") : "—";

    private static string Delta(double? d) => d is double value
        ? FormattableString.Invariant($"{value:+0.000;−0.000;0.000} s") : "—";

    private Brush Paint(string name) => (Brush)FindResource(name);

    private TextBlock Label(string text, double size = 13, bool bold = false) =>
        new() { Text = text, FontSize = size, Foreground = Paint(bold ? "TextBrush" : "OverlayMutedBrush"),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center };

    private Button Pick(object content, string accessibleName)
    {
        var button = new Button { Style = (Style)FindResource("Pick"), Content = content };
        AutomationProperties.SetName(button, accessibleName);
        return button;
    }

    private void BuildRows()
    {
        double max = summary.Sections.Max(s => Math.Abs(s.Delta));
        foreach (var section in summary.Sections.OrderBy(s => s.Marker ?? s.Start).ThenBy(s => s.Section))
        {
            var row = new DockPanel();
            var location = summary.Location(section, unit);
            var label = Label(location, 13, true);
            label.MinWidth = 58;
            row.Children.Add(label);
            var time = Label(Delta(section.Delta), 13, true);
            time.MinWidth = 71;
            time.TextAlignment = TextAlignment.Right;
            DockPanel.SetDock(time, Dock.Right);
            row.Children.Add(time);
            var bar = new Grid { Height = 5, Background = Paint("OverlayRuleBrush"), Margin = new Thickness(4, 0, 2, 0) };
            var fraction = max > 0 ? Math.Abs(section.Delta) / max : 0;
            bar.ColumnDefinitions.Add(new() { Width = new(fraction, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new() { Width = new(1 - fraction, GridUnitType.Star) });
            var heat = SectionHeat.For(section, SummaryMode.Pace);
            bar.Children.Add(new Border { Background = SummaryMap.ColorFor(SummaryMode.Pace, heat.Seconds),
                CornerRadius = new(3), Opacity = heat.Limited ? .58 : 1 });
            row.Children.Add(bar);
            var button = Pick(row, $"{location}, median {time.Text}");
            button.Margin = new Thickness(0, 1, 0, 1);
            button.Padding = new Thickness(7, 8, 7, 8);
            button.IsEnabled = lines.TryGetValue(section.Section, out var target);
            button.ToolTip = target == null ? "No continuous GPS pass for this section." :
                $"{target.Passes.Length} of {section.Attempts} passes with GPS" + (heat.Limited ? " · Limited data" : "");
            button.Click += (_, _) => ShowSection(section.Section);
            buttons.Add(section.Section, button);
            SectionList.Children.Add(button);
        }
        if (lines.Count < summary.Sections.Length)
            SectionNote.Text = "Dimmed rows have no continuous GPS pass.";
    }

    private void BackToSummary(object sender, RoutedEventArgs e) => ReturnToSummary?.Invoke();

    private void PreviousSection(object sender, RoutedEventArgs e) => StepSection(-1);
    private void FollowingSection(object sender, RoutedEventArgs e) => StepSection(1);
    private void StepSection(int step)
    {
        int index = Array.IndexOf(sectionOrder, line.Section.Section);
        ShowSection(sectionOrder[(index + step + sectionOrder.Length) % sectionOrder.Length]);
    }

    private void ShowSection(int section)
    {
        if (line == lines[section]) return;
        // A partial attempt has no unique lap identity after Active Reset.
        var previous = current == View.Pass && selected?.LapTime != null ? selected : null;
        line = lines[section];
        var loss = line.Section;
        Location.Text = "Section · " + summary.Location(loss, unit);
        map.ShowSections(unit, SummaryMode.Pace, loss, compact: true);
        foreach (var (id, button) in buttons)
        {
            button.BorderBrush = id == section ? Paint("AccentBrush") : Brushes.Transparent;
            button.Background = id == section ? SelectedFill : Brushes.Transparent;
        }
        buttons[section].BringIntoView();
        Typical.IsEnabled = line.Typical != null;
        Typical.ToolTip = Typical.IsEnabled
            ? $"Median line from {line.Passes.Length} GPS passes. The band contains the middle 80% of positions."
            : "Typical needs at least 3 valid GPS passes.";
        BestLap.IsEnabled = line.BestIndex >= 0;
        BestLap.ToolTip = BestLap.IsEnabled ? "This section on your quickest available full lap." :
            "No complete lap with a matching GPS pass.";
        BestSection.IsEnabled = line.BestSectionIndex >= 0;
        BestSection.ToolTip = BestSection.IsEnabled ? "Your quickest timed GPS pass here, including partial laps." :
            "Individual times unavailable. Open the original .ibt to calculate them.";
        PrevPass.IsEnabled = NextPass.IsEnabled = line.Passes.Length > 1;
        pass = previous == null ? -1 : Array.FindIndex(line.Passes,
            p => p.Lap == previous.Lap && p.LapTime == previous.LapTime);
        if (pass < 0) pass = Math.Max(0, line.BestIndex);
        // Keep the chosen view across sections. Sparse sections can still show a single pass.
        var view = preferred switch
        {
            View.Typical when !Typical.IsEnabled => View.Pass,
            View.BestLap when !BestLap.IsEnabled => View.Pass,
            View.BestSection when !BestSection.IsEnabled => View.Pass,
            _ => preferred
        };
        ShowView(view, newSection: true);
    }

    private void ShowTypical(object sender, RoutedEventArgs e) => ShowView(View.Typical);
    private void ShowBestLap(object sender, RoutedEventArgs e) => ShowView(View.BestLap);
    private void ShowBestSection(object sender, RoutedEventArgs e) => ShowView(View.BestSection);
    private void StepBack(object sender, RoutedEventArgs e) => ShowPass(current == View.Typical ? -1 : pass - 1);
    private void StepForward(object sender, RoutedEventArgs e) => ShowPass(current == View.Typical ? 0 : pass + 1);

    private void ShowPass(int index)
    {
        pass = (index + line.Passes.Length) % line.Passes.Length;
        ShowView(View.Pass);
    }

    private static string PassName(LinePass p, int index) =>
        $"Pass {index + 1} · Lap {p.Lap} · " + (p.LapTime == null ? "partial" : Time(p.LapTime));

    private void ChoosePass(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = Single, Placement = PlacementMode.Bottom,
            Style = (Style)FindResource("PassMenu"),
            MaxHeight = Math.Min(420, ActualHeight * .7) };
        for (int i = 0; i < line.Passes.Length; i++)
        {
            int index = i;
            var p = line.Passes[i];
            var item = new MenuItem { Style = (Style)FindResource("PassChoice"),
                Header = PassName(p, i) + (p.Timing == null ? "" : "     " + Delta(p.Timing.Total)) };
            if (pass == i && ReferenceEquals(selected, p)) item.Background = Paint("OverlayRuleBrush");
            item.Click += (_, _) => { menu.IsOpen = false; ShowPass(index); };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void Highlight(Button button, View mode)
    {
        button.Background = current == mode ? Paint("AccentBrush") : Brushes.Transparent;
        button.Foreground = Paint(current == mode ? "OverlayBrush" : "TextBrush");
    }

    private void ShowView(View mode, bool newSection = false)
    {
        if (!newSection) preferred = mode;
        current = mode;
        if (mode == View.BestLap) pass = line.BestIndex;
        if (mode == View.BestSection) pass = line.BestSectionIndex;
        selected = mode == View.Typical ? line.Typical! : line.Passes[pass];
        Highlight(Typical, View.Typical);
        Highlight(BestLap, View.BestLap);
        Highlight(BestSection, View.BestSection);
        Highlight(Single, View.Pass);
        ShowTiming();
        Plots.Present(line, selected, display);
        if (newSection)
        {
            marker = -1;
            for (int i = selected.Events.Length - 1; i >= 0; --i)
                if (Paired(i) && line.Reference.Events[i] >= line.Section.Start) { marker = i; break; }
            if (marker >= 0) Plots.Locate(marker);
        }
        else if (marker >= 0 && !Paired(marker))
        {
            marker = -1;
            Plots.Locate(-1);
        }
        BuildEvents();
    }

    private void ShowTiming()
    {
        var loss = line.Section;
        bool typical = current == View.Typical;
        var timing = selected.Timing;
        Attempt.Text = typical
            ? $"{loss.Attempts} passes · {loss.Slower} slower than reference · {line.Passes.Length} with GPS"
            : PassName(selected, pass);
        Attempt.ToolTip = typical ? Typical.ToolTip : PassName(selected, pass);

        // Compare the two actual passes, never their independently rounded labels.
        int other = current == View.BestLap ? line.BestSectionIndex :
            current == View.BestSection ? line.BestIndex : -1;
        if (other >= 0 && timing != null && line.Passes[other].Timing is { } comparison)
        {
            double diff = timing.Total - comparison.Total;
            var peer = line.Passes[other];
            bool repeatedLap = line.Passes.Count(p => p.Lap == selected.Lap) > 1;
            var who = repeatedLap ? $"Pass {pass + 1}" : $"Lap {selected.Lap}";
            var versus = line.Passes.Count(p => p.Lap == peer.Lap) > 1 ? $"pass {other + 1}" : $"lap {peer.Lap}";
            if (Math.Abs(diff) >= .0005)
                Attempt.Text = $"{who} · {Math.Abs(diff):F3} s {(diff < 0 ? "faster" : "slower")} here than {versus}";
            else if (pass == other) Attempt.Text = $"{who} · Best lap and best section";
        }
        if (line.BestSectionIndex < 0)
            Attempt.Text = (typical ? "" : $"Pass {pass + 1} · ") + "Open the original .ibt for individual section times.";
        else if (preferred == View.Typical && !typical)
            Attempt.Text = $"Pass {pass + 1} · Typical needs 3 GPS passes.";
        else if (preferred == View.BestLap && !BestLap.IsEnabled)
            Attempt.Text = $"Pass {pass + 1} · No complete lap with GPS here.";

        Timing.ToolTip = "Entry, Mid and Exit cover equal thirds of the measured distance. " +
            (typical ? "Each value is a separate median of all timed passes. They may not add up." :
                "Times are rounded after comparison with the reference.");
        Splits.Children.Clear();
        void Add(string title, double? seconds)
        {
            var number = Label(Delta(seconds), 21, true);
            number.Foreground = Paint(seconds switch
            {
                >= .0005 => "LossBrush",
                <= -.0005 => "GainBrush",
                _ => "TextBrush"
            });
            Splits.Children.Add(new Border
            {
                BorderBrush = Paint("OverlayRuleBrush"),
                BorderThickness = new Thickness(Splits.Children.Count == 0 ? 0 : 1, 0, 0, 0),
                Padding = new Thickness(14, 0, 4, 0),
                Child = new StackPanel { Children = { Label(title), number } }
            });
        }
        Add(typical ? "Median vs ref." : "Section vs ref.", typical ? loss.Delta : timing?.Total);
        Add("Entry", typical ? loss.MedianEntry : timing?.Entry);
        Add("Mid", typical ? loss.MedianMid : timing?.Mid);
        Add("Exit", typical ? loss.MedianExit : timing?.Exit);
    }

    private static readonly Brush SelectedFill = new SolidColorBrush(Color.FromRgb(29, 44, 39));
    private static readonly string[] EventNames = ["Braking onset", "Brake fully released", "Throttle from 10%", "Full throttle"];
    private bool Paired(int i) => selected.Events[i].HasValue && line.Reference.Events[i].HasValue;
    private double ConvertMetres(double metres) => display.Imperial ? metres / .3048 : metres;
    private string Suffix => display.Imperial ? "ft" : "m";

    private void BuildEvents()
    {
        Marks.Children.Clear();
        for (int i = 0; i < EventNames.Length; i++)
        {
            int index = i;
            string delta = "—";
            if (Paired(i))
            {
                var difference = ConvertMetres(selected.Events[i]!.Value - line.Reference.Events[i]!.Value);
                delta = Math.Abs(difference) < .05 ? "Same point" :
                    $"{Math.Abs(difference):F1} {Suffix} {(difference < 0 ? "earlier" : "later")}";
            }
            var label = Label(EventNames[i]);
            label.Margin = new Thickness(0, 0, 0, 3);
            var button = Pick(new StackPanel { Children = { label, Label(delta, 15, true) } }, EventNames[i] + " " + delta);
            button.Margin = new Thickness(4, 0, 4, 0);
            button.Padding = new Thickness(9, 8, 6, 8);
            button.IsEnabled = Paired(i);
            button.ToolTip = Paired(i) ? EventDescription(i) : "No comparable event or insufficient coverage.";
            button.Click += (_, _) => { marker = index; Plots.Locate(index); UpdateMarker(); };
            Marks.Children.Add(button);
        }
        UpdateMarker();
    }

    private string EventDescription(int i)
    {
        double a = selected.Events[i]!.Value, b = line.Reference.Events[i]!.Value;
        string prefix = Math.Min(a, b) < line.Section.Start ? "Before chart · " :
            i == 3 ? "Full throttle ≥ 99.99% · " : "";
        return $"{prefix}You {ConvertMetres(a):F1} {Suffix} · Ref {ConvertMetres(b):F1} {Suffix}";
    }

    private void UpdateMarker()
    {
        for (int i = 0; i < Marks.Children.Count; i++)
        {
            var button = (Button)Marks.Children[i];
            button.BorderBrush = marker == i ? Paint("AccentBrush") : Brushes.Transparent;
            button.Background = marker == i ? SelectedFill : Paint("ReviewTile");
        }
        Note.Text = marker >= 0 ? EventDescription(marker) :
            Marks.Children.Cast<Button>().Any(b => b.IsEnabled) ? "Choose an available event to compare pedal positions." :
            "—  No comparable pedal event or insufficient coverage.";
    }

    private void UpdateHint() => PinHint.Text = Plots.Pinned ? "Click a plot to unpin" : "Hover to compare · Click to pin";
}
