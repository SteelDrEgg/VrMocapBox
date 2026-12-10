using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Endpoints;
using VrMocapBox.App.Services;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Shell;

/// <summary>An entry of the Options / Language menu.</summary>
public sealed record LanguageItemVm(string Code, string NativeName, bool IsCurrent);

/// <summary>
/// View model of the main window: title bar state (profile name, status, run/stop), the two endpoint panels with their shared selection,
/// the detail area of the selected endpoint and the menu commands.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IShellActions, IDisposable
{
    private readonly IDialogService _dialogs;
    private readonly AppPreferencesStore? _preferencesStore;
    private readonly IEnvironmentState _environment;
    private int _seenTopology = -1, _seenRoutes = -1, _seenEntries = -1;
    private int _tick;
    private string? _pageKey;      // the detail page to keep when the selection / endpoint instance changes
    private bool _syncing;         // cards are being rebuilt: selection changes are not user selections
    private bool _clearingOther;   // the other panel's selection is being cleared

    /// <param name="preferencesStore">Where preferences are saved (null = never write, e.g. smoke tests and screenshots).</param>
    /// <param name="environment">SteamVR / driver / firewall facts for the hints (null = none known: no hints, the firewall menu item is hidden).</param>
    /// <param name="openUri">Opens a URI with the shell (null = the real shell; smoke tests record instead).</param>
    public MainViewModel(EngineHost host, IDialogService dialogs, ProfileSession session, AppPreferencesStore? preferencesStore = null, AppPreferences? preferences = null,
        IEnvironmentState? environment = null, Action<string>? openUri = null)
    {
        Host = host; _dialogs = dialogs; Session = session;
        _preferencesStore = preferencesStore;
        Preferences = preferences ?? new AppPreferences();
        Routing = new RoutingService(host);
        Ui = EndpointUiRegistry.CreateDefault();
        environment ??= new NoEnvironmentState();
        _environment = environment;
        Navigator = new AppNavigator(dialogs, host, environment, () => EndpointInfo.NetworkListenPorts(Host.Engine, Host.Registry), status => StatusText = status, SelectEndpoint, openUri);
        Sources = new EndpointPanelVm(true, host, Routing, dialogs, environment, Navigator, Ui, this);
        Outputs = new EndpointPanelVm(false, host, Routing, dialogs, environment, Navigator, Ui, this);
        Sources.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EndpointPanelVm.SelectedCard)) OnPanelSelectionChanged(Sources, Outputs); };
        Outputs.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(EndpointPanelVm.SelectedCard)) OnPanelSelectionChanged(Outputs, Sources); };
        Languages = BuildLanguages();
        Loc.LanguageChanged += OnLanguageChanged;
        _theme = AppPreferences.NormalizeTheme(Preferences.Theme);
    }

    public EngineHost Host { get; }
    public ProfileSession Session { get; }
    public RoutingService Routing { get; }
    public EndpointUiRegistry Ui { get; }
    public EndpointPanelVm Sources { get; }
    public EndpointPanelVm Outputs { get; }
    public AppPreferences Preferences { get; private set; }
    /// <summary>Opens the targets of hint buttons and the Tools menu items.</summary>
    public INavigator Navigator { get; }
    /// <summary>False when there is no Windows Firewall: the Tools / Windows Firewall item is hidden.</summary>
    public bool IsFirewallSupported => _environment.FirewallAccess.IsSupported;

    /// <summary>The selected card of either panel (only one panel has a selection at a time).</summary>
    public EndpointCardVm? SelectedCard => Sources.SelectedCard ?? Outputs.SelectedCard;

    /// <summary>Detail pages of the current selection (null = nothing selected).</summary>
    [ObservableProperty] private DetailHostVm? _detail;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusText = "";
    /// <summary>Title of the OS window (task bar): "VrMocapBox - name *".</summary>
    [ObservableProperty] private string _windowTitle = "VrMocapBox";
    /// <summary>Profile name shown in the custom title bar: "name" or "name *" when there are unsaved changes.</summary>
    [ObservableProperty] private string _titleBarText = "";
    [ObservableProperty] private IReadOnlyList<LanguageItemVm> _languages;
    /// <summary>Options / Theme: <see cref="AppPreferences.ThemeLight"/>, <see cref="AppPreferences.ThemeDark"/> or null = follow the system.</summary>
    [ObservableProperty] private string? _theme;

    public bool HasDetail => Detail is not null;
    partial void OnDetailChanging(DetailHostVm? value)
    {
        if (Detail is { } old) { _pageKey = old.PreferredKey ?? _pageKey; old.Dispose(); }
    }
    partial void OnDetailChanged(DetailHostVm? value) => OnPropertyChanged(nameof(HasDetail));

    // ---- language ----

    private static IReadOnlyList<LanguageItemVm> BuildLanguages()
        => Loc.AvailableLanguages.Select(l => new LanguageItemVm(l.Code, l.NativeName, string.Equals(l.Code, Loc.Language, StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>Options / Language: switches the UI language and remembers the choice in the preferences.</summary>
    [RelayCommand]
    private void SetLanguage(string? code)
    {
        if (string.IsNullOrEmpty(code) || string.Equals(code, Loc.Language, StringComparison.OrdinalIgnoreCase)) return;
        Loc.Language = code;
        Preferences = Preferences with { Language = code };
        PersistPreferences();
    }

    /// <summary>Pages cache localized texts, so the detail host is rebuilt (same page key) when the language changes.</summary>
    private void OnLanguageChanged() => Avalonia.Threading.Dispatcher.UIThread.Post(RebuildForLanguage);

    private void RebuildForLanguage()
    {
        Languages = BuildLanguages();
        Sources.Relabel();
        Outputs.Relabel();
        if (SelectedCard is { } card) Detail = BuildDetail(card);
        UpdateTitles();
    }

    // ---- theme ----

    /// <summary>Options / Theme: "light", "dark" or "system"; applies it to the application and remembers it in the preferences.</summary>
    [RelayCommand]
    private void SetTheme(string? theme)
    {
        string? normalized = AppPreferences.NormalizeTheme(theme);
        ThemeSupport.Apply(normalized);
        if (normalized == Theme) return;
        Theme = normalized;
        Preferences = Preferences with { Theme = normalized };
        PersistPreferences();
    }

    private void PersistPreferences() => _preferencesStore?.Save(Preferences, out _);

    /// <summary>Remembers the splitter positions (called when the window closes).</summary>
    public void SaveLayout(LayoutPreferences layout)
    {
        Preferences = Preferences with { Layout = layout };
        PersistPreferences();
    }

    // ---- detail / selection ----

    private DetailHostVm BuildDetail(EndpointCardVm card) => Ui.CreateDetail(card.Context, Detail?.PreferredKey ?? _pageKey);

    private void OnPanelSelectionChanged(EndpointPanelVm panel, EndpointPanelVm other)
    {
        if (_syncing || _clearingOther) return;
        OnPropertyChanged(nameof(SelectedCard));
        if (panel.SelectedCard is { } card)
        {
            // one selection across both panels
            _clearingOther = true;
            try { other.SelectedCard = null; } finally { _clearingOther = false; }
            Detail = BuildDetail(card);
        }
        else if (other.SelectedCard is null) Detail = null;
    }

    /// <summary>Selects the source / output with the id (the users listed in the receivers / transmitters windows). No-op when it is gone.</summary>
    public void SelectEndpoint(string id, bool isSource)
    {
        Tick(true); // pending topology changes first
        var panel = isSource ? Sources : Outputs;
        if (panel.Cards.FirstOrDefault(c => c.Id == id) is { } card) panel.SelectedCard = card;
    }

    void IShellActions.RefreshNow() => Tick(true);
    void IShellActions.ShowPage(string key) => Detail?.SelectKey(key);
    void IShellActions.Report(string status) => StatusText = status;

    // ---- startup / profiles ----

    /// <summary>Loads the last profile (if any) and starts the engine.</summary>
    public void Initialize(ProfileConfig? initial = null)
    {
        var status = Session.Initialize(initial);
        if (status is not null) StatusText = status;
        IsRunning = Host.Engine.IsRunning;
        Tick(true);
    }

    [RelayCommand]
    private void ToggleRun()
    {
        if (Host.Engine.IsRunning) Host.Stop(); else Host.Start();
        IsRunning = Host.Engine.IsRunning;
    }

    [RelayCommand]
    private async Task NewProfile()
    {
        if (!await ConfirmDiscardAsync()) return;
        Session.New();
    }

    [RelayCommand]
    private async Task OpenProfile()
    {
        if (!await ConfirmDiscardAsync()) return;
        var path = await _dialogs.PickOpenFileAsync();
        if (path is null) return;
        var r = Session.Open(path);
        if (r.Ok) StatusText = r.Message!;
        else await _dialogs.MessageAsync(L.T("app.dialog.open_failed"), r.Message!);
    }

    [RelayCommand]
    private async Task SaveProfile()
    {
        if (Session.FilePath is null) { await SaveProfileAs(); return; }
        ShowSaveResult(Session.Save());
    }

    [RelayCommand]
    private async Task SaveProfileAs()
    {
        var path = await _dialogs.PickSaveFileAsync(Session.SuggestedFileName);
        if (path is null) return;
        ShowSaveResult(Session.SaveAs(path));
    }

    private void ShowSaveResult(ProfileResult r) => StatusText = r.Message ?? "";

    private async Task<bool> ConfirmDiscardAsync()
    {
        // Everything is autosaved to last.json; only warn when a named file has unsaved changes.
        if (Session.NeedsDiscardConfirmation)
            return await _dialogs.ConfirmAsync(L.T("app.dialog.unsaved_title"), L.T("app.dialog.unsaved_message"));
        return true;
    }

    [RelayCommand]
    private Task OpenSteamVrSettings() => Navigator.NavigateAsync(NavigationTarget.SteamVrSettings);

    /// <summary>Options / Receivers: the receivers window.</summary>
    [RelayCommand]
    private void OpenReceivers() => Navigator.ShowTransceivers(true);

    /// <summary>Options / Transmitters: the transmitters window.</summary>
    [RelayCommand]
    private void OpenTransmitters() => Navigator.ShowTransceivers(false);

    [RelayCommand]
    private Task CheckFirewall() => Navigator.NavigateAsync(NavigationTarget.FirewallCheck);

    [RelayCommand]
    private async Task ShowAbout() => await _dialogs.MessageAsync(L.T("app.about.title"), L.F("app.about.message", AppVersion.Display));

    // ---- periodic update (called from the UI thread at ~30 Hz) ----

    /// <summary>Marshalled UI refresh. Engine events only bump counters in <see cref="EngineHost"/>; everything is applied here.</summary>
    public void Tick(bool force = false)
    {
        _tick++;
        bool topology = force || _seenTopology != Host.TopologyVersion;
        if (topology) { _seenTopology = Host.TopologyVersion; SyncCards(); }

        bool routes = force || _seenRoutes != Host.RoutesVersion;
        bool entries = force || _seenEntries != Host.EntriesVersion;
        _seenRoutes = Host.RoutesVersion;
        _seenEntries = Host.EntriesVersion;
        bool slow = force || _tick % 15 == 0; // ~2 Hz
        Detail?.Tick(new DetailTick(force, slow, topology, routes, entries));

        if (slow)
        {
            Sources.Refresh();
            Outputs.Refresh();
            IsRunning = Host.Engine.IsRunning;
            UpdateTitles();
        }
        Session.Tick(); // debounced autosave
    }

    private void UpdateTitles()
    {
        WindowTitle = Session.Title;
        string name = Session.FilePath is null ? Loc.T("runtime.profile.untitled") : Path.GetFileName(Session.FilePath);
        TitleBarText = Session.IsDirty ? name + " *" : name;
    }

    /// <summary>
    /// Rebuilds the cards after a topology change. The selection is restored by id; the detail pages are rebuilt only when the selected
    /// endpoint instance changed (an edit or a replaced endpoint), so unrelated changes do not discard unapplied edits.
    /// </summary>
    private void SyncCards()
    {
        var before = SelectedCard;
        _syncing = true;
        try { Sources.Sync(); Outputs.Sync(); }
        finally { _syncing = false; }
        var after = SelectedCard;
        OnPropertyChanged(nameof(SelectedCard));
        if (!ReferenceEquals(before, after)) Detail = after is null ? null : BuildDetail(after);
    }

    public void Dispose()
    {
        Loc.LanguageChanged -= OnLanguageChanged;
        Detail?.Dispose();
        Session.Autosave();
    }
}
