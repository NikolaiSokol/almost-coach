using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Threading;
using AlmostCoach.Desktop.Model;
using Microsoft.Win32;

namespace AlmostCoach.Desktop;

public partial class MainWindow : Window
{
    private readonly DesktopViewModel model;
    private readonly WidgetSettings widgetSettings;
    private OverlayModule lastSelection;
    private readonly CancellationTokenSource cancellation = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private DiagnosticsWindow? diagnostics;
    private readonly Dictionary<OverlayModule, BrakingOverlay> overlays = [];
    private readonly string settingsFolder;
    private readonly ResetTestCapture? resetTest;
    private readonly ReferenceStore references;
    private readonly BreakdownSettings breakdownSettings;
    private readonly UnitSettings unitSettings;
    private UnitPreference preference;
    private readonly SummaryStore summaries;
    private SessionSummary? summary;
    private BreakdownField breakdownFields;
    private readonly GarageClient garage;
    private Task pendingSave = Task.CompletedTask;
    private Task? listener;
    private bool closing;
    private bool shutdownReady;

    public MainWindow() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ALMOST COACH"))
    {
    }

    internal MainWindow(string settingsFolder)
    {
        this.settingsFolder = settingsFolder;
        widgetSettings = new WidgetSettings(settingsFolder);
        lastSelection = widgetSettings.Load();
        model = new DesktopViewModel(lastSelection);
        garage = new GarageClient(GarageLogin.Http, settingsFolder);
        references = new ReferenceStore(settingsFolder);
        breakdownSettings = new BreakdownSettings(settingsFolder);
        breakdownFields = breakdownSettings.Load();
        InitializeComponent();
        unitSettings = new UnitSettings(settingsFolder);
        preference = unitSettings.Load();
        model.SetUnits(preference);
        UpdateUnitsLabel();
        summaries = new SummaryStore(settingsFolder);
        try
        {
            bool enabled = summaries.Enabled;
            KeepSummary.IsChecked = enabled;
            model.SetBackgroundSummary(enabled);
            SetSummary(summaries.Load());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            SummaryNotice.Text = "Could not load the saved summary.";
            SummaryNotice.Visibility = Visibility.Visible;
        }
        Height = Math.Min(Height, SystemParameters.WorkArea.Height - 16);
        DataContext = model;
        UpdateBreakdownPreview();
        if (Environment.GetCommandLineArgs().Contains("--active-reset-test"))
        {
            resetTest = new ResetTestCapture();
            model.BeginResetTest(resetTest);
            Title += " · Active Reset test";
        }
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(model.View) or nameof(model.CanImport))
                UpdateReviewButton();
            if (args.PropertyName == nameof(model.View))
            {
                SyncOverlays();
                SaveWidgetSelection();
            }
        };
        SourceInitialized += (_, _) => DarkCaption(this);
        timer.Tick += (_, _) =>
        {
            model.Refresh();
            CollectSummary();
            diagnostics?.Refresh();
        };
    }

    internal static void DarkCaption(Window window)
    {
        const int immersiveDarkMode = 20;
        int enabled = 1;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(window).Handle, immersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (listener is not null)
            return;
        timer.Start();
        listener = Task.Run(() => model.ListenAsync(cancellation.Token));
        model.CanImport = false;
        try
        {
            var saved = await Task.Run(references.Load);
            if (!closing && saved is { } lap)
                model.SetReference(lap.Reference, lap.Identification);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or System.Text.Json.JsonException)
        {
            if (!closing)
                model.ImportFailed("Could not restore the last reference. Import the CSV again.");
        }
        finally
        {
            model.CanImport = true;
        }
        var args = Environment.GetCommandLineArgs();
        int index = Array.IndexOf(args, "--garage-lap");
        if (!closing && index >= 0 && index + 1 < args.Length)
            await BrowseGarage(args[index + 1]);
    }

    private async void OnGarage(object sender, RoutedEventArgs e) => await BrowseGarage("");

    private async Task BrowseGarage(string initialId)
    {
        model.CanImport = false;
        try
        {
            var window = new GarageWindow(settingsFolder, initialId, garage, model.View) { Owner = this };
            if (window.ShowDialog() == true && window.Selected is { } reference && !closing)
                await ApplyReference(reference);
        }
        finally { model.CanImport = true; }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFileDialog
        {
            Title = "Import a Garage61 reference lap",
            Filter = "Telemetry CSV (*.csv)|*.csv",
            CheckFileExists = true,
            Multiselect = false
        };
        if (picker.ShowDialog(this) != true)
            return;

        model.CanImport = false;
        try
        {
            var reference = await Task.Run(() => ReferenceLap.Read(picker.FileName));
            if (closing)
                return;

            await ApplyReference(reference);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            if (!closing)
                model.ImportFailed($"Could not import {Path.GetFileName(picker.FileName)}. {ReferenceError(error, picker.FileName)}");
        }
        finally
        {
            model.CanImport = true;
        }
    }

    private async Task ApplyReference(ReferenceLap reference)
    {
        Layout? identification = null;
        if (string.IsNullOrWhiteSpace(reference.Imported.Claim?.Configuration))
        {
            var dialog = new IdentifyReferenceWindow(reference.Imported.Claim?.Track, model.View.SimulatorTrack,
                model.View.Connected) { Owner = this };
            if (dialog.ShowDialog() != true)
                return;
            identification = dialog.Identification;
        }
        if (!closing && model.SetReference(reference, identification))
        {
            pendingSave = SaveReferenceAsync(reference, identification);
            await pendingSave;
        }
    }

    private async Task SaveReferenceAsync(ReferenceLap reference, Layout? identification)
    {
        try
        {
            await Task.Run(() => references.Save(reference, identification));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            model.ImportFailed("Reference loaded for this session only. Could not save it for next time.");
        }
    }

    private static string ReferenceError(Exception error, string path) =>
        error is UnauthorizedAccessException ? "Windows denied access to this file." :
        error.Message.Replace(path, "CSV", StringComparison.OrdinalIgnoreCase);

    private void OnMinimize(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void OnClose(object sender, RoutedEventArgs e) => SystemCommands.CloseWindow(this);

    private void OnToggle(object sender, RoutedEventArgs e) => model.Toggle();

    private void SaveWidgetSelection()
    {
        if (lastSelection == model.View.EnabledModules) return;
        lastSelection = model.View.EnabledModules;
        try
        {
            widgetSettings.Save(lastSelection);
            WidgetNotice.Visibility = Visibility.Collapsed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            WidgetNotice.Visibility = Visibility.Visible;
        }
    }

    private void SetSummary(SessionSummary? value)
    {
        summary = value;
        UpdateReviewButton();
    }

    private void UpdateReviewButton()
    {
        bool hasReport = summary != null || model.View.HasSummaryData;
        bool live = model.View.HasSummaryData;
        ReportTitle.Text = live ? "Current session" : summary != null ? $"Last session · {summary.Track}" : "No session yet";
        ReportDetails.Text = live ? model.View.SummaryStatus :
            summary != null ? SummaryDetails(summary) :
            !model.View.Connected && KeepSummary.IsChecked == true && model.View.HasReference
                ? "Drive or open a recording." : model.View.SummaryStatus;
        SummaryActivity.Visibility = !live && summary != null && model.View.Connected && KeepSummary.IsChecked == true
            ? Visibility.Visible : Visibility.Collapsed;
        // A live checkpoint can arrive while a recording is loading. Keep Cancel
        // on the same button and never open two modal reports at once.
        if (replay != null)
        {
            bool separate = OpenRecording.Visibility == Visibility.Visible;
            ReviewButton.IsEnabled = !separate;
            var cancel = separate ? OpenRecording : ReviewButton;
            cancel.Content = "Cancel";
            cancel.ToolTip = "Cancel recording analysis.";
            return;
        }
        ReviewButton.IsEnabled = model.CanImport;
        OpenRecording.Visibility = hasReport ? Visibility.Visible : Visibility.Collapsed;
        OpenRecording.IsEnabled = model.CanImport && model.LoadedReference != null;
        OpenRecording.Content = "Open .ibt";
        OpenRecording.ToolTip = "Review a saved iRacing recording against the loaded reference.";
        ReviewButton.Content = hasReport ? "Review ↗" : "Review .ibt";
        ReviewButton.ToolTip = model.View.HasSummaryData ? "Review completed corners and laps."
            : summary == null ? "Review an iRacing recording against your reference lap."
            : $"{summary.Track} · {summary.Ended.LocalDateTime:g}";
    }

    private static string SummaryDetails(SessionSummary report)
    {
        if (report.Laps == 0) return report.Attempts == 1 ? "1 corner pass" : $"{report.Attempts} corner passes";
        string laps = report.Laps == 1 ? "1 lap" : $"{report.Laps} laps";
        if (report.Best is not (> 0 and < 86400)) return laps;
        var time = TimeSpan.FromMilliseconds(Math.Round(report.Best.Value * 1000));
        return laps + " · Best " + time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss\.fff" : @"m\:ss\.fff");
    }

    private void CollectSummary(bool includeCurrent = false)
    {
        if (model.TakeSummary(includeCurrent) is not { } latest) return;
        SetSummary(latest);
        if (KeepSummary.IsChecked == true) SaveSummary();
    }

    private void ShowSummaryHelp(object sender, RoutedEventArgs e) => SummaryHelpPopup.IsOpen = true;

    private void ChangeSummary(object sender, RoutedEventArgs e)
    {
        bool enabled = KeepSummary.IsChecked == true;
        if (!enabled && summaries.HasSavedSummary)
        {
            // A live checkpoint can arrive while the question is open. Keep
            // background saving active until the user confirms the change.
            KeepSummary.IsChecked = true;
            if (MessageBox.Show(this, "Turn off background analysis and remove the saved summary from this PC?\n\nYour iRacing recordings will be kept.",
                "Turn off session summary", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
                return;
            KeepSummary.IsChecked = false;
        }
        model.SetBackgroundSummary(enabled);
        try
        {
            SummaryNotice.Visibility = Visibility.Collapsed;
            if (enabled) summaries.Enable();
            else if (!summaries.Disable())
            {
                SummaryNotice.Text = "Summary off. Could not delete the saved report.";
                SummaryNotice.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SummaryNotice.Text = "Setting changed for this run only. Check folder permissions.";
            SummaryNotice.Visibility = Visibility.Visible;
            return;
        }
        if (enabled && summary != null) SaveSummary();
        CollectSummary();
    }

    private void SaveSummary()
    {
        try
        {
            summaries.Save(summary);
            SummaryNotice.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SummaryNotice.Text = "Could not update the saved summary.";
            SummaryNotice.Visibility = Visibility.Visible;
        }
    }

    private void UpdateUnitsLabel() =>
        UnitsLabel.Text = $"Units · {model.View.Units.SpeedLabel}";

    private void ShowSettings(object sender, RoutedEventArgs e)
    {
        foreach (System.Windows.Controls.RadioButton choice in UnitChoices.Children)
            choice.IsChecked = choice.Tag.ToString() == preference.ToString();
        SettingsPopup.IsOpen = true;
    }

    private void ChooseUnits(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
        var choice = (System.Windows.Controls.RadioButton)sender;
        preference = Enum.Parse<UnitPreference>((string)choice.Tag);
        model.SetUnits(preference);
        UpdateUnitsLabel();
        try { unitSettings.Save(preference); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Units applied for this session only. Could not save the settings.", Title);
        }
    }

    private void ReviewSession(object sender, RoutedEventArgs e)
    {
        if (replay != null) { replay.Cancel(); return; }
        CollectSummary(includeCurrent: true);
        if (summary != null) ShowReport(summary, model.LoadedReference?.Imported.Telemetry);
        else OpenRecordingClick(sender, e);
    }

    private CancellationTokenSource? replay;

    private async void OpenRecordingClick(object sender, RoutedEventArgs e)
    {
        if (replay != null) { replay.Cancel(); return; }
        if (!model.CanImport) return;
        if (model.LoadedReference is not { } reference)
        {
            MessageBox.Show(this, "Load a reference from Garage 61 or CSV first, then select an iRacing .ibt recording.",
                "Review a recording", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var layout = model.ReferenceLayout;
        var dialog = new OpenFileDialog { Filter = "iRacing telemetry|*.ibt",
            InitialDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "iRacing", "telemetry") };
        if (dialog.ShowDialog(this) != true) return;
        var path = dialog.FileName;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
        replay = stop;
        model.CanImport = false;
        try
        {
            var report = await Task.Run(() => RecordingReplay.Open(path, reference, layout, stop.Token), stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            ShowReport(report, reference.Imported.Telemetry, path);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (!stop.IsCancellationRequested) MessageBox.Show(this, ex.Message, "Open recording", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        finally { replay = null; model.CanImport = true; }
    }

    private void ShowReport(SessionSummary report, Lap? reference, string? path = null)
    {
        new SummaryWindow(report, model.View.Units,
            summaries.LoadUnit(model.View.Units.Imperial ? DistanceUnit.Miles : DistanceUnit.Kilometres), unit =>
        {
            try { summaries.SaveUnit(unit); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SummaryNotice.Text = "Could not save distance units.";
                SummaryNotice.Visibility = Visibility.Visible;
            }
        }, reference) { Owner = this, RecordingPath = path }.ShowDialog();
    }

    private void CustomizeBreakdown(object sender, RoutedEventArgs e)
    {
        var dialog = new BreakdownWindow(breakdownFields, model.View.Units) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        breakdownFields = dialog.Fields;
        UpdateBreakdownPreview();
        SyncOverlays();
        try { breakdownSettings.Save(breakdownFields); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Changes applied for this session. Could not save the settings.", Title);
        }
    }

    private DisplayUnits? previewUnits;

    private void UpdateBreakdownPreview()
    {
        var units = model.View.Units;
        previewUnits = units;
        BreakdownPreview.Children.Clear();
        TotalSample.Visibility = Visibility.Collapsed;
        var times = new UniformGrid { Rows = 1, MinHeight = 29 };
        var speeds = new UniformGrid { Rows = 1, MinHeight = 29 };
        foreach (var (field, label) in BreakdownView.Options)
        {
            if (!breakdownFields.HasFlag(field)) continue;
            string value = BreakdownSettings.Value(field, BreakdownWindow.Sample, units);
            string color = BreakdownSettings.Gain(field, value) switch
            {
                1 => "GainBrush", -1 => "LossBrush", _ => "TextBrush"
            };
            if (field == BreakdownField.Total)
            {
                TotalSample.Text = value + " s";
                TotalSample.SetResourceReference(TextBlock.ForegroundProperty, color);
                TotalSample.Visibility = Visibility.Visible;
                continue;
            }
            var row = (field & BreakdownSettings.Default) != 0 ? times : speeds;
            var cell = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
            cell.SetResourceReference(TextBlock.ForegroundProperty, "OverlayMutedBrush");
            cell.Inlines.Add(new Run(label + " "));
            var number = new Run(value) { FontWeight = FontWeights.SemiBold, FontSize = 17 };
            number.SetResourceReference(TextElement.ForegroundProperty, color);
            cell.Inlines.Add(number);
            row.Children.Add(cell);
        }
        foreach (var row in new[] { times, speeds })
        {
            int count = row.Children.Count;
            if (count == 0) continue;
            if (count > 1) ((TextBlock)row.Children[count - 1]).TextAlignment = TextAlignment.Right;
            if (count == 3) ((TextBlock)row.Children[1]).TextAlignment = TextAlignment.Center;
            BreakdownPreview.Children.Add(row);
        }
    }

    private void SyncOverlays()
    {
        var view = model.View;
        if (previewUnits != view.Units) UpdateBreakdownPreview();
        UpdateUnitsLabel();
        SyncOverlay(OverlayModule.BrakingPoint, "braking-overlay-position.json")?.Present(view.Feedback);
        SyncOverlay(OverlayModule.BrakePressure, "brake-pressure-overlay-position.json")?.PresentPressure(view.Pressure);
        SyncOverlay(OverlayModule.BrakeTrace, "brake-trace-overlay-position.json")?.PresentTrace(view.Trace);
        SyncOverlay(OverlayModule.CornerSpeed, "corner-speed-overlay-position.json")?.PresentCorner(view.Speed, view.Units);
        SyncOverlay(OverlayModule.ThrottleTrace, "throttle-trace-overlay-position.json")?.PresentCorner(view.Throttle, view.Units);
        SyncOverlay(OverlayModule.SteeringTrace, "steering-trace-overlay-position.json")?.PresentCorner(view.Steering, view.Units);
        SyncOverlay(OverlayModule.Breakdown, "corner-breakdown-overlay-position.json")?.PresentBreakdown(view.Breakdown, breakdownFields, view.Units);
    }

    private BrakingOverlay? SyncOverlay(OverlayModule module, string settingsFile)
    {
        if (closing || !model.View.ActiveModules.HasFlag(module))
        {
            if (overlays.Remove(module, out var previous))
                previous.Close();
            return null;
        }

        if (overlays.TryGetValue(module, out var existing))
            return existing;

        // An owned window would be hidden with its minimized owner.
        var overlay = new BrakingOverlay(new OverlayPositionStore(Path.Combine(settingsFolder, settingsFile)),
            module, overlays.Values.LastOrDefault());
        overlay.PositionSaveFailed += model.ReportOverlayPositionSaveFailure;
        overlay.Closed += (_, _) =>
        {
            if (!overlays.TryGetValue(module, out var active) || !ReferenceEquals(active, overlay))
                return;
            overlays.Remove(module);
            model.CloseOverlay(module);
        };
        overlays.Add(module, overlay);
        overlay.Show();
        return overlay;
    }

    private void OnDiagnostics(object sender, RoutedEventArgs e)
    {
        SettingsPopup.IsOpen = false;
        if (diagnostics is not null)
        {
            diagnostics.Activate();
            return;
        }

        diagnostics = new DiagnosticsWindow(model) { Owner = this };
        diagnostics.Closed += (_, _) => diagnostics = null;
        diagnostics.Show();
    }

    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (shutdownReady)
            return;

        e.Cancel = true;
        if (closing)
            return;
        closing = true;
        timer.Stop();
        model.Shutdown();
        CollectSummary();
        cancellation.Cancel();
        // Yield even if the listener is already done so Close runs after the first Closing callback.
        await Dispatcher.Yield();
        if (listener is not null)
            await listener;
        await pendingSave;
        if (resetTest is not null)
        {
            try
            {
                await Task.Run(() => resetTest.Save(Path.Combine(settingsFolder, "Diagnostics")));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show(this, "Could not save Active Reset diagnostics. " + error.Message, "ALMOST COACH");
            }
        }
        cancellation.Dispose();
        shutdownReady = true;
        Close();
    }
}
