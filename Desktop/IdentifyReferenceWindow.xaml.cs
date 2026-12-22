using System.Windows;
using System.Windows.Controls;

namespace AlmostCoach.Desktop;

public partial class IdentifyReferenceWindow : Window
{
    internal Layout? Identification { get; private set; }

    internal IdentifyReferenceWindow(string? knownTrack, string simulatorTrack, bool connected)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.DarkCaption(this);
        Instructions.Text = "The filename is missing track layout information. Enter the track and configuration where this lap was recorded." +
            (connected ? $" Current simulator layout: {simulatorTrack}." : "");
        Track.Text = knownTrack ?? "";
        Loaded += (_, _) => (string.IsNullOrWhiteSpace(Track.Text) ? Track : Configuration).Focus();
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e)
    {
        if (Confirm is not null)
            Confirm.IsEnabled = !string.IsNullOrWhiteSpace(Track.Text) && !string.IsNullOrWhiteSpace(Configuration.Text);
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        Identification = new Layout(Track.Text.Trim(), Configuration.Text.Trim());
        DialogResult = true;
    }
}
