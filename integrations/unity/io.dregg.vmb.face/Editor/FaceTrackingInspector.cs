using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace VrMocapBox.Integrations
{
    [CustomEditor(typeof(VmbFaceTracking))]
    internal sealed class FaceTrackingInspector : Editor
    {
        private const string Last = "io.dregg.vmb.face.lastBake";
        private bool showReport;
#if VMB_VRC
        private bool advanced;
        internal static Func<GameObject, Action> EnableFx;
#endif
        internal static void Record(string path, string report, bool success)
        {
            SessionState.SetString(Last, $"{(success ? "Embedded" : "Failed")} · {DateTime.Now:g}\n{path}\n{report}");
        }

        internal static void RecordSkipped(string avatar, string reason)
        {
            SessionState.SetString(Last, $"Skipped · {DateTime.Now:g}\n{avatar}\n{reason}");
            Debug.LogWarning($"[VMB] {avatar}: Profile skipped. {reason}");
        }

        private void DrawReport()
        {
            var report = SessionState.GetString(Last, "");
            if (report.Length == 0) return;
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Last Bake · All Avatars", EditorStyles.boldLabel);
            var lines = report.Split('\n');
            EditorGUILayout.HelpBox(string.Join("\n", lines.Take(3)),
                report.StartsWith("Failed") ? MessageType.Error :
                report.StartsWith("Skipped") ? MessageType.Warning : MessageType.None);
            if (lines.Length > 3 && (showReport = EditorGUILayout.Foldout(showReport, "Binding details", true)))
                EditorGUILayout.LabelField(string.Join("\n", lines.Skip(3)), EditorStyles.wordWrappedLabel);
        }

#if VMB_VRC
        private DescriptorSnapshot preview;
        private bool showWarnings, showInfo;
        private MessageType severity;
        private string summary;
        private void OnEnable() => Undo.undoRedoPerformed += Invalidate;
        private void OnDisable() => Undo.undoRedoPerformed -= Invalidate;
        private void Invalidate()
        {
            summary = null;
            preview = null;
            severity = MessageType.None;
        }

        internal static Func<GameObject, string, bool> BuildCopy;

        private string Analyze(out FaceProfile profile)
        {
            profile = null;
            if (BuildCopy == null) return "Source\n" + Preview(((VmbFaceTracking)target).gameObject, out profile);
            try
            {
                FaceProfile result = null;
                var report = WithBuildCopy(((VmbFaceTracking)target).gameObject,
                    (copy, _) => Preview(copy, out result));
                profile = result;
                return "NDMF preview\n" + report;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                preview = null;
                severity = MessageType.Error;
                return "Analysis failed.";
            }
        }

        // Consume generated assets synchronously. The preview scene and NDMF container
        // are both destroyed before this method returns.
        internal static T WithBuildCopy<T>(GameObject source, Func<GameObject, string, T> consume)
        {
            var scene = EditorSceneManager.NewPreviewScene();
            string assets = null;
            try
            {
                // Some NDMF passes add sub-assets to the build container. Keep it alive through Bind.
                var guid = AssetDatabase.CreateFolder("Assets", "VmbAnalysis_" + Guid.NewGuid().ToString("N"));
                assets = AssetDatabase.GUIDToAssetPath(guid);
                if (string.IsNullOrEmpty(assets)) throw new IOException("Cannot create analysis folder.");
                var parent = EditorUtility.CreateGameObjectWithHideFlags("Analysis", HideFlags.HideAndDontSave);
                UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(parent, scene);
                var copy = Instantiate(source, parent.transform);
                copy.transform.SetParent(null, true);
                copy.SetActive(true);
                if (BuildCopy != null && !BuildCopy(copy, assets)) throw new InvalidOperationException("NDMF build failed.");
                return consume(copy, assets);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                if (!string.IsNullOrEmpty(assets) && AssetDatabase.IsValidFolder(assets) && !AssetDatabase.DeleteAsset(assets))
                    Debug.LogWarning("[VMB] Could not remove analysis folder: " + assets);
            }
        }

        private string Preview(GameObject root, out FaceProfile profile)
        {
            profile = null;
            try
            {
                var source = (VmbFaceTracking)target;
                severity = MessageType.Error;
                var snapshot = preview = new DescriptorSnapshot { Preview = true };
                var descriptor = root.GetComponent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>();
                var reason = DescriptorSnapshot.Diagnose(root, descriptor);
                if (reason != null)
                {
                    severity = MessageType.Warning;
                    return reason;
                }
                snapshot.Capture(descriptor);
                snapshot.ResolvePaths(root);
                profile = snapshot.Bind(root, source.IncludeInactiveMeshes);
                int shapes = profile.rules.Count(x => !string.IsNullOrEmpty(x.mesh));
                if (profile.rules.Length == 0)
                    return DescriptorSnapshot.InvalidMappings;
                severity = snapshot.Warnings.Count == 0 ? MessageType.None : MessageType.Warning;
                return $"Animator targets: {profile.rules.Length - shapes}\n" +
                    $"Direct blendshapes: {shapes}\nCustom expressions: {snapshot.Expressions}\n" +
                    $"Eye bones: {(profile.eyeBones != null ? "On" : profile.optionalEyeBones != null ? "Optional in Warudo" : "Off")}";
            }
            catch (Exception e) { profile = null; Debug.LogException(e); return "Preview failed."; }
        }

        internal void ExportProfile(Func<string, string> choosePath)
        {
            summary = Analyze(out var profile);
            if (profile == null || profile.rules.Length == 0) return;
            var json = ProfileJson.Serialize(profile);
            string name = string.Concat(target.name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
            string path = choosePath(name);
            if (string.IsNullOrEmpty(path)) return;
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a .json file.");
            File.WriteAllText(path, json);
            summary = "Exported " + Path.GetFileName(path) + "\n" + summary;
            Debug.Log("[VMB] Exported " + path);
        }
#endif
        private bool HasDescriptor
        {
            get
            {
#if VMB_VRC
                var d = ((VmbFaceTracking)target).GetComponent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>();
                return d && d.enableFaceTracking;
#else
                return false;
#endif
            }
        }

        public override void OnInspectorGUI()
        {
            bool native = HasDescriptor;
#if VMB_VRC
            using (new EditorGUI.DisabledScope(EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Analyze"))
                {
                    summary = Analyze(out _);
                    GUIUtility.ExitGUI();
                }
            }
            if (summary == null && native) summary = "Source\n" + Preview(((VmbFaceTracking)target).gameObject, out _);
            EditorGUILayout.HelpBox(summary ?? "Source has no FT mappings.", severity);
            var enableFx = EnableFx?.Invoke(((VmbFaceTracking)target).gameObject);
            if (enableFx != null)
            {
                EditorGUILayout.HelpBox("Pumkin FX assignment is off.", MessageType.Warning);
                using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
                    if (GUILayout.Button("Enable FX Assignment")) enableFx();
            }
            if (preview != null)
            {
                if (preview.Warnings.Count > 0 && (showWarnings = EditorGUILayout.Foldout(showWarnings,
                    $"Warnings ({preview.Warnings.Count})", true)))
                    EditorGUILayout.HelpBox(string.Join("\n", preview.Warnings), MessageType.Warning);
                if (preview.Information.Count > 0 && (showInfo = EditorGUILayout.Foldout(showInfo,
                    $"Details and eye tracking ({preview.Information.Count})", true)))
                    EditorGUILayout.HelpBox(string.Join("\n", preview.Information), MessageType.Info);
            }
            using (new EditorGUI.DisabledScope(EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Export Profile"))
                {
                    try { ExportProfile(name => EditorUtility.SaveFilePanel("Export Profile", "", name, "json")); }
                    catch (Exception e) { EditorUtility.DisplayDialog("Export failed", e.Message, "OK"); }
                    GUIUtility.ExitGUI();
                }
            }
#endif
            DrawReport();
            EditorGUILayout.Space();
#if VMB_VRC
            if (!(advanced = EditorGUILayout.Foldout(advanced, "Advanced", true))) return;
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(VmbFaceTracking.IncludeInactiveMeshes)));
            if (serializedObject.ApplyModifiedProperties()) Invalidate();
            if (EnableFx != null)
                EditorGUILayout.LabelField("Pumkin bakes automatically.", EditorStyles.miniLabel);
#endif
            using (new EditorGUI.DisabledScope(EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (!GUILayout.Button("Bake Profile")) return;
            }
            try
            {
                string path = EditorUtility.OpenFolderPanel("Select the Mod folder containing Character.prefab", Application.dataPath, "");
                if (string.IsNullOrEmpty(path)) return;
                string folder = FileUtil.GetProjectRelativePath(path.Replace('\\', '/'));
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(folder + "/Character.prefab");
                if (!prefab) throw new IOException("Choose a Mod folder under Assets containing Character.prefab.");
                string json, report = null;
#if VMB_VRC
                if (native)
                {
                    var source = (VmbFaceTracking)target;
                    var snapshot = new DescriptorSnapshot();
                    snapshot.Capture(source.GetComponent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>());
                    snapshot.ResolvePaths(source.gameObject);
                    var profile = snapshot.Bind(prefab, source.IncludeInactiveMeshes);
                    report = snapshot.Report;
                    Debug.Log("[VMB] " + report);
                    if (profile.rules.Length == 0) throw new FormatException(report);
                    json = ProfileJson.Serialize(profile);
                    if (!EditorUtility.DisplayDialog("Bake Profile", snapshot.Report.Split('\n')[0] +
                        "\n\nUpdate " + folder + "/Character.prefab?", "Bake", "Cancel")) return;
                }
                else
#endif
                {
                    var file = EditorUtility.OpenFilePanel("Select a VMB Face Profile", "", "json");
                    if (string.IsNullOrEmpty(file)) return;
                    if (new FileInfo(file).Length > 1048576) throw new FormatException("Profile exceeds 1 MiB");
                    json = File.ReadAllText(file);
                }
                ManualBake.Bake(folder, json, report);
            }
            catch (Exception e) { EditorUtility.DisplayDialog("Bake Profile failed", e.Message, "OK"); }
        }
    }
}
