using VrMocapBox.Core;

namespace VrMocapBox.Runtime;

/// <summary>Outcome of a profile file operation. <see cref="Message"/> is the Chinese status text on success; on failure for open it is the bare error (the UI shows a dialog), for save it is the status text.</summary>
public sealed record ProfileResult(bool Ok, string? Message);

/// <summary>
/// The profile the user is working on: current file path, open/save/new, the last-profile autosave (last.json) and the
/// debounced autosave policy. No timer of its own: the UI calls <see cref="Tick()"/> periodically (any thread is fine as long as it is one at a time).
/// Anything needing user interaction (file pickers, "discard changes?") stays in the UI; see <see cref="NeedsDiscardConfirmation"/>.
/// </summary>
public sealed class ProfileSession
{
    /// <summary>A change is autosaved this long after the last edit.</summary>
    public const long AutosaveDelayMs = 1500;
    public const string DefaultFileName = "profile.json";

    private readonly EngineHost _host;
    private readonly RuntimePaths _paths;
    private readonly bool _autosave;

    /// <param name="autosave">False disables writing last.json (smoke tests, screenshots).</param>
    public ProfileSession(EngineHost host, RuntimePaths? paths = null, bool autosave = true)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _paths = paths ?? RuntimePaths.Default;
        _autosave = autosave;
    }

    public RuntimePaths Paths => _paths;
    /// <summary>Path of the named profile file; null = unnamed working state (only last.json).</summary>
    public string? FilePath { get; private set; }
    public bool IsDirty => _host.IsDirty;

    /// <summary>"VrMocapBox - name[ *]" (name is "未命名" without a file).</summary>
    public string Title => "VrMocapBox - " + (FilePath is null ? L.T("runtime.profile.untitled") : Path.GetFileName(FilePath)) + (_host.IsDirty ? " *" : "");

    /// <summary>
    /// True when replacing the current profile would lose unsaved changes of a named file. Everything is autosaved to last.json,
    /// so an unnamed profile never needs a confirmation.
    /// </summary>
    public bool NeedsDiscardConfirmation => FilePath is not null && _host.IsDirty;

    /// <summary>Suggested file name for a save dialog.</summary>
    public string SuggestedFileName => FilePath is null ? DefaultFileName : Path.GetFileName(FilePath);

    // ---- startup ----

    /// <summary>
    /// Loads <paramref name="initial"/> (never touches last.json) or, when null, last.json if it exists; then starts the engine.
    /// Returns the status text to show (load failure or warnings), or null.
    /// </summary>
    public string? Initialize(ProfileConfig? initial = null)
    {
        string? status = null;
        try
        {
            if (initial is not null) _host.Load(initial);
            else if (File.Exists(_paths.LastProfile)) _host.Load(ProfileSerializer.Deserialize(File.ReadAllText(_paths.LastProfile)));
        }
        catch (Exception ex)
        {
            status = L.F("runtime.profile.load_last_failed", ex.Message);
        }
        if (_host.LoadWarnings.Count > 0) status = L.F("runtime.profile.load_warnings", string.Join("; ", _host.LoadWarnings));
        _host.Start();
        return status;
    }

    // ---- file operations ----

    /// <summary>Replaces the working state with an empty unnamed profile (the caller confirms discarding first).</summary>
    public void New()
    {
        _host.NewProfile();
        FilePath = null;
        _host.MarkClean();
    }

    /// <summary>Loads <paramref name="path"/> and makes it the current file. On failure nothing changes and <see cref="ProfileResult.Message"/> is the error.</summary>
    public ProfileResult Open(string path)
    {
        try
        {
            _host.Load(ProfileSerializer.Deserialize(File.ReadAllText(path)));
            FilePath = path;
            return new(true, _host.LoadWarnings.Count > 0 ? L.F("runtime.profile.load_warnings", string.Join("; ", _host.LoadWarnings)) : L.F("runtime.profile.opened", path));
        }
        catch (Exception ex) { return new(false, ex.Message); }
    }

    /// <summary>Writes to the current file. Fails (Ok=false, null message) when there is no file yet: use <see cref="SaveAs"/> then.</summary>
    public ProfileResult Save() => FilePath is null ? new(false, null) : Write(FilePath);

    /// <summary>Writes to <paramref name="path"/> and, on success, makes it the current file.</summary>
    public ProfileResult SaveAs(string path)
    {
        var r = Write(path);
        if (r.Ok) FilePath = path;
        return r;
    }

    private ProfileResult Write(string path)
    {
        try
        {
            File.WriteAllText(path, ProfileSerializer.Serialize(_host.Capture()));
            _host.MarkClean();
            return new(true, L.F("runtime.profile.saved", path));
        }
        catch (Exception ex) { return new(false, L.F("runtime.profile.save_failed", ex.Message)); }
    }

    // ---- autosave ----

    /// <summary>Saves the working state to last.json (atomically, best effort). No-op when autosave is disabled.</summary>
    public void Autosave()
    {
        if (!_autosave) return;
        try
        {
            Directory.CreateDirectory(_paths.DataDir);
            var tmp = _paths.LastProfile + ".tmp";
            File.WriteAllText(tmp, ProfileSerializer.Serialize(_host.Capture()));
            File.Move(tmp, _paths.LastProfile, true);
        }
        catch (Exception) { /* best effort */ }
    }

    /// <summary>Debounced autosave using <see cref="Environment.TickCount64"/>.</summary>
    public bool Tick() => Tick(Environment.TickCount64);

    /// <summary>
    /// Debounced autosave: when the profile is dirty and the last change is more than <see cref="AutosaveDelayMs"/> before
    /// <paramref name="nowTicks"/> (same clock as <see cref="EngineHost.DirtySinceTicks"/>), writes last.json.
    /// An unnamed profile is then clean; a named one stays dirty until saved explicitly. Returns true when it wrote.
    /// </summary>
    public bool Tick(long nowTicks)
    {
        if (!_autosave || !_host.IsDirty || nowTicks - _host.DirtySinceTicks <= AutosaveDelayMs) return false;
        Autosave();
        if (FilePath is null) _host.MarkClean();
        return true;
    }
}
