using System.Windows;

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

    internal void Refresh()
    {
        if (model.ReadDiagnostics(ref revision) is not { } lines)
            return;
        Entries.Text = lines.Length == 0 ? "Waiting for SDK status." : string.Join(Environment.NewLine, lines);
        Entries.ScrollToEnd();
    }
}
