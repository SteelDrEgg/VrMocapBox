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
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.App.Endpoints.Common;
using VrMocapBox.App.Endpoints.Vmt;
using VrMocapBox.App.Dialogs;
using VrMocapBox.App.Shell;
using VrMocapBox.App.Transceivers;
using VrMocapBox.Core;
using VrMocapBox.Osc;
using VrMocapBox.Runtime;

namespace VrMocapBox.App.Services;

/// <summary>An in-memory SteamVR-like source that publishes fake trackers without any I/O (screenshot mode only).</summary>
internal sealed class FakeSource : ISource
{
    private readonly JsonElement _settings = JsonSerializer.SerializeToElement(new { rateHz = 60, excludeVirtual = true });
    private readonly List<(string Serial, int Seed)> _devices = new();

    public FakeSource(string id, string name)
    {
        Id = id; Name = name;
        Frames = new FrameStore<TrackerFrame>(TrackerType.Instance);
    }

    public string Id { get; }
    public string Name { get; }
    public string Kind => "steamvr";
    public FrameStore<TrackerFrame> Frames { get; }
    FrameStore ISource.Frames => Frames;
    public SourceStatus Status { get; } = new(EndpointState.Running, null, 60.0, SourceRateUnit.Frames);
    public void Start() { }
    public void Stop() { }
    public void Dispose() { }
    public JsonElement GetSettings() => _settings.Clone();

    public void Add(string serial, string name, DeviceClass cls)
    {
        Frames.Working.SetInfo(serial, cls, name);
        _devices.Add((serial, _devices.Count + 1));
    }

    public void Update(double t)
    {
        long now = Stopwatch.GetTimestamp();
        foreach (var (serial, seed) in _devices)
        {
            float ph = (float)(t * (0.4 + seed % 7 * 0.13)) + seed;
            Frames.Working.SetPose(serial, new TrackedPose(new Vector3(MathF.Sin(ph) * 0.8f, 1.1f + MathF.Cos(ph * 0.7f) * 0.3f, MathF.Cos(ph) * 0.6f),
                Quaternion.CreateFromYawPitchRoll(ph, 0.2f, 0), null, null, TrackingState.Ok), now);
        }
        Frames.Publish();
    }
}

/// <summary>Sends fake VMC pose packets (root + bones) to a receiver on the loopback address, so the real receiver / input path is shown.</summary>
internal sealed class VmcFeeder : IDisposable
{
    private readonly UdpOscSender _sender;
    private readonly OscBundleBuilder _bundle = new();
    private readonly int _seed;

    public VmcFeeder(int port, int seed) { _sender = new UdpOscSender("127.0.0.1", port); _seed = seed; }

    public void Send(double t, IEnumerable<string> bones, IEnumerable<string> extraAddresses)
    {
        _bundle.Add(new OscMessage("/VMC/Ext/Root/Pos", "root", 0f, 0f, 0f, 0f, 0f, 0f, 1f));
        int i = 0;
        foreach (var b in bones)
        {
            float ph = (float)(t * (0.4 + (i + _seed) % 7 * 0.13)) + i;
            var q = Quaternion.CreateFromYawPitchRoll(MathF.Sin(ph) * 0.6f, MathF.Cos(ph * 1.3f) * 0.4f, MathF.Sin(ph * 0.5f) * 0.3f);
            _bundle.Add(new OscMessage("/VMC/Ext/Bone/Pos", b, 0f, 0.1f, 0f, q.X, q.Y, q.Z, q.W));
            i++;
        }
        foreach (var a in extraAddresses) _bundle.Add(new OscMessage(a, 1));
        foreach (var d in _bundle.Flush()) _sender.Send(d.Span);
    }

    public void Dispose() => _sender.Dispose();
}

internal static class ScreenshotMode
{
    private static readonly string[] Bones = PoseType.EntryNames.Where(n => n != PoseType.RootName).ToArray();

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
        vm.Initialize(new ProfileConfig()); // never reads last.json
        var engine = host.Engine;
        var tservice = new TransceiverService(host);

        // ---- receivers / transmitters (loopback only: nothing leaves this computer) ----
        int p1 = tservice.FindFreeReceivePort("vmc", loopbackOnly: true) ?? 39540;
        var rx1 = host.AddReceiver("vmc", new ReceiverSettings("Quest (VMC)", p1, LoopbackOnly: true));
        int p2 = p1 + 1;
        while (!UdpOscReceiver.IsPortAvailable(p2, true)) p2++;
        var rx2 = host.AddReceiver("vmc", new ReceiverSettings("手套 (VMC)", p2, LoopbackOnly: true));
        var tx1 = host.AddTransmitter("vmc", new TransmitterSettings("Warudo", "127.0.0.1", 39539, 60));
        var tx2 = host.AddTransmitter("vmc", new TransmitterSettings("VSeeFace 机器2", "127.0.0.1", 39549, 30));
        host.AddTransmitter("vmc", new TransmitterSettings("未使用的发射器", "127.0.0.1", 39559, 60));

