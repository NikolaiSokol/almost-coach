using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AlmostCoach.Desktop.Model;
using F = AlmostCoach.Desktop.Model.BreakdownField;

namespace AlmostCoach.Desktop;

internal sealed class BreakdownView : StackPanel
{
    private CornerReview? last;
    private F selected;
    private DisplayUnits lastUnits;
    internal static readonly (F Field, string Label)[] Options =
    [
        (F.Total, "Total time"), (F.Entry, "Entry"), (F.Mid, "Mid"), (F.Exit, "Exit"),
        (F.MinimumSpeed, "Minimum speed"), (F.ExitSpeed, "Exit speed")
    ];

    internal BreakdownView()
    {
        Margin = new Thickness(12, 7, 12, 9);
    }

    internal void Present(CornerReview? review, F fields, DisplayUnits units)
    {
        if (ReferenceEquals(last, review) && selected == fields && lastUnits == units) return;
        lastUnits = units;
        last = review;
        selected = fields;
        Children.Clear();
        string Value(F f) => BreakdownSettings.Value(f, review, units);
        string ColorFor(F f) => BreakdownSettings.Gain(f, Value(f)) switch
        {
            1 => "GainBrush",
            -1 => "LossBrush",
            _ => Value(f) == "—" ? "OverlayMutedBrush" : "TextBrush"
        };
        var header = new DockPanel { Margin = new Thickness(0, 0, 18, 0), MinHeight = 24 };
        header.Children.Add(Label("CORNER BREAKDOWN", 11, "OverlayMutedBrush"));
        if (fields.HasFlag(F.Total))
            header.Children.Add(Label(Value(F.Total) + (review?.Timing == null ? "" : " s"), 19, ColorFor(F.Total), TextAlignment.Right));
        else if ((fields & BreakdownSettings.Default) != 0)
            header.Children.Add(Label("SECONDS", 10, "OverlayMutedBrush", TextAlignment.Right));
        Children.Add(header);

        var phases = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
        foreach (var (field, name) in Options)
        {
            if (!fields.HasFlag(field) || field == F.Total) continue;
            if ((field & BreakdownSettings.Default) != 0)
            {
                var cell = new StackPanel();
                cell.Children.Add(Label(name.ToUpperInvariant(), 10, "OverlayMutedBrush", TextAlignment.Center));
                cell.Children.Add(Label(Value(field), 20, ColorFor(field), TextAlignment.Center));
                phases.Children.Add(cell);
            }
            else
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
                row.Children.Add(Label(name, 13, "OverlayMutedBrush"));
                row.Children.Add(Label(Value(field), 16, ColorFor(field), TextAlignment.Right));
                Children.Add(row);
            }
        }
        if (phases.Children.Count > 0)
        {
            var strip = new Border { Child = phases, BorderThickness = new Thickness(0, 1, 0, 0),
                Margin = new Thickness(0, 5, 0, 1), Padding = new Thickness(0, 5, 0, 0) };
            strip.SetResourceReference(Border.BorderBrushProperty, "OverlayRuleBrush");
            Children.Insert(1, strip);
        }
    }

    private static TextBlock Label(string text, double size, string color, TextAlignment align = TextAlignment.Left)
    {
        var label = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold,
            TextAlignment = align, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap };
        label.SetResourceReference(TextBlock.ForegroundProperty, color);
        return label;
    }
}
