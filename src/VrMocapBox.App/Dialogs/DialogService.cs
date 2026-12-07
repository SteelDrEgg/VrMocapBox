using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using VrMocapBox.App.Services;
using VrMocapBox.App.Dialogs;
using VrMocapBox.App.Transceivers;
using VrMocapBox.App.Shell;

namespace VrMocapBox.App.Dialogs;

public sealed class DialogService(Func<Window?> owner) : IDialogService
{
    private Window? Owner => owner();

    private static FilePickerFileType Json => new(L.T("app.file.json_filter")) { Patterns = ["*.json"] };

    public async Task<bool> ConfirmAsync(string title, string message) => await ShowBox(title, message, true);
    public async Task MessageAsync(string title, string message) => await ShowBox(title, message, false);

    private async Task<bool> ShowBox(string title, string message, bool confirm)
    {
        bool result = false;
        var ok = new Button { Content = confirm ? L.T("app.dialog.ok") : L.T("app.dialog.close"), MinWidth = 80, IsDefault = true };
        var cancel = new Button { Content = L.T("app.dialog.cancel"), MinWidth = 80, IsCancel = true, IsVisible = confirm };
        var win = new Window
        {
            Title = title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(16), Spacing = 14,
                Children =
                {
                    new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Children = { ok, cancel } },
                },
            },
        };
        ok.Click += (_, _) => { result = true; win.Close(); };
        cancel.Click += (_, _) => win.Close();
        if (Owner is { } o) await win.ShowDialog(o); else win.Show();
        return result;
    }

    public async Task<bool> ResolveConflictsAsync(ConflictVm conflict)
    {
        var dlg = new ConflictDialog { DataContext = conflict };
        if (Owner is { } o) await dlg.ShowDialog(o);
        return dlg.Chosen;
    }

    public async Task<string?> PickOpenFileAsync()
    {
        if (Owner is not { } o) return null;
        var r = await o.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = L.T("app.file.open_title"), AllowMultiple = false, FileTypeFilter = [Json] });
        return r.Count > 0 ? r[0].TryGetLocalPath() : null;
    }

    public async Task<string?> PickSaveFileAsync(string? suggestedName)
    {
        if (Owner is not { } o) return null;
        var r = await o.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = L.T("app.file.save_title"), SuggestedFileName = suggestedName ?? "profile.json", DefaultExtension = "json", FileTypeChoices = [Json],
        });
        return r?.TryGetLocalPath();
    }

    private readonly Dictionary<TransceiversVm, TransceiversWindow> _transceiverWindows = new();

    public void ShowTransceivers(TransceiversVm vm)
    {
        if (_transceiverWindows.TryGetValue(vm, out var open))
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        var win = new TransceiversWindow { DataContext = vm };
        void Raise() => Owner?.Activate();
        vm.EndpointOpened += Raise;
        win.Closed += (_, _) => { _transceiverWindows.Remove(vm); vm.EndpointOpened -= Raise; };
        _transceiverWindows[vm] = win;
        if (Owner is { } o) win.Show(o); else win.Show();
    }

    public async Task ShowSteamVrSettingsAsync(SteamVrSettingsVm vm)
    {
        var dlg = new SteamVrSettingsDialog { DataContext = vm };
        if (Owner is { } o) await dlg.ShowDialog(o);
    }

    public async Task<AddKindVm?> PickEndpointKindAsync(AddEndpointVm vm)
    {
        var win = new AddEndpointWindow { DataContext = vm };
        if (Owner is { } o) await win.ShowDialog(o); else return null;
        return vm.Chosen;
    }
}
