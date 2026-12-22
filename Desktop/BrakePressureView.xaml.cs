using System.Windows.Controls;
using AlmostCoach.Desktop.Model;

namespace AlmostCoach.Desktop;

internal partial class BrakePressureView : UserControl
{
    private BrakePressure? pressure;

    internal BrakePressureView()
    {
        InitializeComponent();
        DataContext = BrakePressureDisplay.From(null);
    }

    internal void Present(BrakePressure? value)
    {
        if (value == pressure)
            return;
        pressure = value;
        DataContext = BrakePressureDisplay.From(value);
    }
}
