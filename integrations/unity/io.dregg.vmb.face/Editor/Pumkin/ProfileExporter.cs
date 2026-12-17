#if VMB_VRC && VMB_NDMF && VMB_PUMKIN
using System;
using System.IO;
using System.Linq;
using nadena.dev.ndmf;
using Pumkin.WarudoExporter;
using UnityEditor;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VrMocapBox.Integrations;

[assembly: ExportsPlugin(typeof(ProfileExporter))]

namespace VrMocapBox.Integrations
{
    [InitializeOnLoad]
    internal static class ExporterDiagnostics
    {
        static ExporterDiagnostics()
        {
            FaceTrackingInspector.EnableFx = root =>
            {
                var exporter = root.GetComponent<PumkinsWarudoExporter>();
                if (!exporter || exporter.doNotExportOrBuild || exporter.assignFxControllerToAnimator) return null;
                return () =>
                {
                    var settings = new SerializedObject(exporter);
                    settings.FindProperty(nameof(exporter.assignFxControllerToAnimator)).boolValue = true;
                    settings.ApplyModifiedProperties();
                };
            };
        }
    }

    public sealed class ProfileExporter : Plugin<ProfileExporter>
    {
        private const string Pumkin = "Pumkin.WarudoExporter.NdmfPlugin.PumkinsVrcToWarudoPlugin";
        protected override void Configure()
        {
            InPhase(BuildPhase.Transforming).AfterPlugin("nadena.dev.modular-avatar").BeforePlugin(Pumkin)
                .Run("Read native face tracking", ctx =>
                {
                    if (!SessionState.GetBool("Pumkin.IsWarudoBuild", false)) return;
                    ProfileWriter.Pending = null;
                    var root = ctx.AvatarRootObject;
                    var component = root.GetComponent<VmbFaceTracking>();
                    if (!component || !component.enabled) return;
                    if (component.Mode == FaceTrackingMode.VRCFT)
                    {
                        FaceTrackingInspector.RecordSkipped(root.name, "Use VMB Warudo Exporter for VRCFT.");
                        return;
                    }
                    var exporter = root.GetComponent<PumkinsWarudoExporter>();
                    var descriptor = root.GetComponent<VRCAvatarDescriptor>();
                    if (!exporter || exporter.doNotExportOrBuild) return;
                    try
                    {
                        var reason = DescriptorSnapshot.Diagnose(descriptor);
                        if (reason != null)
                        {
                            FaceTrackingInspector.RecordSkipped(root.name, reason);
                            return;
                        }
                        ctx.GetState<DescriptorSnapshot>().Capture(descriptor);
                    }
                    catch (Exception ex) { Debug.LogWarning("[VMB] Cannot read descriptor: " + ex); }
                });
            InPhase(BuildPhase.Optimizing).AfterPlugin(Pumkin).Run("Resolve face mesh paths", ctx =>
            {
                var snapshot = ctx.GetState<DescriptorSnapshot>();
                if (!snapshot.Active) return;
                try { snapshot.ResolvePaths(ctx.AvatarRootObject); }
                catch (Exception ex) { Debug.LogWarning("[VMB] Cannot resolve face meshes: " + ex); return; }
                ProfileWriter.Pending = snapshot;
                // Pumkin saves Character.prefab synchronously after its post-processors.
                EditorApplication.delayCall += () =>
                {
                    if (ProfileWriter.Pending != snapshot) return;
                    ProfileWriter.Pending = null;
                    Debug.LogWarning("[VMB] No Character.prefab imported for " + snapshot.Name);
                };
            });
        }
    }

    internal sealed class ProfileWriter : AssetPostprocessor
    {
        internal static DescriptorSnapshot Pending;

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] from)
        {
            if (Pending == null) return;
            string path = imported.FirstOrDefault(p => p.EndsWith("/Character.prefab", StringComparison.OrdinalIgnoreCase));
            if (path == null) return;
            var snapshot = Pending;
            Pending = null;
            try
            {
                var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var component = prefab.GetComponent<VmbFaceTracking>();
                if (!component) throw new InvalidOperationException("VMB component missing on exported prefab");
                var profile = snapshot.Bind(prefab, component.IncludeInactiveMeshes);
                var dir = Directory.CreateDirectory("VmbProfiles");
                string name = string.Concat(snapshot.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                string file = Path.Combine(dir.FullName, name);
                File.WriteAllText(file + ".txt", path + "\n" + snapshot.Report);

                if (profile.TargetCount == 0)
                {
                    FaceTrackingInspector.RecordSkipped(snapshot.Name, DescriptorSnapshot.InvalidMappings);
                    return;
                }

                var json = ProfileJson.Serialize(profile);
                using (var edit = new PrefabUtility.EditPrefabContentsScope(path))
                {
                    var carrier = edit.prefabContentsRoot.GetComponent<VmbFaceTracking>();
                    carrier.ProfileJson = json;
                    EditorUtility.SetDirty(carrier);
                }
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path).GetComponent<VmbFaceTracking>().ProfileJson != json)
                    throw new IOException("Could not verify embedded profile.");
                FaceTrackingInspector.Record(path, snapshot.Report, true);
                File.WriteAllText(file + ".json", json);
                Debug.Log($"[VMB] Exported {file}.json\n{snapshot.Report}");
            }
            catch (Exception ex)
            {
                FaceTrackingInspector.Record(path, ex.Message + "\n" + snapshot.Report, false);
                Debug.LogWarning("[VMB] Profile export failed: " + ex); }
        }
    }
}
#endif
