using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace VrMocapBox.App.Shell;

public partial class EndpointPanelView : UserControl
{
    public EndpointPanelView() => InitializeComponent();

    /// <summary>"+": a menu with one entry per adapter kind of this side (built on demand, so the labels follow the language).</summary>
    private void OnAddClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not EndpointPanelVm panel || sender is not Control anchor) return;
        var flyout = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        foreach (var kind in panel.AddKinds)
            flyout.Items.Add(new MenuItem
            {
                // kind name plus its data type (dimmed)
                Header = new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 10,
                    Children = { new TextBlock { Text = kind.Label }, new TextBlock { Text = kind.TypeLabel, Opacity = 0.6 } },
                },
                Command = panel.AddCommand, CommandParameter = kind,
            });
        flyout.ShowAt(anchor);
    }

    private void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is EndpointPanelVm panel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is { DataContext: EndpointCardVm card })
            panel.OpenSettings(card);
    }
}
