#if UNITY_EDITOR_WIN && VMB_VRC
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Descriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;

namespace VrMocapBox.Integrations
{
    // Run in an isolated Salt fixture with VMB_SDK_ZIP pointing at the official archive.
    internal static class WarudoTaskSmoke
    {
        public static void Run()
        {
            var scene = EditorSceneManager.OpenScene("Assets/default.unity");
            var source = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Descriptor>(true))
                .Single(d => d.name == "Salt_FT_Hash");
            var build = FaceTrackingInspector.BuildCopy;
            var sdk = WarudoProject.Create(Environment.GetEnvironmentVariable("VMB_SDK_ZIP"), Path.GetTempPath());
            try
            {
                FaceTrackingInspector.BuildCopy = null;
                var task = WarudoTask.Stage(sdk, source.gameObject, "Hash", "VMB");
                if (task.shapeTargets != 26 || task.animatorTargets != 28 || task.fxLocalId == 0)
                    throw new Exception("Unexpected Hash profile or FX.");
                var input = Path.Combine(sdk, WarudoTask.Input);
                var marker = Path.Combine(input, ".vmb-task.json");
                var before = File.ReadAllText(marker);
                var conflict = Path.Combine(sdk, "Assets/Conflict.controller.meta");
                File.Copy(Path.Combine(sdk, task.fx + ".meta"), conflict);
                try
                {
                    WarudoTask.Stage(sdk, source.gameObject, "Conflict", "VMB");
                    throw new Exception("GUID conflict accepted.");
                }
                catch (IOException e) when (e.Message.Contains("GUID conflict")) { }
                if (File.ReadAllText(marker) != before) throw new Exception("Failed stage replaced previous input.");
                File.Delete(conflict);
                File.WriteAllText(Path.Combine(input, "stale.txt"), "old task");
                var next = WarudoTask.Stage(sdk, source.gameObject, "Retry", "VMB");
                if (next.id == task.id || File.Exists(Path.Combine(input, "stale.txt")))
                    throw new Exception("Stale input after retry.");
                Debug.Log("Warudo task smoke passed.");
            }
            finally
            {
                FaceTrackingInspector.BuildCopy = build;
                Directory.Delete(sdk, true);
            }
        }
    }
}
#endif
