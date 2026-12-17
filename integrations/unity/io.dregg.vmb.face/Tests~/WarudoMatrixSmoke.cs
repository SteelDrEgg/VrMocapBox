#if UNITY_EDITOR_WIN && VMB_VRC
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Descriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;

namespace VrMocapBox.Integrations
{
    // Copy into Editor in a disposable Salt project. Run -batchmode without -quit.
    // VMB_BUILD_PROJECT must point to an isolated SDK. No source scenes are saved.
    internal static class WarudoMatrixSmoke
    {
        private static readonly Dictionary<string, string> Samples = new Dictionary<string, string>
        {
            { "Fermata", "Salt_VRCFT_Fermata" },
            { "Plain", "Salt_noFT" },
            { "Mustar", "Salt_VRCFT_Mustar" },
            { "Triturbo", "Salt_VRCFT_Triturbo[HD+HD]" },
            { "Disabled", "Salt_FT_Hash" },
            { "NoComponent", "Salt_FT_Hash" },
            { "NativeHash", "Salt_FT_Hash" },
            { "NativeMustar", "Salt_FT_Mustar" },
            { "NativeFermata", "Salt_FT_Fermata" },
            { "Quest", "Salt_VRCFT_Fermata" }
        };
        private static Queue<string> pending;
        private static string project, output;
        private static int failures;

        public static void Run()
        {
            project = Environment.GetEnvironmentVariable("VMB_BUILD_PROJECT");
            output = Directory.CreateDirectory(Path.Combine(project, "Matrix")).FullName;
            var subset = Environment.GetEnvironmentVariable("VMB_SAMPLES");
            pending = new Queue<string>(string.IsNullOrEmpty(subset) ? Samples.Keys.ToArray() : subset.Split(','));
            Next();
        }

        private static void Next()
        {
            if (pending.Count == 0) { EditorApplication.Exit(failures == 0 ? 0 : 1); return; }
            var id = pending.Dequeue();
            try
            {
                var scene = EditorSceneManager.OpenScene("Assets/default.unity");
                var root = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Descriptor>(true))
                    .Single(d => d.name == Samples[id]).gameObject;
                if (id == "Quest") UseQuestPreset(root);
                var ft = root.GetComponent<VmbFaceTracking>();
                bool plain = id == "Plain" || id == "NoComponent";
                if (plain)
                {
                    if (ft) UnityEngine.Object.DestroyImmediate(ft);
                }
                else
                {
                    if (!ft) ft = root.AddComponent<VmbFaceTracking>();
                    ft.enabled = id != "Disabled";
                    ft.Mode = FaceTrackingMode.Auto;
                }
                var name = "Vmb02" + id;
                var expected = plain || id == "Disabled" ? "none" : id.StartsWith("Native") ? "native" : "vrcft";
                var task = WarudoTask.Stage(project, root, name, "VMB");
                var input = Path.Combine(project, WarudoTask.Input);
                var path = Path.Combine(input, ".profile.json");
                if (task.profileMode != expected || File.Exists(path) != (expected != "none"))
                    throw new Exception("Unexpected profile mode or stale profile");
                File.Copy(Path.Combine(input, ".vmb-task.json"), Path.Combine(output, name + ".task.json"), true);
                if (expected != "none")
                {
                    var profile = JsonConvert.DeserializeObject<FaceProfile>(File.ReadAllText(path));
                    profile.Validate();
                    if (profile.version != 2 || profile.mode != expected ||
                        profile.TargetCount != task.animatorTargets + task.shapeTargets)
                        throw new Exception("Profile/manifest mismatch");
                    File.Copy(path, Path.Combine(output, name + ".json"), true);
                }
                string log = null;
                WarudoBuild.Start(WarudoProject.FindEditor(), project, task, message =>
                {
                    if (message.StartsWith("Building")) { log = WarudoBuild.Current.Log; return; }
                    try
                    {
                        if (File.Exists(log)) File.Copy(log, Path.Combine(output, name + ".log"), true);
                        if (!message.StartsWith("Built ")) throw new Exception(message);
                        WarudoBuild.Publish(message.Substring(6), Path.Combine(output, name + ".warudo"), true);
                        Debug.Log($"[VMB matrix] PASS {id}: {expected}, {task.animatorTargets} Animator, {task.shapeTargets} shapes");
                    }
                    catch (Exception e) { Fail(id, e); }
                    EditorApplication.delayCall += Next;
                });
            }
            catch (Exception e)
            {
                Fail(id, e);
                EditorApplication.delayCall += Next;
            }
        }

        private static void Fail(string id, Exception e)
        {
            failures++;
            Debug.LogError("[VMB matrix] FAIL " + id + ": " + e);
        }

        private static void UseQuestPreset(GameObject root)
        {
            const string path = "Assets/Fermata/FermataFT/Avatars/Salt/Prefabs/1_for QuestPro,Pico4Pro/FermataFT_QuestPro,Pico4Pro.prefab";
            var vive = root.GetComponentsInChildren<Transform>(true).Single(t => t.name == "FermataFT_Full Features(VIVE)");
            var quest = (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path), vive.parent);
            UnityEngine.Object.DestroyImmediate(vive.gameObject);
            foreach (var part in quest.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (!part) continue;
                var obj = new SerializedObject(part);
                var field = obj.FindProperty("targetRenderer");
                if (field == null) continue;
                field.objectReferenceValue = root.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
                obj.ApplyModifiedPropertiesWithoutUndo();
            }
        }
    }
}
#endif
