using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using AlmostCoach.Desktop.Model;
using Microsoft.Win32;

namespace AlmostCoach.Desktop;

public partial class MainWindow : Window
{
    private readonly DesktopViewModel model = new();
    private readonly CancellationTokenSource cancellation = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private DiagnosticsWindow? diagnostics;
    private readonly Dictionary<OverlayModule, BrakingOverlay> overlays = [];
    private readonly string settingsFolder;
    private readonly ResetTestCapture? resetTest;
    private readonly ReferenceStore references;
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
        garage = new GarageClient(GarageLogin.Http, settingsFolder);
        references = new ReferenceStore(settingsFolder);
        InitializeComponent();
        DataContext = model;
        if (Environment.GetCommandLineArgs().Contains("--active-reset-test"))
        {
            resetTest = new ResetTestCapture();
            model.BeginResetTest(resetTest);
            Title += " · Active Reset test";
        }
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(model.View))
                SyncOverlays();
        };
        SourceInitialized += (_, _) => DarkCaption(this);
        timer.Tick += (_, _) =>
        {
            model.Refresh();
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

    private void SyncOverlays()
    {
        var view = model.View;
        SyncOverlay(OverlayModule.BrakingPoint, "braking-overlay-position.json")?.Present(view.Feedback);
        SyncOverlay(OverlayModule.BrakePressure, "brake-pressure-overlay-position.json")?.PresentPressure(view.Pressure);
        SyncOverlay(OverlayModule.BrakeTrace, "brake-trace-overlay-position.json")?.PresentTrace(view.Trace);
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
