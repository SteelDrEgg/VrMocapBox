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
            var build = AvatarBuild.BuildCopy;
            var sdk = WarudoProject.Create(Environment.GetEnvironmentVariable("VMB_SDK_ZIP"), Path.GetTempPath());
            var avatar = UnityEngine.Object.Instantiate(source.gameObject);
            try
            {
                AvatarBuild.BuildCopy = null;
                var component = avatar.GetComponent<VmbFaceTracking>() ?? avatar.AddComponent<VmbFaceTracking>();
                component.Mode = FaceTrackingMode.Auto;
                component.enabled = true;
                var task = WarudoTask.Stage(sdk, avatar, "Hash", "VMB");
                if (task.profileMode != "native" || !File.Exists(Path.Combine(sdk, task.profile)) ||
                    task.shapeTargets != 26 || task.animatorTargets != 28 || task.fxLocalId == 0)
                    throw new Exception("Unexpected Hash profile or FX.");
                var input = Path.Combine(sdk, WarudoTask.Input);
                var marker = Path.Combine(input, ".vmb-task.json");
                var before = File.ReadAllText(marker);
                var conflict = Path.Combine(sdk, "Assets/Conflict.controller.meta");
                File.Copy(Path.Combine(sdk, task.fx + ".meta"), conflict);
                try
                {
                    WarudoTask.Stage(sdk, avatar, "Conflict", "VMB");
                    throw new Exception("GUID conflict accepted.");
                }
                catch (IOException e) when (e.Message.Contains("GUID conflict")) { }
                if (File.ReadAllText(marker) != before) throw new Exception("Failed stage replaced previous input.");
                File.Delete(conflict);
                component.Mode = FaceTrackingMode.Native;
                AvatarBuild.BuildCopy = (copy, _) =>
                {
                    copy.GetComponent<Descriptor>().enableFaceTracking = false;
                    return true;
                };
                try
                {
                    WarudoTask.Stage(sdk, avatar, "Invalid", "VMB");
                    throw new Exception("Invalid enabled component accepted.");
                }
                catch (InvalidOperationException e) when (e.Message.Contains("VMB FT Exporter")) { }
                if (File.ReadAllText(marker) != before || !avatar.GetComponent<Descriptor>().enableFaceTracking)
                    throw new Exception("Failed analysis changed the task or source.");
                AvatarBuild.BuildCopy = null;
                void VerifyPlain()
                {
                    var plain = WarudoTask.Stage(sdk, avatar, "Plain", "VMB");
                    if (plain.profileMode != "none" || plain.profile != null || plain.animatorTargets != 0 ||
                        plain.shapeTargets != 0 || File.Exists(Path.Combine(sdk, task.profile)))
                        throw new Exception("Plain avatar retained a profile.");
                }
                component.enabled = false;
                VerifyPlain();
                UnityEngine.Object.DestroyImmediate(component);
                VerifyPlain();
                avatar.AddComponent<VmbFaceTracking>();
                File.WriteAllText(Path.Combine(input, "stale.txt"), "old task");
                var next = WarudoTask.Stage(sdk, avatar, "Retry", "VMB");
                if (next.id == task.id || File.Exists(Path.Combine(input, "stale.txt")) ||
                    next.profileMode != "native" || !File.Exists(Path.Combine(sdk, next.profile)))
                    throw new Exception("Stale input after retry.");
                Debug.Log("Warudo task smoke passed.");
            }
            finally
            {
                AvatarBuild.BuildCopy = build;
                UnityEngine.Object.DestroyImmediate(avatar);
                Directory.Delete(sdk, true);
            }
        }
    }
}
#endif
