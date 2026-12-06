using System.Diagnostics;
using System.Text.Json;

namespace VrMocapBox.Adapters.Vmt;

/// <summary>Outcome of one vrpathreg invocation.</summary>
public sealed record VrPathRegResult(int ExitCode, string Output)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Wrapper over SteamVR's vrpathreg tool (the only sanctioned way to change openvrpaths.vrpath).</summary>
public interface IVrPathReg
{
    VrPathRegResult AddDriver(string dir);
    VrPathRegResult RemoveDriver(string dir);
}

/// <summary>Parsed content of openvrpaths.vrpath (only the parts we need).</summary>
public sealed record OpenVrPaths(string? Runtime, IReadOnlyList<string> ExternalDrivers)
{
    /// <summary>Reads the file; returns null when it is missing or unparsable.</summary>
    public static OpenVrPaths? TryRead(string file)
    {
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            string? runtime = null;
            if (doc.RootElement.TryGetProperty("runtime", out var rt) && rt.ValueKind == JsonValueKind.Array)
                foreach (var e in rt.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())) { runtime = e.GetString(); break; }
            var drivers = new List<string>();
            if (doc.RootElement.TryGetProperty("external_drivers", out var ed) && ed.ValueKind == JsonValueKind.Array)
                foreach (var e in ed.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(e.GetString())) drivers.Add(e.GetString()!);
            return new OpenVrPaths(runtime, drivers);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    public static string? VrPathRegExe(string? runtime) =>
        string.IsNullOrWhiteSpace(runtime) ? null : Path.Combine(runtime, "bin", "win64", "vrpathreg.exe");
}

/// <summary>Real runner: starts vrpathreg.exe from the runtime listed in openvrpaths.vrpath.</summary>
public sealed class ProcessVrPathReg(string openVrPathsFile) : IVrPathReg
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public VrPathRegResult AddDriver(string dir) => Run("adddriver", dir);
    public VrPathRegResult RemoveDriver(string dir) => Run("removedriver", dir);

    private VrPathRegResult Run(string verb, string dir)
    {
        string? exe = OpenVrPaths.VrPathRegExe(OpenVrPaths.TryRead(openVrPathsFile)?.Runtime);
        if (exe is null || !File.Exists(exe)) return new VrPathRegResult(-1, L.T("vmt.vrpathreg.not_found"));
        try
        {
            var psi = new ProcessStartInfo(exe)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            };
            psi.ArgumentList.Add(verb);
            psi.ArgumentList.Add(dir);
            using var p = Process.Start(psi);
            if (p is null) return new VrPathRegResult(-1, L.T("vmt.vrpathreg.cannot_start"));
            var so = p.StandardOutput.ReadToEndAsync();
            var se = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(Timeout))
            {
                try { p.Kill(true); } catch { }
                return new VrPathRegResult(-1, L.F("vmt.vrpathreg.timeout", (int)Timeout.TotalSeconds));
            }
            p.WaitForExit();
            return new VrPathRegResult(p.ExitCode, (so.Result + se.Result).Trim());
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return new VrPathRegResult(-1, ex.Message);
        }
    }
}
