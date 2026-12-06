namespace VrMocapBox.Runtime;

/// <summary>Where the application keeps its working files. Injectable so tests and alternative front ends can use their own folder.</summary>
public sealed record RuntimePaths(string DataDir)
{
    /// <summary>Autosave of the working state (%APPDATA%\VrMocapBox\last.json by default).</summary>
    public string LastProfile => Path.Combine(DataDir, "last.json");

    /// <summary>User preferences (%APPDATA%\VrMocapBox\settings.json by default), see <see cref="AppPreferencesStore"/>.</summary>
    public string Settings => Path.Combine(DataDir, "settings.json");

    /// <summary>%APPDATA%\VrMocapBox.</summary>
    public static RuntimePaths Default { get; } = new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VrMocapBox"));
}
