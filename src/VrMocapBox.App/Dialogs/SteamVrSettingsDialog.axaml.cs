using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VrMocapBox.App.Dialogs;

namespace VrMocapBox.App.Dialogs;

public partial class SteamVrSettingsDialog : Window
{
    private DispatcherTimer? _timer;

    public SteamVrSettingsDialog() => InitializeComponent();
    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    // The driver runtime status is polled while the dialog is open (also advances the "no Alive for a while" rule).
    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => (DataContext as SteamVrSettingsVm)?.Driver?.RefreshRuntime();
        _timer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer?.Stop();
        _timer = null;
        base.OnClosed(e);
    }
}
