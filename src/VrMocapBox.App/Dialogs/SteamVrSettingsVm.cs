using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.App.Services;

namespace VrMocapBox.App.Dialogs;

/// <summary>Tools -> SteamVR settings panel (VMB driver install + steamvr.vrsettings editor).</summary>
public sealed partial class SteamVrSettingsVm : ObservableObject
{
    private readonly IDialogService _dialogs;
    private readonly Func<SteamVrSettingsEditor?> _editorFactory;
    private readonly Func<bool> _isRunning;

    public SteamVrSettingsVm(IDialogService dialogs, Func<SteamVrSettingsEditor?>? editorFactory = null, Func<bool>? isRunning = null, VmbDriverVm? driver = null)
    {
        _dialogs = dialogs;
        Driver = driver;
        _isRunning = isRunning ?? SteamVrSettingsEditor.IsSteamVrRunning;
        _editorFactory = editorFactory ?? DefaultEditor;
        Refresh();
    }

    /// <summary>VMB driver section; null hides it (e.g. smoke tests).</summary>
    public VmbDriverVm? Driver { get; }
    public bool HasDriver => Driver is not null;

    private static SteamVrSettingsEditor? DefaultEditor()
    {
        var steam = SteamVrSettingsEditor.FindSteamPath();
        var file = steam is null ? null : SteamVrSettingsEditor.FindSettingsFile(steam);
        return file is null ? null : new SteamVrSettingsEditor(file);
    }

    [ObservableProperty] private string _filePath = L.T("app.steamvr.not_found");
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] private string _blockReason = "";
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _canModify;
    [ObservableProperty] private bool _canRestore;
    [ObservableProperty] private bool _hasBlockReason;

    [RelayCommand]
    public void Refresh()
    {
        var editor = _editorFactory();
        bool running = _isRunning();
        if (editor is null)
        {
            FilePath = L.T("app.steamvr.steam_not_found");
            StatusText = "";
            BlockReason = L.T("app.steamvr.no_steam_path");
        }
        else
        {
            FilePath = editor.FilePath;
            try
            {
                var s = editor.ReadState();
                string F(object? v) => v?.ToString() ?? L.T("app.steamvr.unset");
                StatusText = $"steamvr.requireHmd = {F(s.RequireHmd)}\nsteamvr.forcedDriver = {F(s.ForcedDriver)}\nsteamvr.activateMultipleDrivers = {F(s.ActivateMultipleDrivers)}\ndriver_null.enable = {F(s.NullDriverEnabled)}\n{L.F("app.steamvr.backup", editor.HasBackup ? L.T("app.steamvr.backup_yes") : L.T("app.steamvr.backup_no"))}";
            }
            catch (Exception ex) { StatusText = L.F("app.steamvr.read_failed", ex.Message); }
            BlockReason = running ? L.T("app.steamvr.running_block") : "";
        }
        HasBlockReason = BlockReason.Length > 0;
        CanModify = editor is not null && !running;
        CanRestore = CanModify && editor!.HasBackup;
    }

    private async Task RunAsync(string what, Action<SteamVrSettingsEditor> action)
    {
        var editor = _editorFactory();
        if (editor is null) return;
        if (_isRunning()) { Refresh(); return; }
        if (!await _dialogs.ConfirmAsync(L.T("app.steamvr.confirm_title"), L.F("app.steamvr.confirm_message", what, editor.FilePath))) return;
        try
        {
            action(editor);
            Message = L.F("app.steamvr.done", what);
        }
        catch (Exception ex) { Message = L.F("app.steamvr.failed", ex.Message); }
        Refresh();
    }

    [RelayCommand] private Task NoHmd() => RunAsync(L.T("app.steamvr.action_no_hmd"), e => e.ApplyNoHmd());
    [RelayCommand] private Task NullHmd() => RunAsync(L.T("app.steamvr.action_null_hmd"), e => e.ApplyNullHmd());
    [RelayCommand] private Task Restore() => RunAsync(L.T("app.steamvr.action_restore"), e => { if (!e.Restore()) throw new InvalidOperationException(L.T("app.steamvr.no_backup")); });
}
