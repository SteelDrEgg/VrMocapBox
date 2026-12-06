using System.Reflection;

namespace VrMocapBox.App.Services;

/// <summary>
/// The application version, as MinVer stamped it from the nearest git tag: the informational version is
/// <c>1.2.0+&lt;commit sha&gt;</c>, shown as <c>1.2.0 (abc1234)</c>.
/// </summary>
public static class AppVersion
{
    /// <summary>The semantic version without build metadata, e.g. <c>1.2.0</c> or <c>1.2.1-alpha.0.3</c>.</summary>
    public static string Version { get; }

    /// <summary>The abbreviated commit the build was made from, or null when unknown.</summary>
    public static string? Commit { get; }

    /// <summary>Version for display, with the short commit when known.</summary>
    public static string Display => Commit is null ? Version : $"{Version} ({Commit})";

    static AppVersion()
    {
        var info = typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                   ?? typeof(AppVersion).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        int plus = info.IndexOf('+');
        Version = plus < 0 ? info : info[..plus];
        if (plus >= 0)
        {
            var sha = info[(plus + 1)..];
            Commit = sha.Length > 7 ? sha[..7] : sha;
        }
    }
}
