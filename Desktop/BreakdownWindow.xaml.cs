using System.Windows;
using System.Windows.Controls;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal partial class BreakdownWindow : Window
{
    private readonly Dictionary<BreakdownField, CheckBox> toggles = new();
    private readonly DisplayUnits units;
    private readonly BreakdownView preview = new();
    internal static readonly CornerReview Sample = new(1, 1, 0, 200, new(100, 154), new(105, 151),
        86, 82, 149, 110, null, null, null) { Timing = new(-.032, 0, .271) };
    internal BreakdownField Fields { get; private set; }

    internal BreakdownWindow(BreakdownField fields, DisplayUnits units)
    {
        this.units = units;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height - 16;
        SourceInitialized += (_, _) => MainWindow.DarkCaption(this);
        Example.Child = preview;
        foreach (var (field, name) in BreakdownView.Options)
        {
            var toggle = new CheckBox { Style = (Style)FindResource("ModuleToggle"), IsChecked = fields.HasFlag(field) };
            System.Windows.Automation.AutomationProperties.SetName(toggle, name);
            var label = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
            DockPanel.SetDock(toggle, Dock.Right);
            var group = (field & BreakdownSettings.Default) != 0 ? Timing : Details;
            group.Children.Add(new DockPanel { Children = { toggle, label } });
            toggles.Add(field, toggle);
            toggle.Click += (_, _) => Refresh();
        }
        Refresh();
    }

    private void Refresh()
    {
        Fields = 0;
        foreach (var (field, toggle) in toggles)
            if (toggle.IsChecked == true) Fields |= field;
        ApplyButton.IsEnabled = BreakdownSettings.Valid(Fields);
        Example.Visibility = ApplyButton.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        Warning.Visibility = ApplyButton.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        if (ApplyButton.IsEnabled) preview.Present(Sample, Fields, units);
    }

    private void RestoreDefaults(object sender, RoutedEventArgs e)
    {
        foreach (var (field, toggle) in toggles)
            toggle.IsChecked = BreakdownSettings.Default.HasFlag(field);
        Refresh();
    }

    private void Apply(object sender, RoutedEventArgs e) => DialogResult = true;
}
