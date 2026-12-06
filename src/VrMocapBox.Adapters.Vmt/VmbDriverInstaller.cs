using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace VrMocapBox.Adapters.Vmt;

public enum VmbDriverState { SteamVrNotFound, BundleMissing, NotInstalled, Installed, NeedsUpdate }

/// <summary>One external driver folder registered in openvrpaths.vrpath whose driver name is "vmb".</summary>
public sealed record RegisteredVmbDriver(string Path, bool Exists, bool UnderInstallRoot);

public sealed record VmbDriverStatus(
    VmbDriverState State,
    bool SteamVrRunning,
    string? RuntimePath,
    string? VrPathRegPath,
    string BundledDir,
    string? BundleId,
    string InstallRoot,
    string? ExpectedInstallDir,
    IReadOnlyList<RegisteredVmbDriver> RegisteredVmb);

public sealed record VmbDriverOperationResult(
    bool Success,
    IReadOnlyList<string> Messages,
    bool RestartRequired,
    IReadOnlyList<string> Leftovers);

public sealed record VmbDriverInstallerOptions(
    string LocalAppDataDir,
    string OpenVrPathsFile,
    string BundledDir,
    IVrPathReg? Runner = null,
    Func<bool>? IsSteamVrRunning = null);

/// <summary>Installs/registers the bundled VMB SteamVR driver via vrpathreg, in a versioned folder under %LOCALAPPDATA%\VrMocapBox\driver.</summary>
public sealed class VmbDriverInstaller
{
    public const string ManifestFile = "driver.vrdrivermanifest";
    public const string DllRelativePath = @"bin\win64\driver_vmb.dll";
    private const string DirPrefix = "vmb-";
    private const string TempPrefix = "tmp-";

    private readonly VmbDriverInstallerOptions _o;
    private readonly IVrPathReg _runner;
    private readonly Func<bool> _isRunning;

    public string InstallRoot { get; }

    public VmbDriverInstaller(VmbDriverInstallerOptions options)
    {
        _o = options;
        _runner = options.Runner ?? new ProcessVrPathReg(options.OpenVrPathsFile);
        _isRunning = options.IsSteamVrRunning ?? SteamVrSettingsEditor.IsSteamVrRunning;
        InstallRoot = Path.GetFullPath(Path.Combine(options.LocalAppDataDir, "VrMocapBox", "driver"));
    }

