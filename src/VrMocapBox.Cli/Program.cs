using System.Globalization;
using System.Text;
using VrMocapBox.Adapters.SteamVR;
using VrMocapBox.Adapters.Vmt;
using VrMocapBox.Core;
using VrMocapBox.Runtime;

namespace VrMocapBox.Cli;

public static class Program
{
    /// <summary>Usage text in the current language (command syntax is not translated, only the descriptions).</summary>
    private static string Usage => L.T("cli.usage");

    /// <summary>zh-CN when the system UI culture is Chinese, else en-US.</summary>
    internal static string DefaultLanguage()
        => CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "zh-CN" : "en-US";

    /// <summary>
    /// Applies the global <c>--lang &lt;code&gt;</c> option (anywhere on the command line) and returns the remaining arguments.
    /// Returns null (after printing the error) when the option is malformed or names an unknown language.
    /// </summary>
    internal static string[]? ApplyLanguage(string[] args)
    {
        Loc.Language = DefaultLanguage();
        var rest = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--lang") { rest.Add(args[i]); continue; }
            var match = i + 1 < args.Length
                ? Loc.AvailableLanguages.FirstOrDefault(l => string.Equals(l.Code, args[i + 1], StringComparison.OrdinalIgnoreCase))
                : null;
            if (match is null)
            {
                string available = string.Join(", ", Loc.AvailableLanguages.Select(l => l.Code));
                Console.Error.WriteLine(L.F("cli.error.lang", available));
                return null;
            }
            Loc.Language = match.Code;
            i++;
        }
        return rest.ToArray();
    }

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            if (ApplyLanguage(args) is not { } rest) return 1;
            args = rest;
            if (args.Length == 0 || args[0] is "-h" or "--help" or "help") { Console.WriteLine(Usage); return args.Length == 0 ? 1 : 0; }
            return args[0] switch
            {
                "run" => Run(args[1..]),
                "example" => Example(args[1..]),
                "vrsettings" => VrSettings(args[1..]),
                "driver" => Driver(args[1..]),
                _ => Fail(L.F("cli.error.unknown_command", args[0])),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(L.F("cli.error.prefix", ex.Message));
            return 1;
        }
    }

    private static int Fail(string msg)
    {
        Console.Error.WriteLine(msg);
        Console.Error.WriteLine(Usage);
        return 1;
    }

    // ---------------- run ----------------
    private static int Run(string[] args)
    {
        string? path = null;
        bool routeAll = false;
        double duration = 0;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--route-all": routeAll = true; break;
                case "--duration":
                    if (i + 1 >= args.Length || !double.TryParse(args[++i], CultureInfo.InvariantCulture, out duration) || duration < 0)
                        return Fail(L.T("cli.error.duration"));
                    break;
                default:
                    if (args[i].StartsWith("--")) return Fail(L.F("cli.error.unknown_option", args[i]));
                    path ??= args[i]; break;
            }
        }
        if (path is null) return Fail(L.T("cli.error.missing_profile"));
        if (!File.Exists(path)) { Console.Error.WriteLine(L.F("cli.error.file_not_found", path)); return 1; }

        var config = ProfileSerializer.Deserialize(File.ReadAllText(path));
        // Same runtime as the app: the driver service is created on demand (only when a SteamVR output exists), and
        // adapter route observers (e.g. tracker rows of SteamVR outputs) also see routes added later by --route-all.
        using var services = new RuntimeServices();
        using var host = new EngineHost(services);
        host.Load(config);
        foreach (var w in host.LoadWarnings) Console.Error.WriteLine(L.F("cli.warning.prefix", w));
        var engine = host.Engine;

        engine.Faulted += (id, ex) => Console.Error.WriteLine(L.F("cli.run.fault", id, ex.Message));
        if (routeAll) new AutoRouter(engine).Attach();

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        if (duration > 0) cts.CancelAfter(TimeSpan.FromSeconds(duration));

        host.Start();
        Console.WriteLine(L.F("cli.run.started", L.N("cli.count.source", engine.Sources.Count), L.N("cli.count.output", engine.Outputs.Count), L.N("cli.count.receiver", engine.Receivers.Count), L.N("cli.count.transmitter", engine.Transmitters.Count)));
        try
        {
            while (!cts.IsCancellationRequested)
            {
                PrintStatus(engine);
                try { Task.Delay(1000, cts.Token).Wait(); } catch (AggregateException) { }
            }
        }
        finally
        {
            Console.WriteLine(L.T("cli.run.stopping"));
            host.Stop();
        }
        return 0;
    }

    private static void PrintStatus(Engine engine)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"---- {DateTime.Now:HH:mm:ss}  ") + L.F("cli.table.routes", engine.Routes.GetAllRoutes().Count) + " ----");
        if (engine.Receivers.Count > 0)
        {
            sb.AppendLine($"{L.T("cli.table.receiver"),-10} {L.T("cli.table.alias"),-18} {L.T("cli.table.state"),-9} {L.T("cli.table.rate"),8}  {L.T("cli.table.message")}");
            foreach (var r in engine.Receivers)
            {
                var st = r.Status;
                var users = engine.SourcesOf(r.Id);
                string unknown = st.UnknownMessageCount > 0 ? "  " + L.F("cli.table.unknown", st.UnknownMessageCount, string.Join(", ", (st.UnknownAddresses ?? []).Take(5))) : "";
                sb.AppendLine($"{r.ProtocolId,-10} {Trunc(r.Settings.Alias, 18),-18} {st.State,-9} {st.PacketsPerSecond.ToString("F0", CultureInfo.InvariantCulture) + " pps",8}  {st.Message}  {L.F("cli.table.users", users.Count)}{unknown}");
            }
        }
        sb.AppendLine($"{L.T("cli.table.source"),-10} {L.T("cli.table.name"),-18} {L.T("cli.table.state"),-9} {L.T("cli.table.rate"),8}  {L.T("cli.table.message")}");
        foreach (var s in engine.Sources)
        {
            var st = s.Status;
            string via = engine.ReceiverOf(s.Id) is { } rid ? "  " + L.F("cli.table.via", engine.FindReceiver(rid)?.Settings.Alias ?? rid) : "";
            sb.AppendLine($"{s.Kind,-10} {Trunc(s.Name, 18),-18} {st.State,-9} {st.RatePerSecond.ToString("F0", CultureInfo.InvariantCulture) + " " + st.RateSuffix,8}  {st.Message}  {L.F("cli.table.entries", s.Frames.Entries.Count)}{via}");
        }
        if (engine.Transmitters.Count > 0)
        {
            sb.AppendLine($"{L.T("cli.table.transmitter"),-10} {L.T("cli.table.alias"),-18} {L.T("cli.table.state"),-9} {"fps",8}  {L.T("cli.table.message")}");
            foreach (var t in engine.Transmitters)
            {
                var st = t.Status;
                var users = engine.OutputsOf(t.Id);
                sb.AppendLine($"{t.ProtocolId,-10} {Trunc(t.Settings.Alias, 18),-18} {st.State,-9} {st.FramesPerSecond,8:F1}  {st.Message}  {L.F("cli.table.users", users.Count)}");
                foreach (var c in st.Conflicts ?? [])
                    sb.AppendLine("  " + L.F("cli.table.conflict", engine.FindOutput(c.FirstOutputId)?.Name ?? c.FirstOutputId, engine.FindOutput(c.SecondOutputId)?.Name ?? c.SecondOutputId, c.Key));
            }
        }
        sb.AppendLine($"{L.T("cli.table.output"),-10} {L.T("cli.table.name"),-18} {L.T("cli.table.state"),-9} {"fps",8}  {L.T("cli.table.entry_count")}  {L.T("cli.table.message")}");
        foreach (var o in engine.Outputs)
        {
            var st = o.Status;
            string via = engine.TransmitterOf(o.Id) is { } tid ? "  " + L.F("cli.table.via", engine.FindTransmitter(tid)?.Settings.Alias ?? tid) : "";
            sb.AppendLine($"{o.Kind,-10} {Trunc(o.Name, 18),-18} {st.State,-9} {st.FramesPerSecond,8:F1}  {st.EntryCount,6}  {st.Message}{via}");
        }
        Console.Write(sb.ToString());
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "~";

    // ---------------- example ----------------
    private static int Example(string[] args)
    {
        if (args.Length == 0) return Fail(L.T("cli.error.missing_example"));
        string kind = args[0].ToLowerInvariant();
        if (kind == "all")
        {
            string dir = args.Length > 1 ? args[1] : ".";
            Directory.CreateDirectory(dir);
            foreach (var k in Examples.Kinds) Write(k, Path.Combine(dir, k + ".json"));
            return 0;
        }
        if (Examples.Create(kind) is null) return Fail(L.F("cli.error.unknown_example", kind, string.Join(", ", Examples.Kinds)));
        string target = args.Length > 1 ? args[1] : kind + ".json";
        if (Directory.Exists(target)) target = Path.Combine(target, kind + ".json");
        Write(kind, target);
        return 0;
    }

    private static void Write(string kind, string path)
    {
        File.WriteAllText(path, ProfileSerializer.Serialize(Examples.Create(kind)!));
        Console.WriteLine(L.F("cli.example.written", path));
    }

    // ---------------- vrsettings ----------------
    private static int VrSettings(string[] args)
    {
        if (args.Length != 1) return Fail(L.T("cli.error.vrsettings_usage"));
        string? steam = SteamVrSettingsEditor.FindSteamPath();
        string? file = steam is null ? null : SteamVrSettingsEditor.FindSettingsFile(steam);
        if (file is null) { Console.Error.WriteLine(L.T("cli.vrsettings.steam_not_found")); return 1; }
        var editor = new SteamVrSettingsEditor(file);
        bool running = SteamVrSettingsEditor.IsSteamVrRunning();
        string cmd = args[0].ToLowerInvariant();
        if (cmd == "status")
        {
            Console.WriteLine(L.F("cli.vrsettings.file", file, File.Exists(file)));
            Console.WriteLine(L.F("cli.status.steamvr_running", running));
            Console.WriteLine(L.F("cli.vrsettings.backup", editor.HasBackup ? editor.OriginalsPath : L.T("cli.value.none")));
            var st = editor.ReadState();
            Console.WriteLine($"steamvr.requireHmd = {st.RequireHmd?.ToString() ?? L.T("cli.value.unset")}");
            Console.WriteLine($"steamvr.forcedDriver = {st.ForcedDriver ?? L.T("cli.value.unset")}");
            Console.WriteLine($"steamvr.activateMultipleDrivers = {st.ActivateMultipleDrivers?.ToString() ?? L.T("cli.value.unset")}");
            Console.WriteLine($"driver_null.enable = {st.NullDriverEnabled?.ToString() ?? L.T("cli.value.unset")}");
            return 0;
        }
        if (cmd is not ("no-hmd" or "null-hmd" or "restore")) return Fail(L.F("cli.error.unknown_subcommand", cmd));
        if (running) { Console.Error.WriteLine(L.T("cli.vrsettings.steamvr_running")); return 1; }
        switch (cmd)
        {
            case "no-hmd": editor.ApplyNoHmd(); Console.WriteLine(L.T("cli.vrsettings.applied_no_hmd")); break;
            case "null-hmd": editor.ApplyNullHmd(); Console.WriteLine(L.T("cli.vrsettings.applied_null_hmd")); break;
            default: Console.WriteLine(editor.Restore() ? L.T("cli.vrsettings.restored") : L.T("cli.vrsettings.no_backup")); break;
        }
        return 0;
    }

    // ---------------- driver ----------------
    private static int Driver(string[] args)
    {
        if (args.Length != 1) return Fail(L.T("cli.error.driver_usage"));
        string cmd = args[0].ToLowerInvariant();
        if (cmd is not ("status" or "install" or "uninstall" or "roommatrix")) return Fail(L.F("cli.error.unknown_subcommand", cmd));
        if (cmd == "roommatrix") return RoomMatrix();
        var installer = VmbDriverInstaller.CreateDefault();
        if (cmd == "status")
        {
            var st = installer.GetStatus();
            Console.WriteLine(L.F("cli.driver.state", DriverStateText(st.State)));
            Console.WriteLine(L.F("cli.status.steamvr_running", st.SteamVrRunning));
            Console.WriteLine(L.F("cli.driver.runtime", st.RuntimePath ?? L.T("cli.value.not_found")));
            Console.WriteLine($"vrpathreg: {st.VrPathRegPath ?? L.T("cli.value.not_found")}");
            Console.WriteLine(L.F("cli.driver.bundled_dir", st.BundledDir));
            Console.WriteLine(L.F("cli.driver.bundle_id", st.BundleId ?? L.T("cli.value.invalid")));
            Console.WriteLine(L.F("cli.driver.install_root", st.InstallRoot));
            Console.WriteLine(L.F("cli.driver.expected_dir", st.ExpectedInstallDir ?? L.T("cli.value.na")));
            if (st.RegisteredVmb.Count == 0) Console.WriteLine(L.T("cli.driver.registered_none"));
            else
            {
                Console.WriteLine(L.T("cli.driver.registered_header"));
                foreach (var d in st.RegisteredVmb)
                    Console.WriteLine("  " + L.F("cli.driver.registered_entry", d.Path, d.Exists, d.UnderInstallRoot));
            }
            return 0;
        }
        var res = cmd == "install" ? installer.Install() : installer.Uninstall();
        foreach (var m in res.Messages) (res.Success ? Console.Out : Console.Error).WriteLine(m);
        if (res.Leftovers.Count > 0)
        {
            Console.WriteLine(L.T("cli.driver.leftovers"));
            foreach (var l in res.Leftovers) Console.WriteLine("  " + l);
        }
        if (res.RestartRequired) Console.WriteLine(L.T("cli.driver.restart"));
        return res.Success ? 0 : 1;
    }

    private static int RoomMatrix()
    {
        IOpenVrRuntime rt = new OpenVrRuntime();
        try
        {
            if (!rt.IsRuntimeInstalled()) { Console.Error.WriteLine(L.T("cli.roommatrix.runtime_missing")); return 1; }
            if (!rt.TryInit(out var err)) { Console.Error.WriteLine(L.F("cli.roommatrix.cannot_connect", err)); return 1; }
            PrintMatrix(L.T("cli.roommatrix.live"), rt.TryGetStandingToRawMatrix(out var live), live);
            PrintMatrix(L.T("cli.roommatrix.working"), rt.TryGetWorkingStandingToRawMatrix(out var work), work);
            return 0;
        }
        finally { rt.Shutdown(); }
    }

    private static void PrintMatrix(string title, bool ok, Matrix34 m)
    {
        Console.WriteLine(title + ":");
        if (!ok) { Console.WriteLine("  " + L.T("cli.roommatrix.unavailable")); return; }
        var c = CultureInfo.InvariantCulture;
        Console.WriteLine(string.Create(c, $"  [{m.M00,9:F4} {m.M01,9:F4} {m.M02,9:F4} {m.M03,9:F4}]"));
        Console.WriteLine(string.Create(c, $"  [{m.M10,9:F4} {m.M11,9:F4} {m.M12,9:F4} {m.M13,9:F4}]"));
        Console.WriteLine(string.Create(c, $"  [{m.M20,9:F4} {m.M21,9:F4} {m.M22,9:F4} {m.M23,9:F4}]"));
    }

    private static string DriverStateText(VmbDriverState s) => s switch
    {
        VmbDriverState.SteamVrNotFound => L.T("cli.driver_state.steamvr_not_found"),
        VmbDriverState.BundleMissing => L.T("cli.driver_state.bundle_missing"),
        VmbDriverState.NotInstalled => L.T("cli.driver_state.not_installed"),
        VmbDriverState.Installed => L.T("cli.driver_state.installed"),
        VmbDriverState.NeedsUpdate => L.T("cli.driver_state.needs_update"),
        _ => s.ToString(),
    };
}

/// <summary>
/// Auto-routes every entry a source has produced to every output of the same type that has no route for it yet
/// (entries appearing later, e.g. a new tracker, are routed as they show up).
/// </summary>
public sealed class AutoRouter(Engine engine)
{
    private readonly object _gate = new();
    private readonly HashSet<ISource> _hooked = new();

    public void Attach()
    {
        engine.TopologyChanged += Hook;
        Hook();
    }

    private void Hook()
    {
        lock (_gate)
            foreach (var s in engine.Sources)
                if (_hooked.Add(s)) s.Frames.EntriesChanged += Sync;
        Sync();
    }

    public void Sync()
    {
        lock (_gate)
        {
            foreach (var s in engine.Sources)
                foreach (var o in engine.Outputs)
                {
                    if (!engine.CanRoute(s.Id, o.Id)) continue;
                    var keys = s.Frames.Entries
                        .Where(e => o.AcceptsEntry(e.Key) && engine.Routes.GetSource(o.Id, e.Key) is null)
                        .Select(e => e.Key).ToList();
                    if (keys.Count > 0) engine.Routes.Apply(o.Id, s.Id, keys, ConflictResolution.SkipAll);
                }
        }
    }
}
