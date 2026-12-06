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
            flyout.Items.Add(new MenuItem { Header = kind.Label, Command = panel.AddCommand, CommandParameter = kind });
        flyout.ShowAt(anchor);
    }

    private void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is EndpointPanelVm panel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is { DataContext: EndpointCardVm card })
            panel.OpenSettings(card);
    }
}
