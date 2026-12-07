using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace VrMocapBox.App.Shell;

public partial class AddEndpointWindow : Window
{
    public AddEndpointWindow() => InitializeComponent();

    /// <summary>A card was clicked: that kind is the answer.</summary>
    private void OnKindClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is AddEndpointVm vm && sender is Control { DataContext: AddKindVm kind })
        {
            vm.Choose(kind);
            Close();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }
}