        // ---- inputs ----
        var none = JsonSerializer.SerializeToElement(new { });
        var quest = host.AddSource("vmc-pose", "Quest 全身追踪", none, rx1.Id);
        var glove = host.AddSource("vmc-pose", "手套", none, rx2.Id);
        var svr = new FakeSource("steamvr-in-1", "本机 SteamVR");
        (string Serial, string Name, DeviceClass Cls)[] devs =
        [
            ("VRLINKHMDQUEST3", "Meta Quest 3", DeviceClass.Hmd),
            ("LHR-1A2B3C4D", "Vive Tracker 3.0 (腰)", DeviceClass.Tracker),
            ("LHR-5E6F7A8B", "Vive Tracker 3.0 (左脚)", DeviceClass.Tracker),
            ("LHR-9C0D1E2F", "Valve Index 左手柄", DeviceClass.Controller),
        ];
        foreach (var (serial, name, cls) in devs) svr.Add(serial, name, cls);
        engine.AddSource(svr);

        // ---- outputs (real adapters; the VMC ones send to loopback ports nobody listens on) ----
        var o1 = host.AddOutput("vmc-pose", "Warudo", none, tx1.Id);
        var o2 = host.AddOutput("vmc-pose", "VSeeFace 机器2", none, tx2.Id);
        var o2b = host.AddOutput("vmc-pose", "VSeeFace 头部覆盖", none, tx2.Id);
        var o4 = host.AddOutput("vmc-tracker", "Warudo 追踪器", none, tx1.Id);
        // SteamVR output: saved rows (one sending, one with a type that SteamVR already registered differently, one disconnected)
        var o3 = host.AddOutput("vmt", "SteamVR 输出", JsonSerializer.SerializeToElement(new
        {
            rateHz = 60,
            deviceType = 7,
            trackers = new object[]
            {
                new { index = 0, type = 7, serial = "LHR-1A2B3C4D", sending = true },
                new { index = 1, type = 2, serial = "LHR-5E6F7A8B", sending = false },
                new { index = 2, type = 7, serial = "LHR-9C0D1E2F", sending = false },
            },
        }));

