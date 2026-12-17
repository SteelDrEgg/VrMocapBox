using System;
using System.IO;
using System.Linq;
using UnityEditor;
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

        private string Analyze(out FaceProfile profile)
        {
            profile = null;
            var source = ((VmbFaceTracking)target).gameObject;
            if (AvatarBuild.BuildCopy == null) return "Source\n" + Preview(source, out profile);
            try
            {
                FaceProfile result = null;
                var report = AvatarBuild.WithBuildCopy(source, (copy, _) => Preview(copy, out result));
                profile = result;
                return "NDMF preview\n" + report;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                preview = null;
                severity = MessageType.Error;
                return "Analysis failed. " + ex.Message;
            }
        }

        private string Preview(GameObject root, out FaceProfile profile)
        {
            var snapshot = preview = new DescriptorSnapshot { Preview = true };
            try
            {
                profile = FaceAnalysis.Analyze(root, (VmbFaceTracking)target, snapshot);
                severity = snapshot.Warnings.Count == 0 ? MessageType.None : MessageType.Warning;
                if (profile.IsVrcft) return snapshot.Report.Split('\n')[0];
                return $"Native · {snapshot.Report.Split('\n')[0]}\nCustom expressions: {snapshot.Expressions}";
            }
            catch (Exception e)
            {
                profile = null;
                severity = MessageType.Error;
                return "Analysis failed. " + e.Message;
            }
        }

        internal void ExportProfile(Func<string, string> choosePath)
        {
            summary = Analyze(out var profile);
            if (profile == null) return;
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
        public override void OnInspectorGUI()
        {
#if VMB_VRC
            var source = (VmbFaceTracking)target;
            serializedObject.Update();
            EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(VmbFaceTracking.Mode)));
            if (serializedObject.ApplyModifiedProperties()) Invalidate();
            if (!source.enabled)
                EditorGUILayout.HelpBox("Warudo Exporter will export this avatar without face tracking.", MessageType.Info);
            var descriptor = source.GetComponent<VRC.SDK3.Avatars.Components.VRCAvatarDescriptor>();
            bool native = source.Mode != FaceTrackingMode.VRCFT && descriptor && descriptor.enableFaceTracking;
            using (new EditorGUI.DisabledScope(EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Analyze"))
                {
                    summary = Analyze(out _);
                    GUIUtility.ExitGUI();
                }
            }
            if (summary == null && native) summary = "Source\n" + Preview(source.gameObject, out _);
            EditorGUILayout.HelpBox(summary ?? "Analyze to check face tracking on the built avatar.", severity);
            var enableFx = source.Mode == FaceTrackingMode.VRCFT ? null : EnableFx?.Invoke(source.gameObject);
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
            if (source.Mode != FaceTrackingMode.VRCFT)
                EditorGUILayout.PropertyField(serializedObject.FindProperty(nameof(VmbFaceTracking.IncludeInactiveMeshes)));
            if (serializedObject.ApplyModifiedProperties()) Invalidate();
            if (EnableFx != null)
                EditorGUILayout.LabelField("Pumkin auto-bake supports Native profiles only.", EditorStyles.miniLabel);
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
                    var snapshot = new DescriptorSnapshot();
                    snapshot.Capture(descriptor);
                    snapshot.ResolvePaths(source.gameObject);
                    var profile = snapshot.Bind(prefab, source.IncludeInactiveMeshes);
                    report = snapshot.Report;
                    Debug.Log("[VMB] " + report);
                    if (profile.TargetCount == 0) throw new FormatException(report);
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
