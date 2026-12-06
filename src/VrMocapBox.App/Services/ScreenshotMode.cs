using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Avalonia.Styling;
using Avalonia.Threading;
using VrMocapBox.Adapters.Vmc;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.App.Endpoints.Common;
using VrMocapBox.App.Endpoints.Vmc;
using VrMocapBox.App.Endpoints.Vmt;
using VrMocapBox.App.Detail;
using VrMocapBox.App.Dialogs;
using VrMocapBox.App.Localization;
using VrMocapBox.App.Shell;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Services;

/// <summary>An in-memory source that publishes fake channels without any network access (screenshot mode only).</summary>
internal sealed class FakeSource : ISource
{
    private readonly JsonElement _settings;
    private readonly List<(ChannelDescriptor D, int Seed)> _chans = new();
    private SourceStatus _status;

    public FakeSource(string id, string name, string kind, int port, double pps)
    {
        Id = id; Name = name; Kind = kind;
        _settings = JsonSerializer.SerializeToElement(new { port, loopbackOnly = false });
        _status = new SourceStatus(EndpointState.Running, null, pps, 0, kind == "steamvr" ? SourceRateUnit.Frames : SourceRateUnit.Packets);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind { get; }
    public ChannelStore Store { get; } = new();
    public SourceStatus Status => _status;
    public void Start() { }
    public void Stop() { }
    public void Dispose() { }
    public JsonElement GetSettings() => _settings.Clone();

    public void Add(ChannelDescriptor d) { Store.Declare(d); _chans.Add((d, _chans.Count + 1)); }

    public void AddBones(IEnumerable<string> bones) { foreach (var b in bones) Add(new ChannelDescriptor(ChannelPath.Body(b), ChannelType.BoneLocal)); }

    public void Update(double t)
    {
        foreach (var (d, seed) in _chans)
        {
            float ph = (float)(t * (0.4 + seed % 7 * 0.13)) + seed;
            switch (d.Type)
            {
                case ChannelType.TrackedPose:
                    Store.WritePose(d, new TrackedPose(new Vector3(MathF.Sin(ph) * 0.8f, 1.1f + MathF.Cos(ph * 0.7f) * 0.3f, MathF.Cos(ph) * 0.6f),
                        Quaternion.CreateFromYawPitchRoll(ph, 0.2f, 0), null, null, TrackingState.Ok));
                    break;
                case ChannelType.BoneLocal:
                    Store.WriteBone(d, new BoneLocal(new Vector3(0, 0.1f, 0), Quaternion.CreateFromYawPitchRoll(MathF.Sin(ph) * 0.6f, MathF.Cos(ph * 1.3f) * 0.4f, MathF.Sin(ph * 0.5f) * 0.3f)));
                    break;
                default:
                    Store.WriteScalar(d, 0.5f + 0.5f * MathF.Sin(ph * 2));
                    break;
            }
        }
    }
}

internal static class ScreenshotMode
{
    private static readonly string[] Arkit =
    [
        "BrowDownLeft", "BrowDownRight", "BrowInnerUp", "BrowOuterUpLeft", "BrowOuterUpRight", "CheekPuff", "CheekSquintLeft", "CheekSquintRight",
        "EyeBlinkLeft", "EyeBlinkRight", "EyeLookDownLeft", "EyeLookDownRight", "EyeLookInLeft", "EyeLookInRight", "EyeLookOutLeft", "EyeLookOutRight",
        "EyeLookUpLeft", "EyeLookUpRight", "EyeSquintLeft", "EyeSquintRight", "EyeWideLeft", "EyeWideRight", "JawForward", "JawLeft", "JawOpen", "JawRight",
        "MouthClose", "MouthDimpleLeft", "MouthDimpleRight", "MouthFrownLeft", "MouthFrownRight", "MouthFunnel", "MouthLeft", "MouthLowerDownLeft",
        "MouthLowerDownRight", "MouthPressLeft", "MouthPressRight", "MouthPucker", "MouthRight", "MouthRollLower", "MouthRollUpper", "MouthShrugLower",
        "MouthShrugUpper", "MouthSmileLeft", "MouthSmileRight", "MouthStretchLeft", "MouthStretchRight", "MouthUpperUpLeft", "MouthUpperUpRight",
        "NoseSneerLeft", "NoseSneerRight", "TongueOut",
    ];