        // keep the fake data fresh: SteamVR trackers in memory, VMC poses as real packets into the receivers
        var sw = Stopwatch.StartNew();
        using var feed1 = new VmcFeeder(p1, 0);
        using var feed2 = new VmcFeeder(p2, 3);
        string[] noise = ["/VMC/Ext/Cam", "/VMC/Ext/Light", "/VMC/Ext/Setting/Color", "/MyApp/Hand/Grip"];
        string[] gloveBones = Bones.Where(b => b == "Hips" || b.Contains("Thumb") || b.Contains("Index") || b.Contains("Middle") || b.Contains("Ring") || b.Contains("Little")).ToArray();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Normal, (_, _) =>
        {
            double t = sw.Elapsed.TotalSeconds;
            svr.Update(t);
            feed1.Send(t, Bones, noise);
            feed2.Send(t, gloveBones, []);
        });
        timer.Start();

        window.Show();
        await Task.Delay(1500); // the first packets create the entries

        // ---- routes ----
        void Route(string src, string outId, IEnumerable<EntryKey> keys)
        {
            var list = keys.ToList();
            var r = vm.Routing.Apply(src, outId, list);
            if (!r.Applied) vm.Routing.Resolve(src, outId, list, ConflictResolution.ReplaceAll);
        }
        IEnumerable<EntryKey> All(ISource s) => s.Frames.Entries.Select(e => e.Key);
        Route(svr.Id, o3.Id, All(svr));                                   // SteamVR output first, so the saved tracker rows stay assigned
        Route(svr.Id, o4.Id, All(svr));
        Route(quest.Id, o1.Id, All(quest));                               // Warudo: everything from the Quest
        // VSeeFace: body from Quest without Hips and fingers, Hips and fingers from the glove (Root/Hips mismatch -> warning)
        Route(quest.Id, o2.Id, quest.Frames.Entries.Where(e => e.Key.Name != "Hips" && !gloveBones.Contains(e.Key.Name)).Select(e => e.Key));
        Route(glove.Id, o2.Id, All(glove));
        // a second output on the same transmitter that also sends the head: an entry conflict on the transmitter
        Route(quest.Id, o2b.Id, quest.Frames.Entries.Where(e => e.Key.Name == "Head").Select(e => e.Key));
        Route(quest.Id, o2.Id, quest.Frames.Entries.Where(e => e.Key.Name == "Head").Select(e => e.Key));

        await Task.Delay(1500); // let output rates settle and VMT assign trackers
        // What the driver would report (after its first heartbeat, so a real driver's Alive does not start a new session):
        // 0..2 registered, plus an orphan (index 9, type 2) that becomes an unassigned row.
        host.Driver.Hub.SetRegistered("screenshots", [(0, 7), (1, 7), (2, 7), (9, 2)]);
        await Task.Delay(300);
        vm.Tick(true);
        vm.StatusText = L.F("app.status.added", "Warudo"); // a sample message for the status bar

        // (a) pose source with tree expanded
        vm.Sources.SelectedCard = vm.Sources.Cards.First(s => s.Id == quest.Id);
        vm.Tick(true);
        vm.Detail!.SelectKey("routing");
        var sd = (SourceRoutingPage)vm.Detail.SelectedPage!;
        ExpandPath(sd.Roots, "LeftArm");
        ExpandPath(sd.Roots, "LeftArm", "Fingers");
        ExpandPath(sd.Roots, "LeftArm", "Fingers", "Index");
        await Settle(vm);
        Save(window, dir, "01-source-routing.png");

        // (a2) tracker source: the values of the devices
        vm.Sources.SelectedCard = vm.Sources.Cards.First(s => s.Id == svr.Id);
        vm.Tick(true);
        vm.Detail!.SelectKey("routing");
        await Settle(vm);
        Save(window, dir, "01b-source-trackers.png");

        // (b) output with Root/Hips warning
        vm.Outputs.SelectedCard = vm.Outputs.Cards.First(o => o.Id == o2.Id);
        vm.Tick(true);
        vm.Detail!.SelectKey("routing");
        var od = (OutputRoutingPage)vm.Detail.SelectedPage!;
        foreach (var n in od.Roots.SelectMany(Flatten)) if (!n.IsLeaf && n.Name is "LeftArm" or "Fingers") n.IsExpanded = true;
        await Settle(vm);
        Save(window, dir, "02-output-routing-warning.png");

        // (c) VMT output
        vm.Outputs.SelectedCard = vm.Outputs.Cards.First(o => o.Id == o3.Id);
        vm.Tick(true);
        await Task.Delay(300);
        vm.Tick(true);
        vm.Detail!.SelectKey("routing");
        ((VmtTrackersPage)vm.Detail.SelectedPage!).UpdateAssignments();
        await Settle(vm);
        Save(window, dir, "03-output-vmt.png");

        // (c2) detail pages: settings (with the transmitter dropdown) of a VMC output, status of a VMC source
        vm.Outputs.SelectedCard = vm.Outputs.Cards.First(o => o.Id == o1.Id);
        vm.Detail!.SelectKey("settings");
        await Settle(vm);
        Save(window, dir, "04-settings.png");
        vm.Sources.SelectedCard = vm.Sources.Cards.First(s => s.Id == quest.Id);
        vm.Detail!.SelectKey("status");
        await Settle(vm);
        Save(window, dir, "05-status.png");

        // (c3) the receivers and transmitters windows
        var rxVm = new TransceiversVm(host, tservice, new NoEnvironmentState(), vm.Navigator, true, vm.SelectEndpoint);
        rxVm.Select(rx1.Id);
        await ShowAndSave(new TransceiversWindow { DataContext = rxVm }, dir, "05b-receivers-window.png");
        var txVm = new TransceiversVm(host, tservice, new NoEnvironmentState(), vm.Navigator, false, vm.SelectEndpoint);
        txVm.Select(tx2.Id);
        await ShowAndSave(new TransceiversWindow { DataContext = txVm }, dir, "05c-transmitters-window.png");

        // (e) conflict dialog: the glove's fingers vs. Warudo, which the Quest source already feeds
        var conflicts = engine.Routes.FindConflicts(o1.Id, glove.Id, All(glove));
        var cvm = new ConflictVm(glove.Name, o1.Name, conflicts, id => engine.FindSource(id)?.Name ?? id,
            k => glove.Frames.TryGetEntry(k.Name, out var i) ? i.GroupPath : PoseType.Instance.GroupPath(k),
            k => glove.Frames.TryGetEntry(k.Name, out var i) ? i.Label : k.Name);
        await ShowAndSave(new ConflictDialog { DataContext = cvm }, dir, "06-conflict-dialog.png");

        // (g) the main window in English and with the dark theme
        vm.Outputs.SelectedCard = vm.Outputs.Cards.First(o => o.Id == o1.Id);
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

        timer.Stop();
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

    private static IEnumerable<OutputNodeVm> Flatten(OutputNodeVm n) => new[] { n }.Concat(n.Children.SelectMany(Flatten));

    private static void ExpandPath(IEnumerable<EntryNodeVm> level, params string[] names)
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
