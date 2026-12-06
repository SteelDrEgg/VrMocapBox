using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VrMocapBox.Adapters.Vmt;

public sealed record SteamVrSettingsState(bool? RequireHmd, string? ForcedDriver, bool? ActivateMultipleDrivers, bool? NullDriverEnabled);

/// <summary>Edits steamvr.vrsettings to allow running SteamVR without a headset. SteamVR must be closed.</summary>
public sealed class SteamVrSettingsEditor
{
    /// <summary>Full-file snapshot taken once before the first change. Last resort only; <see cref="Restore"/> does not use it.</summary>
    public const string BackupSuffix = ".vrmocapbox.bak";
    /// <summary>Sidecar with the original values of exactly the keys this editor touched; drives <see cref="Restore"/>.</summary>
    public const string OriginalsSuffix = ".vrmocapbox.orig.json";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        IndentSize = 3,
        IndentCharacter = ' ',
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly Func<bool> _isRunning;

    public string FilePath { get; }
    public string BackupPath => FilePath + BackupSuffix;
    public string OriginalsPath => FilePath + OriginalsSuffix;
    /// <summary>True when there are recorded original values to restore.</summary>
    public bool HasBackup => File.Exists(OriginalsPath);

    public SteamVrSettingsEditor(string settingsFilePath, Func<bool>? isSteamVrRunning = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsFilePath);
        FilePath = settingsFilePath;
        _isRunning = isSteamVrRunning ?? IsSteamVrRunning;
    }

    public static string? FindSteamPath()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            var v = key?.GetValue("SteamPath") as string;
            return string.IsNullOrWhiteSpace(v) ? null : Path.GetFullPath(v);
        }
        catch { return null; }
    }

    public static string? FindSettingsFile(string steamPath) =>
        string.IsNullOrWhiteSpace(steamPath) ? null : Path.Combine(steamPath, "config", "steamvr.vrsettings");

    public static bool IsSteamVrRunning()
    {
        foreach (var n in new[] { "vrserver", "vrmonitor", "vrcompositor" })
        {
            Process[] ps;
            try { ps = Process.GetProcessesByName(n); } catch { continue; }
            bool any = ps.Length > 0;
            foreach (var p in ps) p.Dispose();
            if (any) return true;
        }
        return false;
    }

    public SteamVrSettingsState ReadState()
    {
        var root = Load();
        var steamvr = root["steamvr"] as JsonObject;
        return new SteamVrSettingsState(
            GetBool(steamvr, "requireHmd"),
            GetString(steamvr, "forcedDriver"),
            GetBool(steamvr, "activateMultipleDrivers"),
            GetBool(root["driver_null"] as JsonObject, "enable"));
    }

    private static readonly (string Section, string Key, bool OnlyIfAbsent)[] NoHmdKeys =
    [
        ("steamvr", "requireHmd", false),
        ("steamvr", "activateMultipleDrivers", false),
    ];

    private static readonly (string Section, string Key, bool OnlyIfAbsent)[] NullHmdKeys =
    [
        ("steamvr", "forcedDriver", false),
        ("steamvr", "activateMultipleDrivers", false),
        ("driver_null", "enable", false),
        ("driver_null", "serialNumber", true),
        ("driver_null", "modelNumber", true),
        ("driver_null", "windowX", true),
        ("driver_null", "windowY", true),
        ("driver_null", "windowWidth", true),
        ("driver_null", "windowHeight", true),
        ("driver_null", "renderWidth", true),
        ("driver_null", "renderHeight", true),
        ("driver_null", "secondsFromVsyncToPhotons", true),
        ("driver_null", "displayFrequency", true),
    ];

    /// <summary>requireHmd=false, activateMultipleDrivers=true.</summary>
    public void ApplyNoHmd()
    {
        Modify(NoHmdKeys, root =>
        {
            var s = Section(root, "steamvr");
            s["requireHmd"] = false;
            s["activateMultipleDrivers"] = true;
        });
    }

    /// <summary>Use the null driver as a virtual headset.</summary>
    public void ApplyNullHmd()
    {
        Modify(NullHmdKeys, root =>
        {
            var s = Section(root, "steamvr");
            s["forcedDriver"] = "null";
            s["activateMultipleDrivers"] = true;
            var d = Section(root, "driver_null");
            d["enable"] = true;
            SetDefault(d, "serialNumber", "Null 4711");
            SetDefault(d, "modelNumber", "Null Model Number");
            SetDefault(d, "windowX", 0);
            SetDefault(d, "windowY", 0);
            SetDefault(d, "windowWidth", 1280);
            SetDefault(d, "windowHeight", 720);
            SetDefault(d, "renderWidth", 1280);
            SetDefault(d, "renderHeight", 720);
            SetDefault(d, "secondsFromVsyncToPhotons", 0.1);
            SetDefault(d, "displayFrequency", 60);
        });
    }

    /// <summary>
    /// Key-level restore: puts back the recorded original values of the keys this editor changed (removing keys that were
    /// absent) and leaves everything else in the current file untouched. Returns false when nothing was recorded.
    /// </summary>
    public bool Restore()
    {
        EnsureClosed();
        if (!File.Exists(OriginalsPath)) return false;

        JsonObject orig;
        try { orig = JsonNode.Parse(File.ReadAllText(OriginalsPath)) as JsonObject ?? throw new InvalidDataException("not an object"); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"'{OriginalsPath}' is corrupt ({ex.Message}). Delete it and use the '{BackupPath}' snapshot manually if needed.", ex);
        }

        bool fileExisted = orig["fileExisted"]?.GetValue<bool>() ?? true;
        var sections = orig["sections"] as JsonObject ?? new JsonObject();
        var keys = orig["keys"] as JsonObject ?? new JsonObject();

        var root = Load();
        foreach (var (full, entry) in keys)
        {
            int dot = full.IndexOf('.');
            if (dot <= 0 || entry is not JsonObject e) continue;
            string sec = full[..dot], key = full[(dot + 1)..];
            bool present = e["present"]?.GetValue<bool>() ?? false;
            if (present)
            {
                Section(root, sec)[key] = e["value"]?.DeepClone();
            }
            else if (root[sec] is JsonObject so)
            {
                so.Remove(key);
            }
        }
        foreach (var (sec, existed) in sections)
        {
            if (existed?.GetValue<bool>() == false && root[sec] is JsonObject so && so.Count == 0)
                root.Remove(sec);
        }

        if (!fileExisted && root.Count == 0)
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        else
        {
            Save(root);
        }
        File.Delete(OriginalsPath);
        if (File.Exists(BackupPath)) File.Delete(BackupPath); // the snapshot is obsolete once the keys are restored
        return true;
    }

    private void Modify(IReadOnlyList<(string Section, string Key, bool OnlyIfAbsent)> keys, Action<JsonObject> change)
    {
        EnsureClosed();
        bool fileExists = File.Exists(FilePath);
        var root = Load();

        // Full-file snapshot, once, last resort only.
        if (!File.Exists(BackupPath) && !File.Exists(OriginalsPath))
        {
            if (fileExists) File.Copy(FilePath, BackupPath, overwrite: false);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(FilePath))!);
                File.WriteAllBytes(BackupPath, []);
            }
        }

        // Record originals of the keys we are about to change; never overwrite what is already recorded.
        JsonObject orig;
        if (File.Exists(OriginalsPath))
            orig = JsonNode.Parse(File.ReadAllText(OriginalsPath)) as JsonObject ?? throw new InvalidDataException($"'{OriginalsPath}' is corrupt.");
        else
            orig = new JsonObject { ["fileExisted"] = fileExists };
        var sections = orig["sections"] as JsonObject ?? (JsonObject)(orig["sections"] = new JsonObject());
        var recorded = orig["keys"] as JsonObject ?? (JsonObject)(orig["keys"] = new JsonObject());
        bool dirty = !File.Exists(OriginalsPath);
        foreach (var (sec, key, onlyIfAbsent) in keys)
        {
            var so = root[sec] as JsonObject;
            if (!sections.ContainsKey(sec)) { sections[sec] = so != null; dirty = true; }
            string full = sec + "." + key;
            if (recorded.ContainsKey(full)) continue;
            bool present = so != null && so.ContainsKey(key);
            if (onlyIfAbsent && present) continue; // we will not change it
            var entry = new JsonObject { ["present"] = present };
            if (present) entry["value"] = so![key]?.DeepClone();
            recorded[full] = entry;
            dirty = true;
        }
        if (dirty) WriteAtomic(OriginalsPath, orig.ToJsonString(WriteOptions));

        change(root);
        Save(root);
    }

    private void EnsureClosed()
    {
        if (_isRunning())
            throw new InvalidOperationException("SteamVR is running. Close SteamVR (vrserver/vrmonitor/vrcompositor) before changing steamvr.vrsettings.");
    }

    private JsonObject Load()
    {
        if (!File.Exists(FilePath)) return new JsonObject();
        var text = File.ReadAllText(FilePath);
        if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
        var node = JsonNode.Parse(text,
            new JsonNodeOptions { PropertyNameCaseInsensitive = false },
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return node as JsonObject ?? throw new InvalidDataException($"'{FilePath}' does not contain a JSON object.");
    }

    private void Save(JsonObject root) => WriteAtomic(FilePath, root.ToJsonString(WriteOptions));

    private static void WriteAtomic(string path, string text)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, Path.GetFileName(path) + ".tmp" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            File.WriteAllText(tmp, text);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
    }

    private static JsonObject Section(JsonObject root, string name)
    {
        if (root[name] is JsonObject o) return o;
        var n = new JsonObject();
        root[name] = n;
        return n;
    }

    private static void SetDefault(JsonObject o, string key, JsonNode value)
    {
        if (!o.ContainsKey(key)) o[key] = value;
    }

    private static bool? GetBool(JsonObject? o, string key) =>
        o?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static string? GetString(JsonObject? o, string key) =>
        o?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
