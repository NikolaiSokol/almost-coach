using System.Windows;
using System.IO;
using AlmostCoach.Desktop.Model;
using Microsoft.Win32;

namespace AlmostCoach.Desktop;

public partial class DiagnosticsWindow : Window
{
    private readonly DesktopViewModel model;
    private int revision = -1;

    internal DiagnosticsWindow(DesktopViewModel model)
    {
        this.model = model;
        InitializeComponent();
        SourceInitialized += (_, _) => MainWindow.DarkCaption(this);
        Refresh();
    }

    private void SaveCorners(object sender, RoutedEventArgs e)
    {
        var rows = model.ReadCorners();
        if (rows.Length == 0)
        {
            MessageBox.Show(this, "Start the overlay and drive through a complete corner first.", Title);
            return;
        }
        var dialog = new SaveFileDialog
        {
            Filter = "Corner report (*.csv)|*.csv",
            FileName = $"ALMOST-COACH-corners-{DateTime.Now:yyyyMMdd-HHmmss}.csv"
        };
        if (dialog.ShowDialog(this) != true) return;
        try { File.WriteAllLines(dialog.FileName, CornerReport.Csv(rows)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Could not save the report. Choose a writable folder.", Title);
        }
    }

    internal void Refresh()
    {
        if (model.ReadDiagnostics(ref revision) is not { } lines)
            return;
        Entries.Text = lines.Length == 0 ? "Waiting for SDK status." : string.Join(Environment.NewLine, lines);
        Entries.ScrollToEnd();
    }
}
