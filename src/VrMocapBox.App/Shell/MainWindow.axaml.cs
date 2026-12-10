using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Shell;

public partial class MainWindow : Window
{
    private const double SplitterThickness = 16;
    private const double DefaultSourcesRatio = 0.5;
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(33);

    private DispatcherTimer? _timer;
    private MainViewModel? _vm;
    private LayoutPreferences _layout = new();

    public MainWindow()
    {
        InitializeComponent();
        // While the client area extends into the chrome, the title bar is ours: on macOS the native traffic lights still sit over its
        // left end (reserve room for them), elsewhere Avalonia's drawn title bar is turned off (TitleBarDecorations="None") and our
        // own caption buttons take its place.
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsExtendedIntoWindowDecorationsProperty) UpdateCaptionButtons();
            else if (e.Property == WindowStateProperty) UpdateMaximizeIcon();
        };
        Opened += (_, _) => { UpdateCaptionButtons(); UpdateMaximizeIcon(); };
        Body.LayoutUpdated += OnFirstLayout;
        Closing += (_, _) => SaveLayout();
    }

    /// <summary>Starts the ~30 Hz UI refresh timer (engine events are only polled here, never touch the UI directly) and hooks up the language menu.</summary>
    public void Attach(MainViewModel vm, LayoutPreferences? layout = null)
    {
        _vm = vm;
        _layout = layout ?? vm.Preferences.LayoutOrDefault;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Languages)) RebuildLanguageMenu();
            else if (e.PropertyName == nameof(MainViewModel.Theme)) UpdateThemeMenu();
        };
        RebuildLanguageMenu();
        UpdateThemeMenu();
        _timer = new DispatcherTimer(TickInterval, DispatcherPriority.Background, (_, _) => vm.Tick());
        _timer.Start();
        Closing += (_, _) => _timer?.Stop();
    }

    // ---- title bar ----

    /// <summary>
    /// Empty title-bar space drags the window and a double click toggles maximize. Controls on top (the menu and buttons, marked with
    /// the <c>User</c> decoration role) handle their own clicks and mark the event handled, so this runs only for presses on the bare
    /// bar or its labels.
    /// </summary>
    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        // Presses inside the menu's popups bubble up here through the popup host. Starting a window drag would capture the
        // pointer and swallow the release that clicks the menu item, so only react to presses on this window's own visual tree,
        // and never on a menu item.
        if (e.Source is not Visual source || TopLevel.GetTopLevel(source) != this) return;
        if (source.FindAncestorOfType<MenuItem>(includeSelf: true) is not null) return;
        if (e.ClickCount == 2)
        {
            if (CanResize) WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }
        else BeginMoveDrag(e);
        e.Handled = true;
    }

    private void UpdateCaptionButtons()
    {
        bool extended = IsExtendedIntoWindowDecorations;
        CaptionButtons.IsVisible = extended && !OperatingSystem.IsMacOS();
        CaptionReserveLeft.Width = extended && OperatingSystem.IsMacOS() ? 76 : 0;
    }

    private void UpdateMaximizeIcon()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeIcon.IsVisible = !maximized;
        RestoreIcon.IsVisible = maximized;
    }

    private void OnMinimize(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnToggleMaximize(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    // ---- options / language ----

    /// <summary>One radio item per available language (native name, checked = current), rebuilt whenever the language list changes.</summary>
    private void RebuildLanguageMenu()
    {
        if (_vm is null) return;
        LanguageMenu.Items.Clear();
        foreach (var lang in _vm.Languages)
            LanguageMenu.Items.Add(new MenuItem
            {
                Header = lang.NativeName,
                ToggleType = MenuItemToggleType.Radio,
                IsChecked = lang.IsCurrent,
                GroupName = "language",
                Command = _vm.SetLanguageCommand,
                CommandParameter = lang.Code,
            });
    }

    /// <summary>Checks the Options / Theme item of the current theme (radio items do not follow a bound value on their own).</summary>
    private void UpdateThemeMenu()
    {
        if (_vm is null) return;
        ThemeSystemItem.IsChecked = _vm.Theme is null;
        ThemeLightItem.IsChecked = _vm.Theme == AppPreferences.ThemeLight;
        ThemeDarkItem.IsChecked = _vm.Theme == AppPreferences.ThemeDark;
    }

    // ---- layout (splitter positions) ----

    private void OnFirstLayout(object? sender, EventArgs e)
    {
        if (Body.Bounds.Height <= 0) return;
        Body.LayoutUpdated -= OnFirstLayout;
        ApplyLayout();
    }

    /// <summary>Restores the saved splitter positions: the detail card height and the sources / outputs ratio.</summary>
    private void ApplyLayout()
    {
        var rows = Body.RowDefinitions;
        double body = Body.Bounds.Height;
        if (_layout.DetailHeight is { } detail && body > 0)
        {
            double bottom = Math.Clamp(body - SplitterThickness - detail, rows[2].MinHeight, Math.Max(rows[2].MinHeight, body - SplitterThickness - rows[0].MinHeight));
            rows[2].Height = new GridLength(bottom);
        }
        double ratio = Math.Clamp(_layout.SourcesWidthRatio ?? DefaultSourcesRatio, 0.2, 0.8);
        Panels.ColumnDefinitions[0].Width = new GridLength(ratio, GridUnitType.Star);
        Panels.ColumnDefinitions[2].Width = new GridLength(1 - ratio, GridUnitType.Star);
    }

    /// <summary>Current splitter positions (also used when the window closes).</summary>
    public LayoutPreferences CaptureLayout()
    {
        double sources = Panels.ColumnDefinitions[0].ActualWidth, outputs = Panels.ColumnDefinitions[2].ActualWidth;
        double detail = Body.RowDefinitions[0].ActualHeight;
        return new LayoutPreferences(
            detail > 0 ? Math.Round(detail) : _layout.DetailHeight,
            sources + outputs > 0 ? Math.Round(sources / (sources + outputs), 3) : _layout.SourcesWidthRatio);
    }

    private void SaveLayout()
    {
        if (_vm is null || WindowState != WindowState.Normal) return;
        _vm.SaveLayout(CaptureLayout());
    }
}