    /// <summary>Entry point called from <see cref="App"/>; runs the whole script on the UI thread and shuts the app down.</summary>
    public static void Run(IClassicDesktopStyleApplicationLifetime desktop, string dir)
    {
        _ = RunAsync(desktop, dir);
    }

    private static async Task RunAsync(IClassicDesktopStyleApplicationLifetime desktop, string dir)
    {
        int code = 0;
        try
        {
            Directory.CreateDirectory(dir);
            await Script(desktop, dir);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("screenshots: " + ex);
            code = 1;
        }
        Program.SmokeExitCode = code;
        desktop.Shutdown(code);
    }

    private static async Task Script(IClassicDesktopStyleApplicationLifetime desktop, string dir)
    {
        var host = new EngineHost(new RuntimeServices(startDriver: true), ownsServices: true);
        var window = new MainWindow { Width = 1280, Height = 800 };
        var dialogs = new DialogService(() => window);
        Loc.Language = "zh-CN";
        var vm = new MainViewModel(host, dialogs, new ProfileSession(host, autosave: false)); // no preferences store: nothing is read or written
        window.DataContext = vm;
        window.Attach(vm);
        desktop.MainWindow = window;
        vm.Initialize(new ProfileConfig([], [], [])); // never reads last.json
        var engine = host.Engine;

        // ---- fake sources ----
        var quest = new FakeSource("vmc-in-1", "Quest 全身追踪 (VMC)", "vmc", 39540, 60.2);
        quest.Add(new ChannelDescriptor(ChannelPath.Root, ChannelType.TrackedPose));
        quest.AddBones(HumanBones.All);
        foreach (var n in Arkit) quest.Add(new ChannelDescriptor(ChannelPath.Face(n), ChannelType.Scalar));

        var glove = new FakeSource("vmc-in-2", "手套 (VMC)", "vmc", 39541, 90.0);
        glove.AddBones(HumanBones.All.Where(b => b == "Hips" || b.Contains("Thumb") || b.Contains("Index") || b.Contains("Middle") || b.Contains("Ring") || b.Contains("Little")));

        var svr = new FakeSource("steamvr-in-1", "本机 SteamVR", "steamvr", 0, 60.0);
        (string Serial, string Name, DeviceClass Cls)[] devs =
        [
            ("VRLINKHMDQUEST3", "Meta Quest 3", DeviceClass.Hmd),
            ("LHR-1A2B3C4D", "Vive Tracker 3.0 (腰)", DeviceClass.Tracker),
            ("LHR-5E6F7A8B", "Vive Tracker 3.0 (左脚)", DeviceClass.Tracker),
            ("LHR-9C0D1E2F", "Valve Index 左手柄", DeviceClass.Controller),
        ];
        foreach (var (serial, name, cls) in devs)
            svr.Add(new ChannelDescriptor(ChannelPath.Device(serial), ChannelType.TrackedPose, new ChannelMetadata(name, serial, cls)));

        engine.AddSource(quest); engine.AddSource(glove); engine.AddSource(svr);

        // ---- outputs (real adapters, loopback UDP only) ----
        host.AddOutput("vmc", "Warudo (VMC)", JsonSerializer.SerializeToElement(new { host = "127.0.0.1", port = 39539, rateHz = 60 }));
        host.AddOutput("vmc", "VSeeFace 机器2 (VMC)", JsonSerializer.SerializeToElement(new { host = "127.0.0.1", port = 39549, rateHz = 30 }));
        // SteamVR output: saved rows (one sending, one with a type that SteamVR already registered differently, one disconnected)
        host.AddOutput("vmt", "SteamVR 输出", JsonSerializer.SerializeToElement(new
        {
            rateHz = 60,
            deviceType = 7,
            trackers = new object[]
            {
                new { index = 0, type = 7, path = "Device/LHR-1A2B3C4D", sending = true },
                new { index = 1, type = 2, path = "Device/LHR-5E6F7A8B", sending = false },
                new { index = 2, type = 7, path = "Device/LHR-9C0D1E2F", sending = false },
            },
        }));

        var all = engine.Outputs.ToList();
        var o1 = all[0].Id; var o2 = all[1].Id; var o3 = all[2].Id;
        var R = engine.Routes;
        // SteamVR output: all SteamVR devices (first, so the saved tracker rows are not unassigned by the other route changes)
        R.Apply(o3, svr.Id, svr.Store.Channels.Select(c => c.Path), ConflictResolution.ReplaceAll);
        // Warudo: everything from the Quest source
        R.Apply(o1, quest.Id, quest.Store.Channels.Select(c => c.Path), ConflictResolution.ReplaceAll);
        // VSeeFace: body + face from Quest, Hips and fingers from the glove source (Root/Hips mismatch -> warning)
        R.Apply(o2, quest.Id, quest.Store.Channels.Where(c => c.Path.IsRoot || c.Path.IsFace || (c.Path.IsBody && !c.Path.Leaf.Contains("Hips") && !IsFinger(c.Path.Leaf))).Select(c => c.Path), ConflictResolution.ReplaceAll);
        R.Apply(o2, glove.Id, glove.Store.Channels.Select(c => c.Path), ConflictResolution.ReplaceAll);

        // keep the fake data fresh
        var sw = Stopwatch.StartNew();
        var feed = new DispatcherTimer(TimeSpan.FromMilliseconds(25), DispatcherPriority.Normal, (_, _) =>
        {
            double t = sw.Elapsed.TotalSeconds;
            quest.Update(t); glove.Update(t); svr.Update(t);
        });
        feed.Start();

        window.Show();
        await Task.Delay(1800); // let output rates settle and VMT assign trackers
        // What the driver would report (after its first heartbeat, so a real driver's Alive does not start a new session):
        // 0..2 registered, plus an orphan (index 9, type 2) that becomes an unassigned row.
        host.Driver.Hub.SetRegistered("screenshots", [(0, 7), (1, 7), (2, 7), (9, 2)]);
        await Task.Delay(300);
        vm.Tick(true);
        vm.StatusText = L.F("app.status.added", "Warudo (VMC)"); // a sample message for the status bar

        // (a) source with tree expanded
        vm.Sources.SelectedCard = vm.Sources.Cards.First(s => s.Id == quest.Id);
        vm.Tick(true);
        vm.Detail!.SelectKey("routing");
        var sd = (SourceRoutingPage)vm.Detail.SelectedPage!;
        ExpandPath(sd.Roots, "Body", "LeftArm", "Fingers");
        ExpandPath(sd.Roots, "Face");
        ExpandPath(sd.Roots, "Face", "Eyes");
        await Settle(vm);
        Save(window, dir, "01-source-routing.png");

        // (a2) same source, Body collapsed so the face blendshape bars are visible
        sd.Roots.First(r => r.Name == "Body").IsExpanded = false;
        ExpandPath(sd.Roots, "Face", "Brows");
        ExpandPath(sd.Roots, "Face", "Mouth");
        ExpandPath(sd.Roots, "Face", "Eyes");
        await Settle(vm);
        Save(window, dir, "01b-source-face.png");

        // (b) output with Root/Hips warning
        vm.Outputs.SelectedCard = vm.Outputs.Cards.First(o => o.Id == o2);
        vm.Tick(true);
        vm.Detail!.SelectKey("routing");
        var od = (OutputRoutingPage)vm.Detail.SelectedPage!;
        foreach (var n in od.Roots.SelectMany(Flatten)) if (!n.IsLeaf && n.Name is "Body" or "LeftArm" or "Face") n.IsExpanded = true;
        await Settle(vm);
        Save(window, dir, "02-output-routing-warning.png");

        // (c) VMT output
        vm.Outputs.SelectedCard = vm.Outputs.Cards.First(o => o.Id == o3);
        vm.Tick(true);
        await Task.Delay(300);
        vm.Tick(true);
        vm.Detail!.SelectKey("routing");
        ((VmtTrackersPage)vm.Detail.SelectedPage!).UpdateAssignments();
        await Settle(vm);
        Save(window, dir, "03-output-vmt.png");

        // (c2) detail pages: settings of a VMC output, status of a VMC source
        vm.Outputs.SelectedCard = vm.Outputs.Cards.First(o => o.Id == o1);
        vm.Detail!.SelectKey("settings");
        await Settle(vm);
        Save(window, dir, "04-settings.png");
        vm.Sources.SelectedCard = vm.Sources.Cards.First(s => s.Id == quest.Id);
        vm.Detail!.SelectKey("status");
        await Settle(vm);
        Save(window, dir, "05-status.png");
        vm.Detail!.SelectKey("unknown_addresses");
        await Settle(vm);
        Save(window, dir, "05b-unknown-empty.png");

        // (c3) the unrecognized-address list of a real VMC source fed in memory (Decode only, no socket)
        using (var vmcSrc = new VmcSource("vmc-diag", "VMC", JsonSerializer.SerializeToElement(new { port = 0, loopbackOnly = true })))
        {
            foreach (var a in new[] { "/VMC/Ext/Cam", "/VMC/Ext/Light", "/VMC/Ext/Hmd/Pos", "/VMC/Ext/Setting/Color", "/VMC/Ext/Rcv", "/MyApp/Hand/Grip" })
                for (int i = 0; i < 40; i++) vmcSrc.Decode(new OscMessage(a, 1));
            var page = new UnknownAddressesPage(vmcSrc);
            page.Tick(DetailTick.ForceAll);
            await ShowAndSave(new Window { Width = 720, Height = 360, Padding = new Thickness(16),
                Background = Application.Current!.TryGetResource("AppPanelBrush", ThemeVariant.Light, out var bg) ? bg as Avalonia.Media.IBrush : null,
                Content = new UnknownAddressesPageView { DataContext = page } }, dir, "05c-unknown-list.png");
        }

        // (e) conflict dialog: glove fingers vs. Warudo, which the Quest source already feeds
        var conflicts = R.FindConflicts(o1, glove.Id, glove.Store.Channels.Select(c => c.Path));
        var cvm = new ConflictVm(glove.Name, all[0].Name, conflicts, id => engine.FindSource(id)?.Name ?? id);
        await ShowAndSave(new ConflictDialog { DataContext = cvm }, dir, "06-conflict-dialog.png");

        // (g) the main window in English and with the dark theme
        vm.Outputs.SelectedCard = vm.Outputs.Cards.First(o => o.Id == o1);
        vm.Detail!.SelectKey("settings");
        Loc.Language = "en-US";
        await Settle(vm);
        Save(window, dir, "08-en-US.png");
        vm.Sources.SelectedCard = vm.Sources.Cards.First(c => c.Id == quest.Id);
        vm.Detail!.SelectKey("status");
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        await Settle(vm);
        Save(window, dir, "09-dark.png");
        Application.Current.RequestedThemeVariant = ThemeVariant.Light;
        Loc.Language = "zh-CN";
        await Settle(vm);

        // (h) the "+" menu of the outputs panel (the flyout is an overlay popup; skipped with a warning if it does not render headless)
        var panels = window.GetVisualDescendants().OfType<EndpointPanelView>().ToList();
        var addButton = panels.Count > 1 ? panels[1].GetVisualDescendants().OfType<Button>().FirstOrDefault() : null;
        if (addButton != null)
        {
            addButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Settle(vm);
            Save(window, dir, "10-add-menu.png");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            await Settle(vm);
        }
        else Console.Error.WriteLine("screenshots: add button not found, skipping 10-add-menu.png");

        // (f) SteamVR settings
        // Prefer a short path at the drive root so the screenshot does not show the user's profile directory; fall back to %TEMP%.
        var tmp = Path.Combine(Path.GetPathRoot(Path.GetTempPath()) ?? Path.GetTempPath(), "vmb-shot-" + Guid.NewGuid().ToString("N")[..8]);
        try { Directory.CreateDirectory(tmp); }
        catch (Exception)
        {
            tmp = Path.Combine(Path.GetTempPath(), "vmb-shot-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tmp);
        }
        var vrs = Path.Combine(tmp, "steamvr.vrsettings");
        File.WriteAllText(vrs, """{ "steamvr": { "requireHmd": true, "activateMultipleDrivers": true }, "driver_null": { "enable": false } }""");
        try
        {
            var svm = new SteamVrSettingsVm(dialogs, () => new VrMocapBox.Adapters.Vmt.SteamVrSettingsEditor(vrs, () => false), () => false, new VmbDriverVm(dialogs, new FakeDriverBackend()));
            await ShowAndSave(new SteamVrSettingsDialog { DataContext = svm }, dir, "07-steamvr-settings.png");
        }
        finally { try { Directory.Delete(tmp, true); } catch (Exception) { } }

        feed.Stop();
        window.Close();
        host.Dispose();
    }

    /// <summary>Canned driver state for the screenshot: installed, running, room matrix from SteamVR.</summary>
    private sealed class FakeDriverBackend : IVmbDriverBackend
    {
        private const string Dir = @"C:\Users\me\AppData\Local\VrMocapBox\driver\vmb-0123456789ab";
        public VmbDriverStatus GetStatus() => new(VmbDriverState.Installed, true, @"C:\Steam\steamapps\common\SteamVR", null, "bundle", "0123456789ab", @"C:\Users\me\AppData\Local\VrMocapBox\driver", Dir,
            [new RegisteredVmbDriver(Dir, true, true)]);
        public VmbDriverOperationResult Install() => new(true, [], false, []);
        public VmbDriverOperationResult Uninstall() => new(true, [], false, []);
        public VmbDriverRuntimeStatus GetRuntime() => new() { ListenerOk = true, DriverAlive = true, DriverVersion = "1.0.0", InstallPath = Dir, SecondsSinceAlive = 0.5, MatrixSource = RoomMatrixSource.OpenVr };
        public bool IsSteamVrRunning() => true;
    }

    private static bool IsFinger(string bone) => new[] { "Thumb", "Index", "Middle", "Ring", "Little" }.Any(bone.Contains);

    private static IEnumerable<OutputNodeVm> Flatten(OutputNodeVm n) => new[] { n }.Concat(n.Children.SelectMany(Flatten));

    private static void ExpandPath(IEnumerable<ChannelNodeVm> level, params string[] names)
    {
        var cur = level;
        foreach (var name in names)
        {
            var n = cur.FirstOrDefault(x => x.Name == name) ?? throw new InvalidOperationException("tree node not found: " + name);
            n.IsExpanded = true;
            cur = n.Children;
        }
    }

    private static async Task Settle(MainViewModel vm)
    {
        for (int i = 0; i < 6; i++) { vm.Tick(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); await Task.Delay(80); }
    }

    private static async Task ShowAndSave(Window dlg, string dir, string file)
    {
        dlg.Show();
        await Task.Delay(300);
        Save(dlg, dir, file);
        dlg.Close();
    }

    private static void Save(Window w, string dir, string file)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
        using var frame = w.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame for " + file);
        var path = Path.Combine(dir, file);
        frame.Save(path);
        Console.WriteLine($"wrote {path} ({frame.PixelSize.Width}x{frame.PixelSize.Height})");
    }
}
