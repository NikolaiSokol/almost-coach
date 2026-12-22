using System.Windows;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

public partial class GarageWindow : Window
{
    private readonly GarageLogin login;
    private readonly GarageClient client;
    private readonly DesktopSnapshot current;
    private readonly GarageSetupPreference preference;
    private GarageClient.Setup Setup => FixedSetup.IsChecked == true ? GarageClient.Setup.Fixed :
        OpenSetup.IsChecked == true ? GarageClient.Setup.Open : GarageClient.Setup.All;
    private GarageClient.Track[] tracks = [];
    private GarageClient.Car[] cars = [];
    private int offset;
    private int total;
    private readonly CancellationTokenSource lifetime = new();
    private bool busy;
    internal ReferenceLap? Selected { get; private set; }

    internal GarageWindow(string folder, string initialId, GarageClient client, DesktopSnapshot current)
    {
        this.client = client;
        this.current = current;
        login = new GarageLogin(folder);
        preference = new GarageSetupPreference(folder);
        InitializeComponent();
        var radio = preference.Load() switch
        {
            GarageClient.Setup.Fixed => FixedSetup,
            GarageClient.Setup.Open => OpenSetup,
            _ => AllSetups
        };
        radio.IsChecked = true;
        SourceInitialized += (_, _) => MainWindow.DarkCaption(this);
        Closed += (_, _) => lifetime.Cancel();
        Lap.Text = initialId;
        UpdateControls();
        Status.Text = !GarageLogin.Configured ? "Garage 61 is not configured in this build. Use Import CSV in the main window." :
            login.Connected ? "Loading tracks and cars…" :
            "Connect in your browser to search for laps or import a lap by link.";
        Loaded += async (_, _) =>
        {
            if (login.Connected)
                await Run(LoadCatalog);
        };
    }

    private void UpdateControls()
    {
        Lap.IsEnabled = Connect.IsEnabled = !busy && GarageLogin.Configured;
        Browser.IsEnabled = !busy && login.Connected;
        Search.IsEnabled = tracks.Length == 0 || (Tracks.SelectedItem != null && Cars.SelectedItem != null);
        Previous.IsEnabled = offset > 0;
        Next.IsEnabled = offset + GarageClient.PageSize < total;
        Connect.Content = login.Connected ? "Disconnect" : "Connect Garage 61";
        Import.IsEnabled = !busy && login.Connected && !string.IsNullOrWhiteSpace(Lap.Text);
    }

    private void OnChange(object sender, RoutedEventArgs e)
    {
        if (Import == null) return;
        if (Results.SelectedItem is GarageClient.LapDetails item && item.Id != Lap.Text)
            Results.SelectedItem = null;
        Status.Text = "";
        UpdateControls();
    }

    private async Task LoadCatalog(CancellationToken ct)
    {
        string token = await login.Token(ct);
        var catalog = await client.Catalog(token, ct);
        if (catalog.Tracks.Length == 0 || catalog.Cars.Length == 0)
            throw new GarageError("No iRacing tracks or cars available. Retry with Search.");
        tracks = catalog.Tracks;
        cars = [new GarageClient.Car("All cars", "iracing", 0), .. catalog.Cars];
        Tracks.ItemsSource = tracks;
        Cars.ItemsSource = cars;
        string track = current.Connected ? current.SimulatorTrack : current.ReferenceTrack;
        string car = current.Connected ? current.SimulatorCar : current.ReferenceCar;
        Tracks.SelectedItem = tracks.FirstOrDefault(t => t.Label.Equals(track, StringComparison.OrdinalIgnoreCase));
        Cars.SelectedItem = cars.FirstOrDefault(c => c.Name.Equals(car, StringComparison.OrdinalIgnoreCase)) ?? cars[0];
        if (Tracks.SelectedItem != null)
            Tracks.ScrollIntoView(Tracks.SelectedItem);
        Cars.ScrollIntoView(Cars.SelectedItem);
        Status.Text = Lap.Text.Length == 0 ? "Choose a layout and car, then select Search." :
            "Select Use as reference to load this lap.";
    }

