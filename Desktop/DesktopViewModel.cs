using System.IO;
using System.ComponentModel;
using System.Reflection;
using AlmostCoach.Desktop.Model;
using AlmostCoach.Iracing;

namespace AlmostCoach.Desktop;

internal sealed class DesktopViewModel : INotifyPropertyChanged
{
    private readonly DesktopState state;
    private readonly object sync = new();
    private DesktopSnapshot view;
    private bool canImport = true;

    private ResetTestCapture? capture;

    internal void BeginResetTest(ResetTestCapture test)
    {
        capture = test;
        state.DiagnosticAdded += test.Note;
    }

    internal DesktopViewModel(OverlayModule selected = WidgetSettings.Default)
    {
        state = new DesktopState(selected);
        view = state.Snapshot();
        ModuleOption Option(OverlayModule module, string name, string description) =>
            new(module, name, description, view.EnabledModules.HasFlag(module), enabled =>
            {
                lock (sync)
                    state.SetModuleEnabled(module, enabled);
                Refresh();
            });
        Breakdown = Option(OverlayModule.Breakdown, "Corner Breakdown", "Time gained or lost per corner.");
        BrakingModules =
        [
            Option(OverlayModule.BrakingPoint, "Braking point", "Compare braking onset positions."),
            Option(OverlayModule.BrakePressure, "Brake pressure", "Compare peak brake input."),
            Option(OverlayModule.BrakeTrace, "Brake trace", "Compare pedal input over time from brake onset.")
        ];
        CornerModules =
        [
            Option(OverlayModule.CornerSpeed, "Corner speed", "Compare minimum and exit speeds."),
            Option(OverlayModule.ThrottleTrace, "Throttle trace", "Compare throttle at the same track positions."),
            Option(OverlayModule.SteeringTrace, "Steering trace", "Compare steering wheel angles by distance.")
        ];
    }

    internal ReferenceLap? LoadedReference { get; private set; }
    internal Layout? ReferenceLayout { get; private set; }
    public MapPoint[] Route { get; private set; } = [];
    public DesktopSnapshot View => view;
    public ModuleOption Breakdown { get; }
    public IReadOnlyList<ModuleOption> BrakingModules { get; }
    public IReadOnlyList<ModuleOption> CornerModules { get; }
    public string FullVersion { get; } = "v" + Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion
        .Split('+')[0];
    public string Version
    {
        get
        {
            var parts = FullVersion.Split("-beta.", 2);
            if (parts.Length == 1) return FullVersion;
            var number = parts[0];
            return (number.EndsWith(".0", StringComparison.Ordinal) ? number[..^2] : number) + " Beta";
        }
    }
    public bool CanImport
    {
        get => canImport;
        internal set
        {
            canImport = value;
            PropertyChanged?.Invoke(this, new(nameof(CanImport)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    internal async Task ListenAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var update in new LiveSdkSource().ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                lock (sync)
                {
                    capture?.Observe(update);
                    state.Accept(update);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            lock (sync)
            {
                state.Accept(new(null, error.Message, SdkUpdateKind.ReadError));
                state.Accept(new(null, "SDK acquisition stopped. Restart ALMOST COACH to retry.", SdkUpdateKind.Disconnected));
            }
        }
    }

    internal bool SetReference(ReferenceLap reference, Layout? layout)
    {
        bool accepted;
        lock (sync)
            accepted = state.SetReference(reference, layout);
        if (accepted)
        {
            var lap = reference.Imported.Telemetry;
            LoadedReference = reference;
            ReferenceLayout = layout;
            // Only for the thumbnail's gap checks. Coaching uses the SDK track length.
            double length = lap.Samples.Sum(p => p.SpeedMps ?? 0) * lap.SamplePeriodSeconds;
            Route = TrackMap.Build(lap, length);
        }
        Refresh();
        if (accepted) PropertyChanged?.Invoke(this, new(nameof(Route)));
        return accepted;
    }

    internal void ImportFailed(string error)
    {
        lock (sync)
            state.SetImportError(error);
        Refresh();
    }

    internal void SetUnits(UnitPreference preference)
    {
        lock (sync) state.Preference = preference;
        Refresh();
    }

    internal void Toggle()
    {
        lock (sync)
            state.Toggle();
        Refresh();
    }

    internal void CloseOverlay(OverlayModule module)
    {
        lock (sync)
            state.CloseModule(module);
        Refresh();
    }

    internal void ReportOverlayPositionSaveFailure()
    {
        lock (sync)
            state.OverlayPositionSaveFailed();
    }

    internal void Shutdown()
    {
        lock (sync)
            state.Shutdown();
        Refresh();
    }

    internal void Refresh()
    {
        DesktopSnapshot snapshot;
        lock (sync)
            snapshot = state.Snapshot();
        if (snapshot == view)
            return;
        bool switchesChanged = snapshot.CheckedModules != view.CheckedModules;
        view = snapshot;
        if (switchesChanged)
        {
            foreach (var item in BrakingModules.Concat(CornerModules).Append(Breakdown))
                item.Sync(snapshot.CheckedModules.HasFlag(item.Module));
        }
        PropertyChanged?.Invoke(this, new(nameof(View)));
    }

    internal void SetBackgroundSummary(bool enabled)
    {
        lock (sync) state.SetBackgroundSummary(enabled);
        Refresh();
    }

    internal SessionSummary? TakeSummary(bool includeCurrent = false)
    {
        Func<SessionSummary>? pending;
        lock (sync) pending = state.TakeSummary(includeCurrent);
        return pending?.Invoke();
    }

    internal CornerReview[] ReadCorners()
    {
        lock (sync) return state.CornerReviews();
    }

    internal string[]? ReadDiagnostics(ref int revision)
    {
        lock (sync)
        {
            if (revision == state.DiagnosticRevision)
                return null;
            revision = state.DiagnosticRevision;
            return state.DiagnosticLines();
        }
    }
}

internal sealed class ModuleOption(OverlayModule module, string name, string description, bool initiallyEnabled, Action<bool> setEnabled) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private bool enabled = initiallyEnabled;
    public OverlayModule Module => module;
    public string Name => name;
    public string Description => description;
    public void Sync(bool value)
    {
        if (enabled == value) return;
        enabled = value;
        PropertyChanged?.Invoke(this, new(nameof(Enabled)));
    }

    public bool Enabled
    {
        get => enabled;
        set
        {
            if (enabled == value)
                return;
            enabled = value;
            setEnabled(value);
            PropertyChanged?.Invoke(this, new(nameof(Enabled)));
        }
    }
}
