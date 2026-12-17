#if UNITY_EDITOR_WIN && VMB_VRC
using System;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Descriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;

namespace VrMocapBox.Integrations
{
    // Copy into Editor in an isolated Salt project. Run with -batchmode, without -quit.
    // VMB_BUILD_PROJECT must be a disposable, initialized SDK copy.
    // VMB_AVATAR selects the scene descriptor. VMB_FT_MODE can override the source
    // component on a throwaway copy with None, Disabled, Auto, Native, VRCFT or Scene.
    internal static class WarudoBuildSmoke
    {
        public static void Run() => Export(false);

        // Start with the original SDK ZIP and repeat against Unity's rewritten package lock.
        public static void ColdAndWarm()
        {
            var project = WarudoProject.Create(Environment.GetEnvironmentVariable("VMB_SDK_ZIP"),
                Environment.GetEnvironmentVariable("VMB_TEST_ROOT"));
            Environment.SetEnvironmentVariable("VMB_BUILD_PROJECT", project);
            Debug.Log("[VMB smoke] Project " + project);
            Export(false, true);
        }

        // Interrupt the first child and stage again against the same project.
        public static void CancelAndRetry() => Export(true);

        private static void Export(bool cancel, bool repeat = false)
        {
            var project = Environment.GetEnvironmentVariable("VMB_BUILD_PROJECT");
            var name = Environment.GetEnvironmentVariable("VMB_AVATAR");
            var scene = EditorSceneManager.OpenScene("Assets/default.unity");
            var source = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Descriptor>(true))
                .Single(d => d.name == name);
            var avatar = UnityEngine.Object.Instantiate(source.gameObject);
            avatar.name = source.name;
            WarudoTask task;
            try
            {
                var mode = Environment.GetEnvironmentVariable("VMB_FT_MODE") ??
                    (name.Contains("_FT_") || name.Contains("_VRCFT_") ? "Auto" : "Scene");
                var component = avatar.GetComponent<VmbFaceTracking>();
                if (mode == "None")
                {
                    if (component) UnityEngine.Object.DestroyImmediate(component);
                }
                else if (mode != "Scene")
                {
                    if (!component) component = avatar.AddComponent<VmbFaceTracking>();
                    component.enabled = mode != "Disabled";
                    if (component.enabled) component.Mode = (FaceTrackingMode)Enum.Parse(typeof(FaceTrackingMode), mode);
                }
                task = WarudoTask.Stage(project, avatar, name, "VMB");
                if ((task.profileMode != "none") != (component && component.enabled))
                    throw new Exception("Unexpected face profile presence.");
                Debug.Log($"[VMB smoke] {task.profileMode}: {task.animatorTargets} parameters, {task.shapeTargets} shapes.");
            }
            finally { UnityEngine.Object.DestroyImmediate(avatar); }
            WarudoBuild.Start(WarudoProject.FindEditor(), project, task, message =>
            {
                Debug.Log("[VMB smoke] " + message);
                if (message.StartsWith("Building"))
                {
                    if (cancel) EditorApplication.delayCall += () => WarudoBuild.Current?.Cancel();
                    return;
                }
                if (repeat && message.StartsWith("Built ")) EditorApplication.delayCall += Run;
                else if (!cancel) EditorApplication.Exit(message.StartsWith("Built ") ? 0 : 1);
                else if (message == "Cancelled" && WarudoBuild.Current == null)
                    EditorApplication.delayCall += Run;
                else EditorApplication.Exit(1);
            });
        }
    }
}
#endif
