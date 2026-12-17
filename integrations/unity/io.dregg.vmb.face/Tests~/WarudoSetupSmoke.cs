#if UNITY_EDITOR_WIN && VMB_VRC
using System;
using System.IO;
using UnityEngine;

namespace VrMocapBox.Integrations
{
    // Copy to Editor in a disposable Unity 2022 project. Set VMB_SDK_ZIP before running.
    internal static class WarudoSetupSmoke
    {
        private static void Reject(Action action)
        {
            try { action(); }
            catch (IOException) { return; }
            throw new Exception("Expected SDK setup to reject this input.");
        }

        public static void Run()
        {
            WarudoProject.CheckEditor(WarudoProject.FindEditor());
            Reject(() => WarudoProject.CheckEditor(UnityEditor.EditorApplication.applicationPath));
            var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(parent);
            try
            {
                var previous = Directory.CreateDirectory(Path.Combine(parent, Guid.NewGuid().ToString("N"))).FullName;
                var current = Directory.CreateDirectory(Path.Combine(parent, Guid.NewGuid().ToString("N"))).FullName;
                foreach (var run in new[] { previous, current })
                {
                    File.WriteAllText(Path.Combine(run, "task"), Guid.NewGuid().ToString("N"));
                    File.WriteAllText(Path.Combine(run, "Unity.log"), "log");
                }
                var source = Path.Combine(previous, "source.warudo");
                var output = Path.Combine(parent, "Output", "Test.warudo");
                File.WriteAllText(source, "first");
                WarudoBuild.Publish(source, output, false);
                if (File.Exists(source)) throw new Exception("Duplicate build retained.");
                File.WriteAllText(source, "next");
                Reject(() => WarudoBuild.Publish(source, output, false));
                using (File.Open(output, FileMode.Open, FileAccess.Read, FileShare.None))
                    Reject(() => WarudoBuild.Publish(source, output, true));
                if (File.ReadAllText(output) != "first") throw new Exception("Previous output lost.");
                WarudoBuild.CleanPreviousRuns(current);
                if (File.ReadAllText(source) != "next" || Directory.GetFiles(previous).Length != 1 ||
                    !File.Exists(Path.Combine(current, "Unity.log"))) throw new Exception("Unsafe log cleanup.");
                WarudoBuild.Publish(source, output, true);
                if (File.ReadAllText(output) != "next" || File.Exists(source)) throw new Exception("Publish failed.");

                var sdk = WarudoProject.Create(Environment.GetEnvironmentVariable("VMB_SDK_ZIP"), parent);
                using (WarudoProject.Acquire(sdk)) Reject(() => WarudoProject.Acquire(sdk));
                Directory.CreateDirectory(Path.Combine(sdk, "Temp"));
                using (File.Create(Path.Combine(sdk, "Temp/UnityLockfile")))
                    Reject(() => WarudoProject.Acquire(sdk));
                if (Directory.Exists(Path.Combine(sdk, "Library"))) throw new Exception("Copied SDK Library.");
                var cache = Path.Combine(sdk, WarudoProject.Cache);
                // Model a freshly extracted SDK at a separate root, before Unity rewrites the lock.
                Directory.CreateDirectory(Path.GetDirectoryName(cache));
                Directory.Move(Path.Combine(sdk, WarudoProject.Embedded), cache);
                Reject(() => WarudoProject.Acquire(sdk));
                var copy = WarudoProject.Create(sdk, parent);
                using (WarudoProject.Acquire(copy)) { }
                if (Directory.Exists(Path.Combine(copy, "Temp")) || Directory.Exists(Path.Combine(copy, "Library")))
                    throw new Exception("Copied transient project data.");
                var lockFile = Path.Combine(sdk, "Packages/packages-lock.json");
                var original = File.ReadAllText(lockFile);
                File.WriteAllText(lockFile, original.Replace("e503889037", "0000000000"));
                Reject(() => WarudoProject.Create(sdk, parent));
                File.WriteAllText(lockFile, original);
                File.AppendAllText(Path.Combine(cache, "Warudo/Scripts/Warudo/Core/Server/Service.cs"), "// changed");
                Reject(() => WarudoProject.Create(sdk, parent));
                Directory.Move(cache, cache + ".missing");
                Reject(() => WarudoProject.Create(sdk, parent));
                File.WriteAllText(Path.Combine(copy, ".vmb-warudo-project"), "io.dregg.vmb.face/warudo/1");
                Reject(() => WarudoProject.Acquire(copy));
                Debug.Log("Warudo setup passed.");
            }
            finally { Directory.Delete(parent, true); }
        }
    }
}
#endif
