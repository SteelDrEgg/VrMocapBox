using System.Globalization;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Dialogs;
using VrMocapBox.App.Endpoints.Common;
using VrMocapBox.App.Services;
using VrMocapBox.App.Shell;
using VrMocapBox.App.Transceivers;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.App;

public partial class App : Application
{
    public override void Initialize()
    {
        L.EnsureRegistered(); // App locale files (Tr / Loc.T need them before the first window)
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (Program.ScreenshotDir is { } shotDir) { VrMocapBox.App.Services.ScreenshotMode.Run(desktop, shotDir); base.OnFrameworkInitializationCompleted(); return; }
            bool smoke = Program.SmokeTest;

            // Preferences and language come first: the window reads localized texts while it is created.
            // Smoke tests never touch the real preferences file.
            AppPreferencesStore? store = smoke ? null : new AppPreferencesStore(RuntimePaths.Default);
            var prefs = store?.Load() ?? new AppPreferences();
            Loc.AddOverrideDirectory(Path.Combine(AppContext.BaseDirectory, "locales"));
            Loc.Language = smoke ? "zh-CN" : AppPreferences.ResolveLanguage(prefs.Language, CultureInfo.CurrentUICulture, Loc.AvailableLanguages);
            VrMocapBox.App.Shell.ThemeSupport.Apply(prefs.Theme);

            var services = new RuntimeServices(startDriver: true);
            var host = new EngineHost(services, ownsServices: true);
            var window = new MainWindow();
            IDialogService dialogs = smoke ? new AutoDialogService() : new DialogService(() => window);
            // smoke tests never read or change the real firewall and never launch Steam / Windows Security
            IFirewallAccess firewall = smoke ? new SmokeFirewallAccess() : new WindowsFirewallAccess();
            var environment = EnvironmentState.CreateDefault(services, firewall);
            var openedUris = new List<string>();
            var vm = new MainViewModel(host, dialogs, new ProfileSession(host, autosave: !smoke), store, prefs, environment, smoke ? openedUris.Add : null);
            window.DataContext = vm;
            window.Attach(vm);
            desktop.MainWindow = window;
            desktop.Exit += (_, _) => { vm.Dispose(); environment.Dispose(); host.Dispose(); };
            vm.Initialize(smoke ? SmokeProfile() : null);
            if (smoke) RunSmoke(desktop, vm, host, environment, (AutoDialogService)dialogs, (SmokeFirewallAccess)firewall, openedUris);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private static readonly List<Avalonia.Controls.Window> _smokeDialogs = new();
    private const int SmokeReceivePort = 39540;

    // The smoke profile deliberately uses Chinese names (CJK paths through the UI); see the allowlist in the App localization test.
    private static ProfileConfig SmokeProfile()
    {
        var none = System.Text.Json.JsonSerializer.SerializeToElement(new { });
        // a real network port for the receiver: the firewall hint needs one (the smoke firewall reports it as blocked until the fix ran)
        return new ProfileConfig
        {
            Receivers = [new("smoke-rx", "vmc", "Smoke 接收器", SmokeReceivePort)],
            Transmitters = [new("smoke-tx", "vmc", "Smoke 发射器", "127.0.0.1", 39539, 30)],
            Sources = [new("smoke-in", "vmc-pose", "Smoke 输入", none, "smoke-rx")],
            Outputs = [new("smoke-out", "vmc-pose", "Smoke 输出", none, "smoke-tx")],
        };
    }

    private static bool HasText(IClassicDesktopStyleApplicationLifetime desktop, string text)
        => desktop.MainWindow!.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Any(t => t.Text == text);

    private static void Require(bool condition, string what)
    {
        if (!condition) throw new Exception("smoke: " + what);
    }

    /// <summary>Exercises the shell (panels, selection, add / settings / routing / delete, language, receivers window, firewall hint and navigator) for ~5 s, then exits with code 0.</summary>
    private static void RunSmoke(IClassicDesktopStyleApplicationLifetime desktop, MainViewModel vm, EngineHost host, IEnvironmentState environment, AutoDialogService dialogs,
        SmokeFirewallAccess firewall, List<string> openedUris)
    {
        int step = 0, waited = 0;
        Func<bool>? waitFor = null; // the background environment checks need a moment: the script pauses until the condition holds
        TransceiversVm? rxWin = null;
        HintsVm? Hints() => rxWin?.Items.FirstOrDefault(i => i.Id == "smoke-rx")?.Hints;
        string? addedSource = null, addedSource2 = null, addedOutput = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            try
            {
                if (waitFor is not null)
                {
                    if (!waitFor())
                    {
                        if (++waited > 50) throw new Exception($"timed out waiting (before step {step + 1})");
                        return;
                    }
                    waitFor = null; waited = 0;
                }
                step++;
                if (step == 2)
                {
                    // feed the pose input directly (the receiver socket is not needed for the shell checks)
                    var src = (FrameStore<PoseFrame>)host.Engine.FindSource("smoke-in")!.Frames;
                    long now = System.Diagnostics.Stopwatch.GetTimestamp();
                    foreach (var b in new[] { HumanBone.Hips, HumanBone.LeftHand, HumanBone.LeftIndexProximal })
                        src.Working.SetBone(b, RigidTransform.Identity, now);
                    src.Working.SetRoot(RigidTransform.Identity, now);
                    src.Publish();
                    vm.Sources.SelectedCard = vm.Sources.Cards.First(c => c.Id == "smoke-in");
                    Require(vm.Detail is not null && vm.SelectedCard?.Id == "smoke-in", "selecting a source builds its detail");
                    // the receivers window asks the environment about the receiver's port; wait for the (fake) blocked firewall to show up as a hint
                    rxWin = new TransceiversVm(host, new TransceiverService(host), environment, vm.Navigator, true, vm.SelectEndpoint);
                    rxWin.Select("smoke-rx");
                    Require(Hints() is not null && rxWin.Selected?.Id == "smoke-rx" && rxWin.Selected.Users.Count == 1, "the receiver shows its user and has a hints extra");
                    environment.RefreshNow();
                    waitFor = () => { vm.Tick(true); rxWin.Refresh(); return Hints()?.Items is [_]; };
                }
                if (step == 3)
                {
                    // the structured firewall hint offers the fix through the navigator
                    var hint = Hints()!.Items.Single();
                    Require(hint.Text.StartsWith(L.T("runtime.firewall.status.blocked")) && hint.Buttons.Count == 1 && hint.Buttons[0].IsPrimary, "firewall hint shown with its fix button");
                    hint.Buttons[0].Command.Execute(null); // confirmation (auto-accepted) -> fake elevated fix -> re-check
                    waitFor = () => { vm.Tick(true); rxWin!.Refresh(); return firewall.AllowCalls == 1 && Hints()!.Items.Count == 0; };
                }
                if (step == 6)
                {
                    Require(firewall.AllowCalls == 1, "firewall fix ran once and the hint went away");
                    Require(dialogs.Confirmations.Count == 1, "firewall fix asked for confirmation");
                    dialogs.Confirmations.Clear();
                    vm.CheckFirewallCommand.Execute(null); // Tools / Windows Firewall: "allowed" -> message
                    waitFor = () => dialogs.Messages.Count == 1;
                }
                if (step == 7)
                {
                    Require(firewall.AllowCalls == 1 && dialogs.Messages.Count == 1, "firewall menu check shows the allowed state");
                    vm.Navigator.NavigateAsync(NavigationTarget.StartSteamVr).GetAwaiter().GetResult();
                    vm.Navigator.NavigateAsync(NavigationTarget.FirewallSettings).GetAwaiter().GetResult();
                    Require(openedUris.SequenceEqual([AppNavigator.StartSteamVrUri, AppNavigator.FirewallSettingsUri]), "navigator opened the Steam and firewall URIs");
                    // Options / Receivers and Transmitters ask the dialog service for their windows
                    vm.OpenReceiversCommand.Execute(null);
                    vm.OpenTransmittersCommand.Execute(null);
                    Require(dialogs.Transceivers.SequenceEqual([true, false]), "the options menu opens the receivers and transmitters windows");
                }
                if (step == 3)
                {
                    // instantiate every dialog and window once so XAML/binding problems surface
                    var conflict = new ConflictVm("A", "B", [new RouteConflict("out", PoseType.Instance.TryGetKey("Hips", out var hips) ? hips : default, "x", "y"),
                        new RouteConflict("out", PoseType.Instance.TryGetKey("LeftHand", out var lh) ? lh : default, "x", "y")], id => id, PoseType.Instance.GroupPath);
                    _smokeDialogs.Add(new ConflictDialog { DataContext = conflict });
                    _smokeDialogs.Add(new SteamVrSettingsDialog { DataContext = new SteamVrSettingsVm(dialogs, driver: new VmbDriverVm(dialogs, new DefaultVmbDriverBackend(VrMocapBox.Adapters.Vmt.VmbDriverInstaller.CreateDefault(), host.Driver))) });
                    _smokeDialogs.Add(new TransceiversWindow { DataContext = rxWin });
                    _smokeDialogs.Add(new AddEndpointWindow { DataContext = new AddEndpointVm(true, vm.Sources.AddKinds) });
                    _smokeDialogs.Add(new TransceiversWindow { DataContext = new TransceiversVm(host, new TransceiverService(host), environment, vm.Navigator, false, vm.SelectEndpoint) });
                    foreach (var dlg in _smokeDialogs) dlg.Show();
                }
                if (step == 7) foreach (var dlg in _smokeDialogs) dlg.Close();
                if (step == 9)
                {
                    // edit = recreate with the same id; routes and the receiver attachment must survive
                    host.ReplaceSource("smoke-in", "Smoke 输入 (已编辑)", System.Text.Json.JsonSerializer.SerializeToElement(new { }));
                    vm.Tick(true);
                    Require(vm.Sources.Cards.Any(c => c.Name == "Smoke 输入 (已编辑)"), "the source card follows a rebuilt endpoint");
                    Require(host.Engine.ReceiverOf("smoke-in") == "smoke-rx", "the rebuilt source stays on its receiver");
                }
                vm.Tick();
                if (step == 4)
                {
                    // source -> routing page
                    if (vm.Detail is null || !vm.Detail.SelectKey("routing") || vm.Detail.SelectedPage is not SourceRoutingPage)
                        throw new Exception("source routing page not available");
                }
                if (step == 5 && vm.Detail?.SelectedPage is SourceRoutingPage d)
                {
                    // the tree comes from the source's entries; only outputs of the same type get a column
                    Require(d.Columns.Count == 1 && d.Columns[0].Id == "smoke-out", "source routing page has a column for the pose output");
                    Require(d.Roots.SelectMany(r => r.Leaves()).Count() == 4, "source routing page lists the four published entries");
                    // route every top-level node (groups are "select all") to the output through the same path the checkbox uses
                    foreach (var root in d.Roots.ToList())
                        d.SetRoutedAsync(root, host.Engine.FindOutput("smoke-out")!, true).GetAwaiter().GetResult();
                    Require(host.Engine.Routes.GetRoutesForOutput("smoke-out").Count == 4, "group checkboxes select all entries");
                }
                if (step == 8)
                {
                    // selecting an output clears the source selection (one selection across both panels); the "routing" page key is kept
                    vm.Outputs.SelectedCard = vm.Outputs.Cards.First();
                    Require(vm.Sources.SelectedCard is null && vm.SelectedCard?.Id == "smoke-out", "selection must move to the output");
                    if (vm.Detail?.SelectedPage is not OutputRoutingPage) throw new Exception("output routing page not selected");
                }
                if (step == 10 && vm.Detail is { } det)
                {
                    // settings page: edit, revert, edit again, apply (renames the output)
                    det.SelectKey("settings");
                    var sp = det.SelectedPage as SettingsPage ?? throw new Exception("settings page not available");
                    Require(sp.Transceiver is { IsReceiver: false } && sp.Transceiver.Selected?.Id == "smoke-tx", "the output's settings page shows its transmitter");
                    sp.Name = "Smoke 输出 (已改名)";
                    if (!sp.IsDirty) throw new Exception("settings page should be dirty");
                    sp.RevertCommand.Execute(null);
                    if (sp.IsDirty || sp.Name != "Smoke 输出") throw new Exception("revert failed: " + sp.Name);
                    sp.Name = "Smoke 输出 (已改名)";
                    if (!sp.TryApply()) throw new Exception("apply failed: " + sp.Error);
                }
                if (step == 11)
                {
                    if (host.Engine.FindOutput("smoke-out")?.Name != "Smoke 输出 (已改名)") throw new Exception("output was not renamed");
                    if (vm.Detail?.SelectedPage is not SettingsPage { IsDirty: false } sp2 || sp2.Name != "Smoke 输出 (已改名)")
                        throw new Exception("settings page was not kept after apply: " + vm.Detail?.SelectedPage?.Key);
                    Require(vm.Outputs.SelectedCard?.Name == "Smoke 输出 (已改名)", "output card follows the rename");
                    // the transmitter dropdown applies immediately: "New..." creates a transmitter and attaches the output, choosing the old one goes back
                    var picker = sp2.Transceiver!;
                    picker.Choose(picker.Choices.First(c => c.Kind == TransceiverChoiceKind.New));
                    string? created = host.Engine.TransmitterOf("smoke-out");
                    Require(created is not null && created != "smoke-tx" && picker.Selected?.Id == created, "New... attaches a freshly created transmitter");
                    picker.Choose(picker.Choices.First(c => c.Id == "smoke-tx"));
                    Require(host.Engine.TransmitterOf("smoke-out") == "smoke-tx", "choosing a transmitter attaches it immediately");
                    picker.Choose(picker.Choices.First(c => c.Kind == TransceiverChoiceKind.Manage));
                    Require(picker.Selected?.Id == "smoke-tx", "Manage... leaves the attachment alone");
                    // the receivers / transmitters logic: unused ones can be removed, used ones cannot
                    var txWin = new TransceiversVm(host, new TransceiverService(host), environment, vm.Navigator, false, vm.SelectEndpoint);
                    var unused = txWin.Items.First(i => i.Id == created);
                    Require(unused.IsUnused && unused.RemoveCommand.CanExecute(null), "the new transmitter is unused and can be removed");
                    Require(!txWin.Items.First(i => i.Id == "smoke-tx").RemoveCommand.CanExecute(null), "a transmitter in use cannot be removed");
                    unused.RemoveCommand.Execute(null);
                    Require(host.Engine.FindTransmitter(created!) is null, "the unused transmitter was removed");
                    // inline validation: a bad port shows an error and cannot be applied
                    var item = txWin.Items.First(i => i.Id == "smoke-tx");
                    item.PortText = "abc";
                    Require(item.HasError && !item.ApplyCommand.CanExecute(null), "an invalid port is reported inline");
                    item.PortText = "39600";
                    Require(!item.HasError && item.ApplyCommand.CanExecute(null), "a valid port can be applied");
                    item.ApplyCommand.Execute(null);
                    Require(host.Engine.FindTransmitter("smoke-tx")!.Settings.Port == 39600 && host.Engine.TransmitterOf("smoke-out") == "smoke-tx", "editing a transmitter keeps its users");
                    // a user in the list selects its endpoint
                    item.Users.Single().OpenCommand.Execute(null);
                    Require(vm.SelectedCard?.Id == "smoke-out", "clicking a user selects the endpoint");
                    vm.SetLanguageCommand.Execute("en-US");
                }
                if (step == 12)
                {
                    if (vm.Detail?.SelectedPage?.Key != "settings" || vm.Detail.Pages[0].Title != "Status")
                        throw new Exception("detail was not rebuilt for en-US: " + vm.Detail?.Pages[0].Title);
                    // {l:Tr} bindings and panel titles follow the language too
                    if (!HasText(desktop, "Name")) throw new Exception("Tr binding did not switch to en-US");
                    Require(HasText(desktop, "Sources") && vm.Outputs.Title == "Outputs", "panel titles did not switch to en-US");
                    Require(HasText(desktop, "Start") && HasText(desktop, "Stop"), "title bar Tr bindings did not switch to en-US");
                    Require(vm.Languages.Count >= 2 && vm.Languages.Single(l => l.IsCurrent).Code == "en-US", "language menu state");
                    vm.SetThemeCommand.Execute("dark");
                    Require(vm.Theme == "dark" && Application.Current!.RequestedThemeVariant == Avalonia.Styling.ThemeVariant.Dark, "theme switches to dark");
                    vm.SetThemeCommand.Execute("system");
                    Require(vm.Theme is null && Application.Current!.RequestedThemeVariant == Avalonia.Styling.ThemeVariant.Default, "theme follows the system again");
                    vm.SetLanguageCommand.Execute("zh-CN");
                }
                if (step == 14)
                {
                    int routes = host.Engine.Routes.GetRoutesForOutput("smoke-out").Count;
                    if (routes != 4 || vm.Detail?.SelectedPage?.Key != "settings" || vm.Detail.Pages[0].Title != "状态") throw new Exception($"unexpected routes={routes} / page={vm.Detail?.SelectedPage?.Key}");
                    if (!HasText(desktop, "名称")) throw new Exception("Tr binding did not switch back to zh-CN");
                    Require(HasText(desktop, "启动") && !HasText(desktop, "Start"), "title bar Tr bindings did not switch back to zh-CN");
                    vm.Detail.SelectKey("routing");
                    if (vm.Detail.SelectedPage is not OutputRoutingPage { Roots.Count: > 0 }) throw new Exception("output routing page is empty");
                }
                if (step == 15)
                {
                    // "+" on the sources panel (twice): unique default names, attached to the existing receiver, selected, settings page shown
                    var kind = vm.Sources.AddKinds.First(k => k.Kind == "vmc-tracker");
                    Require(kind.TypeLabel == TrackerType.Instance.Label && kind.HasDescription, "the add window shows the type and a description of each kind");
                    // "+" opens the add window (the smoke dialog service closes it without choosing, so nothing is added)
                    int before = host.Engine.Sources.Count;
                    vm.Sources.OpenAddCommand.Execute(null);
                    var addWin = dialogs.AddWindows.LastOrDefault();
                    Require(addWin is { IsSource: true } && host.Engine.Sources.Count == before, "the add button opens the add window");
                    Require(addWin!.SelectedCategory?.Category == EndpointCategory.Face && addWin.Categories.Count == 3
                        && addWin.Categories.Single(c => c.Category == EndpointCategory.Motion).Kinds.Contains(kind), "the add window groups the kinds by category");
                    vm.Sources.AddCommand.Execute(kind);
                    addedSource = vm.Sources.SelectedCard?.Id;
                    vm.Sources.AddCommand.Execute(kind);
                    addedSource2 = vm.Sources.SelectedCard?.Id;
                    Require(addedSource is not null && addedSource2 is not null && addedSource != addedSource2, "added sources are selected");
                    var names = host.Engine.Sources.Select(s => s.Name).ToList();
                    Require(names.Distinct().Count() == names.Count, "default source names are unique: " + string.Join(", ", names));
                    Require(host.Engine.ReceiverOf(addedSource!) == "smoke-rx" && host.Engine.ReceiverOf(addedSource2!) == "smoke-rx", "added protocol sources use the existing receiver");
                    Require(vm.Detail?.SelectedPage?.Key == "settings" && vm.Outputs.SelectedCard is null, "added source opens its settings page and clears the output selection");
                }
                if (step == 16)
                {
                    // "+" on the outputs panel: selecting it clears the source selection
                    vm.Outputs.AddCommand.Execute(vm.Outputs.AddKinds.First(k => k.Kind == "vmc-pose"));
                    addedOutput = vm.Outputs.SelectedCard?.Id;
                    Require(addedOutput is not null && vm.Sources.SelectedCard is null, "added output replaces the selection");
                    Require(vm.Detail?.SelectedPage?.Key == "settings", "added output opens its settings page");
                    Require(host.Engine.TransmitterOf(addedOutput!) == "smoke-tx", "the added output uses the existing transmitter");
                    Require(vm.Outputs.Cards.Select(c => c.Name).Distinct().Count() == vm.Outputs.Cards.Count, "default output names are unique");
                }
                if (step == 17)
                {
                    // trash: confirmation is auto-accepted by the smoke dialog service; the selection and detail go away
                    int outputs = vm.Outputs.Cards.Count;
                    vm.Outputs.DeleteCommand.Execute(null);
                    Require(dialogs.Confirmations.Count == 1 && vm.Outputs.Cards.Count == outputs - 1 && host.Engine.FindOutput(addedOutput!) is null, "output deleted after confirmation");
                    Require(vm.Detail is null && vm.SelectedCard is null, "deleting the selected endpoint clears the detail");
                    vm.Sources.SelectedCard = vm.Sources.Cards.First(c => c.Id == addedSource);
                    vm.Sources.DeleteCommand.Execute(null);
                    Require(dialogs.Confirmations.Count == 2 && host.Engine.FindSource(addedSource!) is null, "source deleted after confirmation");
                    vm.Sources.SelectedCard = vm.Sources.Cards.First(c => c.Id == addedSource2);
                    vm.Sources.DeleteCommand.Execute(null);
                    Require(host.Engine.Sources.Count == 1 && vm.TitleBarText.Length > 0, "added sources removed");
                }
                if (step == 19)
                {
                    Program.SmokeExitCode = 0;
                    timer.Stop();
                    desktop.Shutdown(0);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("smoke: " + ex);
                timer.Stop();
                desktop.Shutdown(1);
            }
        };
        timer.Start();
    }
}