    public static VmbDriverInstaller CreateDefault()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new VmbDriverInstaller(new VmbDriverInstallerOptions(
            local,
            Path.Combine(local, "openvr", "openvrpaths.vrpath"),
            Path.Combine(AppContext.BaseDirectory, VmbDriverConstants.BundledRelativePath)));
    }

    // ---------------- status ----------------

    public VmbDriverStatus GetStatus()
    {
        bool running = SafeRunning();
        var paths = OpenVrPaths.TryRead(_o.OpenVrPathsFile);
        string? runtime = paths?.Runtime;
        string? reg = OpenVrPaths.VrPathRegExe(runtime);
        string bundled = Path.GetFullPath(_o.BundledDir);
        bool steamOk = paths is not null && runtime is not null && Directory.Exists(runtime) && reg is not null && File.Exists(reg);

        var vmb = paths is null ? new List<RegisteredVmbDriver>() : FindRegisteredVmb(paths);

        string? id = null, expected = null;
        bool bundleOk = IsValidDriverDir(bundled);
        if (bundleOk)
        {
            try { id = ComputeBundleId(bundled); expected = Path.Combine(InstallRoot, DirPrefix + id); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { bundleOk = false; }
        }

        VmbDriverState state;
        if (!steamOk) state = VmbDriverState.SteamVrNotFound;
        else if (!bundleOk) state = VmbDriverState.BundleMissing;
        else if (vmb.Count == 0) state = VmbDriverState.NotInstalled;
        else if (vmb.Count == 1 && SamePath(vmb[0].Path, expected!) && IsValidDriverDir(expected!)) state = VmbDriverState.Installed;
        else state = VmbDriverState.NeedsUpdate;

        return new VmbDriverStatus(state, running, runtime, reg, bundled, id, InstallRoot, expected, vmb);
    }

    private List<RegisteredVmbDriver> FindRegisteredVmb(OpenVrPaths paths)
    {
        var list = new List<RegisteredVmbDriver>();
        foreach (var p in paths.ExternalDrivers)
        {
            bool exists = Directory.Exists(p);
            bool under = IsUnderRoot(p);
            bool isVmb = exists
                ? string.Equals(ReadManifestName(p), VmbDriverConstants.DriverName, StringComparison.Ordinal)
                : under; // a missing folder has no readable manifest; only trust it when it is ours
            if (isVmb) list.Add(new RegisteredVmbDriver(p, exists, under));
        }
        return list;
    }

    private static string? ReadManifestName(string dir)
    {
        try
        {
            string f = Path.Combine(dir, ManifestFile);
            if (!File.Exists(f)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(f),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                ? n.GetString() : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static bool IsValidDriverDir(string dir) =>
        File.Exists(Path.Combine(dir, ManifestFile)) && File.Exists(Path.Combine(dir, DllRelativePath));

    // ---------------- install ----------------

    public VmbDriverOperationResult Install()
    {
        var msgs = new List<string>();
        var st = GetStatus();
        if (st.State == VmbDriverState.SteamVrNotFound) return Fail(msgs, L.T("vmt.installer.steamvr_not_found"), st.SteamVrRunning);
        if (st.State == VmbDriverState.BundleMissing) return Fail(msgs, L.F("vmt.installer.bundle_missing", st.BundledDir), st.SteamVrRunning);

        string expected = st.ExpectedInstallDir!;
        bool changed = false;

        // 1. make sure the versioned folder exists
        if (!IsValidDriverDir(expected))
        {
            string? err = CopyBundle(st.BundledDir, expected, st.BundleId!);
            if (err is not null) return Fail(msgs, err, st.SteamVrRunning);
            msgs.Add(L.F("vmt.installer.copied", expected));
            changed = true;
        }

        // 2. unregister every other "vmb" folder
        foreach (var d in st.RegisteredVmb.Where(d => !SamePath(d.Path, expected)))
        {
            var r = _runner.RemoveDriver(d.Path);
            if (!r.Ok) return Fail(msgs, L.F("vmt.installer.removedriver_failed", d.Path, r.ExitCode, r.Output), st.SteamVrRunning, changed);
            msgs.Add(L.F("vmt.installer.unregistered_old", d.Path));
            changed = true;
        }

        // 3. register ours
        if (!st.RegisteredVmb.Any(d => SamePath(d.Path, expected)))
        {
            var r = _runner.AddDriver(expected);
            if (!r.Ok) return Fail(msgs, L.F("vmt.installer.adddriver_failed", r.ExitCode, r.Output), st.SteamVrRunning, changed);
            msgs.Add(L.F("vmt.installer.registered", expected));
            changed = true;
        }

        // 4. verify
        var after = GetStatus();
        if (after.State != VmbDriverState.Installed)
            return Fail(msgs, L.T("vmt.installer.verify_failed"), st.SteamVrRunning, changed);

        // 5. cleanup old versions
        var left = CleanupInstallRoot(keep: expected, msgs, out _);
        if (!changed) msgs.Add(L.T("vmt.installer.up_to_date"));
        else msgs.Add(L.T("vmt.installer.install_done"));
        bool restart = st.SteamVrRunning && changed;
        if (restart) msgs.Add(L.T("vmt.installer.restart_needed"));
        return new VmbDriverOperationResult(true, msgs, restart, left);
    }

    // ---------------- uninstall ----------------

    public VmbDriverOperationResult Uninstall()
    {
        var msgs = new List<string>();
        var st = GetStatus();
        if (st.State == VmbDriverState.SteamVrNotFound) return Fail(msgs, L.T("vmt.installer.steamvr_not_found"), st.SteamVrRunning);

        bool changed = false;
        foreach (var d in st.RegisteredVmb)
        {
            var r = _runner.RemoveDriver(d.Path);
            if (!r.Ok) return Fail(msgs, L.F("vmt.installer.removedriver_failed", d.Path, r.ExitCode, r.Output), st.SteamVrRunning, changed);
            msgs.Add(d.UnderInstallRoot ? L.F("vmt.installer.unregistered", d.Path) : L.F("vmt.installer.unregistered_keep_files", d.Path));
            changed = true;
        }

        var after = GetStatus();
        if (after.RegisteredVmb.Count > 0)
            return Fail(msgs, L.T("vmt.installer.still_registered"), st.SteamVrRunning, changed);

        var left = CleanupInstallRoot(keep: null, msgs, out bool deletedAny);
        if (msgs.Count == 0) msgs.Add(L.T("vmt.installer.not_installed"));
        bool restart = st.SteamVrRunning && (changed || deletedAny);
        if (restart) msgs.Add(L.T("vmt.installer.restart_needed"));
        return new VmbDriverOperationResult(true, msgs, restart, left);
    }

    // ---------------- helpers ----------------

    private VmbDriverOperationResult Fail(List<string> msgs, string reason, bool running, bool changed = false)
    {
        msgs.Add(reason);
        return new VmbDriverOperationResult(false, msgs, running && changed, []);
    }

    private string? CopyBundle(string bundled, string target, string id)
    {
        string tmp = Path.Combine(InstallRoot, TempPrefix + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(InstallRoot);
            // A half-installed folder (e.g. left behind by an uninstall while Steam still had driver_vmb.dll loaded)
            // is repaired in place: identical files, including a locked DLL, are kept; the rest is overwritten.
            if (Directory.Exists(target))
            {
                SyncDir(bundled, target);
                return string.Equals(ComputeBundleId(target), id, StringComparison.Ordinal)
                    ? null : L.T("vmt.installer.repair_verify_failed");
            }
            CopyDir(bundled, tmp);
            if (!string.Equals(ComputeBundleId(tmp), id, StringComparison.Ordinal))
                return L.T("vmt.installer.copy_verify_failed");
            Directory.Move(tmp, target);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return L.F("vmt.installer.copy_failed", ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }
    }

    /// <summary>Makes <paramref name="dst"/> an exact copy of <paramref name="src"/>, skipping files whose bytes already match.</summary>
    private static void SyncDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        var keepFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(src))
        {
            string d = Path.Combine(dst, Path.GetFileName(f));
            keepFiles.Add(Path.GetFileName(f));
            if (File.Exists(d) && File.ReadAllBytes(d).AsSpan().SequenceEqual(File.ReadAllBytes(f))) continue;
            File.Copy(f, d, true);
        }
        foreach (var f in Directory.GetFiles(dst))
            if (!keepFiles.Contains(Path.GetFileName(f))) File.Delete(f);
        var keepDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Directory.GetDirectories(src))
        {
            keepDirs.Add(Path.GetFileName(d));
            SyncDir(d, Path.Combine(dst, Path.GetFileName(d)));
        }
        foreach (var d in Directory.GetDirectories(dst))
            if (!keepDirs.Contains(Path.GetFileName(d))) Directory.Delete(d, true);
    }

    private static void CopyDir(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (var f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(dst, Path.GetFileName(f)), true);
        foreach (var d in Directory.GetDirectories(src)) CopyDir(d, Path.Combine(dst, Path.GetFileName(d)));
    }

    /// <summary>Best-effort removal of vmb-* (except <paramref name="keep"/>) and stale tmp-* folders directly under the install root.</summary>
    private List<string> CleanupInstallRoot(string? keep, List<string> msgs, out bool deletedAny)
    {
        deletedAny = false;
        var left = new List<string>();
        if (!Directory.Exists(InstallRoot)) return left;
        string[] dirs;
        try { dirs = Directory.GetDirectories(InstallRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return left; }
        foreach (var d in dirs)
        {
            string name = Path.GetFileName(d);
            if (!name.StartsWith(DirPrefix, StringComparison.OrdinalIgnoreCase) && !name.StartsWith(TempPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (keep is not null && SamePath(d, keep)) continue;
            try { Directory.Delete(d, true); msgs.Add(L.F("vmt.installer.deleted_old_dir", d)); deletedAny = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                left.Add(d);
                msgs.Add(L.F("vmt.installer.cannot_delete_old_dir", d));
            }
        }
        return left;
    }

    /// <summary>First 12 hex chars of SHA-256 over sorted relative paths (lowercase, forward slashes) and file bytes.</summary>
    public static string ComputeBundleId(string dir)
    {
        string root = Path.GetFullPath(dir);
        var files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Select(f => (Rel: Path.GetRelativePath(root, f).Replace('\\', '/').ToLowerInvariant(), Full: f))
            .OrderBy(x => x.Rel, StringComparer.Ordinal)
            .ToList();
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buf = new byte[81920];
        foreach (var (rel, full) in files)
        {
            h.AppendData(Encoding.UTF8.GetBytes(rel));
            h.AppendData(new byte[] { 0 });
            using var fs = File.OpenRead(full);
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0) h.AppendData(buf, 0, n);
            h.AppendData(new byte[] { 0 });
        }
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant()[..12];
    }

    private bool IsUnderRoot(string path)
    {
        try
        {
            string p = Norm(path);
            return p.StartsWith(Norm(InstallRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    private static string Norm(string p) => Path.GetFullPath(p).TrimEnd('\\', '/');

    private bool SafeRunning()
    {
        try { return _isRunning(); } catch { return false; }
    }
}
