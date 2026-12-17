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
            var build = FaceTrackingInspector.BuildCopy;
            WarudoTask task;
            try
            {
                if (name == "Salt_FT_Hash") FaceTrackingInspector.BuildCopy = null;
                task = WarudoTask.Stage(project, source.gameObject, name, "VMB");
            }
            finally { FaceTrackingInspector.BuildCopy = build; }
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