    private void FilterTracks(object sender, RoutedEventArgs e)
    {
        if (Tracks == null) return;
        var matches = tracks.Where(t => t.Label.Contains(TrackFilter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        Tracks.ItemsSource = matches;
        if (matches.Length == 1) Tracks.SelectedIndex = 0;
    }

    private void FilterCars(object sender, RoutedEventArgs e)
    {
        if (Cars == null) return;
        var matches = cars.Where(c => c.Name.Contains(CarFilter.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
        Cars.ItemsSource = matches;
        if (matches.Length == 1 || string.IsNullOrWhiteSpace(CarFilter.Text))
            Cars.SelectedIndex = 0;
    }

    private void SetupChanged(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        FilterChanged(sender, e);
        Status.Text = preference.Save(Setup) ? "Select Search to apply the setup filter." :
            "Setup filter active. Could not save your preference.";
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (Results == null) return;
        ClearResults();
        UpdateControls();
    }

    private void ClearResults()
    {
        if (Results.SelectedItem != null)
            Lap.Clear();
        Results.ItemsSource = null;
        offset = total = 0;
        Count.Text = "Available laps";
    }

    private void SelectLap(object sender, RoutedEventArgs e)
    {
        if (Results.SelectedItem is GarageClient.LapDetails lap)
        {
            Lap.Text = lap.Id;
            Status.Text = $"{lap.DriverName} · {lap.TimeLabel}\n{lap.Car.Name}\n{lap.Track.Label}";
        }
    }

    private async void OnSearch(object sender, RoutedEventArgs e) => await SearchPage(0);
    private async void OnPrevious(object sender, RoutedEventArgs e) => await SearchPage(offset - GarageClient.PageSize);
    private async void OnNext(object sender, RoutedEventArgs e) => await SearchPage(offset + GarageClient.PageSize);

    private Task SearchPage(int start) => Run(async ct =>
    {
        if (tracks.Length == 0)
        {
            await LoadCatalog(ct);
            return;
        }
        if (Tracks.SelectedItem is not GarageClient.Track track || Cars.SelectedItem is not GarageClient.Car car)
            return;
        Status.Text = "Searching Garage 61…";
        var token = await login.Token(ct);
        var page = await client.Search(track.Id, car.Id == 0 ? null : car.Id, Setup, start, token, ct);
        Lap.Clear();
        Results.SelectedItem = null;
        Results.ItemsSource = page.Items;
        offset = start;
        total = page.Total;
        Count.Text = page.Items.Length == 0 ? "No laps" : $"Laps {offset + 1}–{offset + page.Items.Length} of {total}";
        if (page.Items.Length > 0)
            Results.ScrollIntoView(page.Items[0]);
        Status.Text = page.Items.Length == 0 ? "No visible laps. Try All setups or All cars." :
            "Choose a lap to use as your reference.";
    });

    private async void OnConnect(object sender, RoutedEventArgs e)
    {
        await Run(async ct =>
        {
            if (login.Connected)
            {
                login.Disconnect();
                ClearResults();
                Lap.Clear();
                TrackFilter.Clear();
                CarFilter.Clear();
                Tracks.ItemsSource = Cars.ItemsSource = null;
                tracks = [];
                cars = [];
                client.ClearCatalog();
                Status.Text = "Disconnected on this PC.";
                return;
            }
            Status.Text = "Waiting for authorization in your browser…";
            await login.Connect(ct);
            Status.Text = "Connected. Loading tracks and cars…";
            await LoadCatalog(ct);
        });
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        await Run(async ct =>
        {
            var id = GarageClient.ParseId(Lap.Text);
            Status.Text = "Loading and validating telemetry…";
            var token = await login.Token(ct);
            var reference = await client.Download(id, token, ct);
            ct.ThrowIfCancellationRequested();
            Selected = reference;
            DialogResult = true;
        });
    }

    private async Task Run(Func<CancellationToken, Task> action)
    {
        if (busy || lifetime.IsCancellationRequested) return;
        busy = true;
        UpdateControls();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(4));
        try { await action(timeout.Token); }
        catch (GarageError error) { Status.Text = error.Message; }
        catch (System.Net.Sockets.SocketException) { Status.Text = "Local sign-in port 53621 is unavailable. Close other sign-in windows and retry."; }
        catch (OperationCanceledException) { Status.Text = "Request timed out. Try again."; }
        catch (System.Net.Http.HttpRequestException) { Status.Text = "Could not reach Garage 61. Check your connection."; }
        catch (System.Security.Cryptography.CryptographicException) { Status.Text = "Windows could not unlock the saved login. Disconnect and reconnect."; }
        catch (System.IO.InvalidDataException) { Status.Text = "The downloaded CSV failed telemetry validation."; }
        catch (Exception) { Status.Text = "Could not complete the Garage 61 request. Check the connection and local settings."; }
        finally
        {
            busy = false;
            UpdateControls();
        }
    }
}
