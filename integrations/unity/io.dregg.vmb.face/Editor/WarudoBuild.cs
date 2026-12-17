#if UNITY_EDITOR_WIN && VMB_VRC
using System;
using System.Diagnostics;
using System.IO;
using Newtonsoft.Json.Linq;
using UnityEditor;
using Package = UnityEditor.PackageManager.PackageInfo;

namespace VrMocapBox.Integrations
{
    internal sealed class WarudoBuild
    {
        internal static WarudoBuild Current { get; private set; }
        internal string Log => Path.Combine(folder, "Unity.log");
        internal string Phase { get; private set; } = "Unity 2021 startup / import";
        private double nextCheck;
        private string stopping;
        private readonly string folder, taskId, output;
        private readonly DateTime deadline = DateTime.UtcNow.AddMinutes(30);
        private readonly Action<string> report;
        private FileStream lease;
        private Process process;

        internal static void Start(string editor, string project, WarudoTask task, Action<string> report)
        {
            if (Current != null) throw new InvalidOperationException("Another export is running.");
            WarudoProject.CheckEditor(editor);
            new WarudoBuild(editor, project, task, report);
        }

        private WarudoBuild(string editor, string project, WarudoTask task, Action<string> report)
        {
            this.report = report;
            taskId = task.id;
            var run = Guid.NewGuid().ToString("N");
            folder = Path.Combine(project, "VmbBuilds", run);
            output = Path.Combine(folder, task.modName + ".warudo");
            lease = WarudoProject.Acquire(project);
            try
            {
                var input = Path.Combine(project, WarudoTask.Input);
                var manifest = JObject.Parse(File.ReadAllText(Path.Combine(input, ".vmb-task.json")));
                if ((string)manifest["id"] != taskId || (string)manifest["modName"] != task.modName)
                    throw new IOException("Staged task changed. Stage the avatar again.");
                var scripts = Path.Combine(input, "Editor");
                var source = Package.FindForAssembly(typeof(WarudoBuild).Assembly).resolvedPath;
                Directory.CreateDirectory(scripts);
                foreach (var file in new[] { "Editor/ManualBake.cs", "Editor/FaceTrackingInspector.cs",
                    "Editor/Shared/FaceProfile.cs", "Editor/Shared/Vrcft.cs", "Editor/VrcftTargets.cs",
                    "BuildIncluded/VmbFaceTracking.cs" })
                    File.Copy(Path.Combine(source, file), Path.Combine(scripts, Path.GetFileName(file)));
                File.Copy(Path.Combine(source, "Editor/WarudoWorker.cs.txt"), Path.Combine(scripts, "VmbWarudoWorker.cs"));
                if (Directory.Exists(folder)) throw new IOException("Build directory already exists.");
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "task"), taskId);
                var log = Path.Combine(folder, "Unity.log");
                process = Process.Start(new ProcessStartInfo(editor,
                    $"-batchmode -force-d3d11 -projectPath \"{project}\" -logFile \"{log}\" " +
                    $"-executeMethod VmbWarudoWorker.Start -vmbRun {run}")
                    { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = project });
                Current = this;
                EditorApplication.update += Poll;
                AssemblyReloadEvents.beforeAssemblyReload += Interrupt;
                EditorApplication.quitting += Interrupt;
            }
            catch { lease.Dispose(); throw; }
            CleanPreviousRuns(folder);
            report("Building in Unity 2021…\n" + Log);
        }

        internal void Cancel() => Stop("Cancelled");
        private void Interrupt() => Stop("Interrupted by editor reload or shutdown");

        private void Stop(string reason)
        {
            stopping = reason;
            try
            {
                if (!process.HasExited) process.Kill();
                if (!process.WaitForExit(5000)) return;
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[VMB] Waiting for Unity 2021 to exit: " + e.Message);
                return;
            }
            Finish(reason);
        }

        private void Poll()
        {
            if (EditorApplication.timeSinceStartup < nextCheck) return;
            nextCheck = EditorApplication.timeSinceStartup + 0.5;
            var exited = process.HasExited;
            if (stopping != null)
            {
                if (exited) Finish(stopping);
                else Phase = "Waiting for Unity 2021 to exit";
                return;
            }
            try
            {
                var path = Path.Combine(folder, "phase");
                if (File.Exists(path))
                {
                    var value = File.ReadAllText(path);
                    if (value.Length > 0) Phase = value;
                }
            }
            catch (IOException) { } // Worker may be writing the next phase.
            if (!exited)
            {
                if (DateTime.UtcNow >= deadline) Stop(Phase + " timed out after 30 minutes");
                return;
            }
            try
            {
                var error = Path.Combine(folder, "error");
                if (process.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length <= 12 ||
                    !File.Exists(Path.Combine(folder, "complete")) ||
                    File.ReadAllText(Path.Combine(folder, "complete")) != taskId)
                    throw new IOException(File.Exists(error) ? File.ReadAllText(error) :
                        "Missing verified output (Unity exit code " + process.ExitCode + ").");
            }
            catch (Exception e) { Finish(Phase + " failed: " + e.Message); return; }
            Finish("Built " + output, true);
        }

        private static void TryCleanup(Action action)
        {
            try { action(); }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                UnityEngine.Debug.LogWarning("[VMB] Build cleanup skipped: " + e.Message);
            }
        }

        // Older runs may contain the only copy of a verified mod. Never prune their .warudo files.
        internal static void CleanPreviousRuns(string current)
        {
            TryCleanup(() =>
            {
                var root = Directory.GetParent(current);
                if ((root.Attributes & FileAttributes.ReparsePoint) != 0) return;
                foreach (var run in root.EnumerateDirectories())
                {
                    if (!Guid.TryParseExact(run.Name, "N", out _) ||
                        run.Name.Equals(Path.GetFileName(current), StringComparison.OrdinalIgnoreCase)) continue;
                    TryCleanup(() =>
                    {
                        if ((run.Attributes & FileAttributes.ReparsePoint) != 0) return;
                        var marker = Path.Combine(run.FullName, "task");
                        if (!File.Exists(marker) || new FileInfo(marker).Length != 32 ||
                            !Guid.TryParseExact(File.ReadAllText(marker), "N", out _)) return;
                        foreach (var name in new[] { "Unity.log", "complete", "phase", "error" })
                            File.Delete(Path.Combine(run.FullName, name));
                        File.Delete(marker);
                        if (run.GetFileSystemInfos().Length == 0) run.Delete();
                    });
                }
            });
        }

        // Delete the build copy only after the destination has been committed.
        internal static void Publish(string source, string destination, bool replace)
        {
            if (Path.GetFullPath(source).Equals(Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(destination));
            var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.Copy(source, temp);
                if (replace && File.Exists(destination)) File.Replace(temp, destination, null);
                else File.Move(temp, destination);
            }
            finally { TryCleanup(() => File.Delete(temp)); }
            TryCleanup(() => File.Delete(source));
        }

        private void Finish(string result, bool verified = false)
        {
            EditorApplication.update -= Poll;
            AssemblyReloadEvents.beforeAssemblyReload -= Interrupt;
            EditorApplication.quitting -= Interrupt;
            process.Dispose();
            if (!verified)
                TryCleanup(() => File.Delete(output));
            lease.Dispose();
            Current = null;
            report(result);
        }
    }
}
#endif
