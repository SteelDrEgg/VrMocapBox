using Avalonia.Controls;
using Avalonia.Threading;

namespace VrMocapBox.App.Transceivers;

/// <summary>Receivers window or transmitters window (see <see cref="TransceiversVm.IsReceiver"/>). Refreshes its view model at ~2 Hz while open.</summary>
public partial class TransceiversWindow : Window
{
    private DispatcherTimer? _timer;

    public TransceiversWindow() => InitializeComponent();

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _timer.Tick += (_, _) => (DataContext as TransceiversVm)?.Refresh();
        _timer.Start();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer?.Stop();
        _timer = null;
        base.OnClosed(e);
    }
}
