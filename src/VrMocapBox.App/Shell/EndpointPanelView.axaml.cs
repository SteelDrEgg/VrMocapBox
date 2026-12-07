using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace VrMocapBox.App.Shell;

public partial class EndpointPanelView : UserControl
{
    public EndpointPanelView() => InitializeComponent();

    private void OnCardDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is EndpointPanelVm panel && (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is { DataContext: EndpointCardVm card })
            panel.OpenSettings(card);
    }
}
