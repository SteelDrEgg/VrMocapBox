#if UNITY_EDITOR_WIN && VMB_VRC
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using UnityEditor;
using UnityEngine;
using Descriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;
using Object = UnityEngine.Object;
using Package = UnityEditor.PackageManager.PackageInfo;

namespace VrMocapBox.Integrations
{
    internal sealed class WarudoTask
    {
        internal const string Input = "Assets/VmbInput";
        private const string Lil = "Packages/jp.lilxyzw.liltoon";
        private const string Marker = ".vmb-task.json";

        public int schema = 1;
        public string id = Guid.NewGuid().ToString("N");
        public string icon;
        public string avatar, modName, author, modVersion = "1.0.0", description = "";
        public string character = Input + "/Character.prefab";
        public string profile = Input + "/.profile.json";
        public string fx, additive, lilToonVersion;
        public long fxLocalId, additiveLocalId;
        public int animatorTargets, shapeTargets, materialSlots, clips;
        public readonly Dictionary<string, string> dependencies = new Dictionary<string, string>();
        public readonly List<string> excludedScripts = new List<string>();

        internal static string InputError(GameObject source, string name, string author, string version, Texture2D icon)
        {
            if (!source || !source.GetComponent<Descriptor>() || EditorUtility.IsPersistent(source))
                return "Select a scene avatar with a VRChat descriptor.";
            if (string.IsNullOrWhiteSpace(name)) return "Enter a mod name.";
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith("."))
                return "Mod name must be a valid file name and cannot end with a period.";
            if (string.IsNullOrWhiteSpace(author)) return "Enter an author.";
            if (!Version.TryParse(version, out var parsed) || parsed.Build < 0 || parsed.Revision >= 0 ||
                version.Any(c => c != '.' && (c < '0' || c > '9')))
                return "Enter a numeric version such as 1.0.0.";
            if (icon)
            {
                var ext = Path.GetExtension(AssetDatabase.GetAssetPath(icon)).ToLowerInvariant();
                if (ext != ".png" && ext != ".jpg" && ext != ".jpeg")
                    return "Select a PNG or JPEG texture for the icon.";
            }
            return null;
        }

        internal static WarudoTask Stage(string project, GameObject source, string name, string author,
            Action<string> progress = null, string version = "1.0.0", Texture2D icon = null)
        {
            var error = InputError(source, name, author, version, icon);
            if (error != null) throw new ArgumentException(error);
            var task = new WarudoTask { avatar = source.name, modName = name, author = author, modVersion = version };
            var component = source.GetComponent<VmbFaceTracking>();
            bool inactive = component && component.IncludeInactiveMeshes;
            using (WarudoProject.Acquire(project))
            {
                var stage = Path.Combine(project, ".stage-" + task.id);
                Directory.CreateDirectory(stage);
                try
                {
                    if (icon)
                    {
                        var path = AssetDatabase.GetAssetPath(icon);
                        var ext = Path.GetExtension(path).ToLowerInvariant();
                        File.Copy(Physical(path), Path.Combine(stage, "ModIcon" + ext));
                        task.icon = Input + "/ModIcon" + ext;
                    }
                    progress?.Invoke(FaceTrackingInspector.BuildCopy == null ? "Avatar copy" : "NDMF");
                    FaceTrackingInspector.WithBuildCopy(source, (copy, dir) =>
                    {
                        progress?.Invoke("Migration");
                        task.Capture(copy, dir, inactive, project, stage);
                        return true;
                    });
                    progress?.Invoke("Publishing input");
                    File.WriteAllText(Path.Combine(stage, Marker), JsonConvert.SerializeObject(task, Formatting.Indented));
                    Publish(project, stage);
                    return task;
                }
                finally { if (Directory.Exists(stage)) Directory.Delete(stage, true); }
            }
        }

        private static void Publish(string project, string stage)
        {
            var current = Path.Combine(project, Input);
            if (!Directory.Exists(current))
            {
                Directory.Move(stage, current);
                return;
            }
            var old = Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(current, Marker)));
            if ((int?)old["schema"] != 1 || !Guid.TryParseExact((string)old["id"], "N", out _) ||
                (string)old["character"] != Input + "/Character.prefab" ||
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Unrecognized VMB input directory.");
            var previous = Path.Combine(project, ".previous-" + Guid.NewGuid().ToString("N"));
            Directory.Move(current, previous);
            try { Directory.Move(stage, current); }
            catch { Directory.Move(previous, current); throw; }
            try { Directory.Delete(previous, true); }
            catch (IOException e) { Debug.LogWarning("Old task outside Assets: " + e.Message); }
        }

        private void Capture(GameObject copy, string dir, bool inactive, string project, string stage)
        {
            var descriptor = copy.GetComponent<Descriptor>();
            var reason = DescriptorSnapshot.Diagnose(copy, descriptor);
            if (reason != null) throw new InvalidOperationException(reason);
            var snapshot = new DescriptorSnapshot { Preview = true };
            snapshot.Capture(descriptor);
            snapshot.ResolvePaths(copy);
            var data = snapshot.Bind(copy, inactive);
            if (data.rules.Length == 0) throw new InvalidOperationException(DescriptorSnapshot.InvalidMappings);
            animatorTargets = data.rules.Count(x => string.IsNullOrEmpty(x.mesh));
            shapeTargets = data.rules.Length - animatorTargets;
            File.WriteAllText(Path.Combine(stage, ".profile.json"), ProfileJson.Serialize(data));

            var animator = copy.GetComponent<Animator>();
            if (!animator || !animator.avatar) throw new InvalidOperationException("Missing Animator or Avatar.");
            // Some prefabs serialize an eye-look preview pose. Warudo uses the
            // exported local rotations as rest, including when tracking is off.
            Action restoreEyes = null;
            if (data.eyeBones != null || data.optionalEyeBones != null)
            {
                var eyes = descriptor.customEyeLookSettings;
                var rest = eyes.eyesLookingStraight;
                var left = eyes.leftEye;
                var right = eyes.rightEye;
                bool Matches(Quaternion l, Quaternion r) =>
                    Quaternion.Angle(left.localRotation, l) < 0.1f &&
                    Quaternion.Angle(right.localRotation, r) < 0.1f;
                if (left && right && left != right && animator.isHuman &&
                    left == animator.GetBoneTransform(HumanBodyBones.LeftEye) &&
                    right == animator.GetBoneTransform(HumanBodyBones.RightEye) &&
                    Mathf.Abs(Quaternion.Dot(rest.left, rest.left) - 1) < 0.001f &&
                    Mathf.Abs(Quaternion.Dot(rest.right, rest.right) - 1) < 0.001f &&
                    !Matches(rest.left, rest.right) &&
                    new[] { eyes.eyesLookingDown, eyes.eyesLookingUp, eyes.eyesLookingLeft, eyes.eyesLookingRight }
                        .Any(pose => Matches(pose.left, pose.right)))
                {
                    var l = rest.left;
                    var r = rest.right;
                    restoreEyes = () =>
                    {
                        left.localRotation = l;
                        right.localRotation = r;
                        Debug.Log("[VMB] Restored descriptor straight eye pose on export copy.");
                    };
                }
            }
            RuntimeAnimatorController Layer(Descriptor.AnimLayerType type) =>
                descriptor.baseAnimationLayers.FirstOrDefault(l => l.type == type && !l.isDefault).animatorController;
            var controller = animator.runtimeAnimatorController = Layer(Descriptor.AnimLayerType.FX);
            var add = Layer(Descriptor.AnimLayerType.Additive);
            fx = AssetDatabase.GetAssetPath(controller);
            additive = AssetDatabase.GetAssetPath(add);
            clips = controller ? controller.animationClips.Length : 0;
            materialSlots = copy.GetComponentsInChildren<Renderer>(true).Sum(r => r.sharedMaterials.Length);
            foreach (var node in copy.GetComponentsInChildren<Transform>(true))
                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(node.gameObject);
            foreach (var script in copy.GetComponentsInChildren<MonoBehaviour>(true).Reverse())
                if (script) Object.DestroyImmediate(script);
            foreach (var renderer in copy.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (renderer.sharedMesh && !EditorUtility.IsPersistent(renderer.sharedMesh))
                    AssetDatabase.CreateAsset(renderer.sharedMesh, dir + "/" + renderer.GetInstanceID() + ".asset");
            var prefab = dir + "/Character.prefab";
            // Assigning the FX controller may rebind the Animator to the source pose.
            restoreEyes?.Invoke();
            PrefabUtility.SaveAsPrefabAsset(copy, prefab, out var saved);
            if (!saved) throw new IOException("Could not save Character.prefab.");
            // Flush only generated assets. Never save unrelated user edits.
            foreach (var guid in AssetDatabase.FindAssets("", new[] { dir }))
                AssetDatabase.SaveAssetIfDirty(new GUID(guid));
            if (controller && !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(controller, out _, out fxLocalId))
                throw new IOException("FX controller was not persisted.");
            if (add && !AssetDatabase.TryGetGUIDAndLocalFileIdentifier(add, out _, out additiveLocalId))
                throw new IOException("Additive controller was not persisted.");
            var roots = add ? new[] { prefab, additive } : new[] { prefab };
            var paths = AssetDatabase.GetDependencies(roots, true);
            Transfer(project, stage, prefab, paths);
            string Resolve(string path) => string.IsNullOrEmpty(path) ? null : dependencies[AssetDatabase.AssetPathToGUID(path)];
            fx = Resolve(fx);
            additive = Resolve(additive);
        }

        private static string Physical(string path)
        {
            if (!path.StartsWith("Packages/", StringComparison.Ordinal)) return path;
            var pkg = Package.FindForAssetPath(path);
            if (pkg == null) throw new IOException("Cannot resolve " + path);
            return Path.Combine(pkg.resolvedPath, path.Substring(pkg.assetPath.Length + 1));
        }

        private static IEnumerable<string> MetaFiles(string folder, string excluded)
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*.meta")) yield return file;
            foreach (var child in Directory.EnumerateDirectories(folder))
            {
                if (Path.GetFullPath(child).Equals(excluded, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var file in MetaFiles(child, excluded)) yield return file;
            }
        }

        private void Transfer(string project, string stage, string prefab, string[] paths)
        {
            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var root in new[] { "Assets", "Packages" })
            foreach (var meta in MetaFiles(Path.Combine(project, root), Path.GetFullPath(Path.Combine(project, Input))))
            {
                var line = File.ReadLines(meta).Take(5).FirstOrDefault(l => l.StartsWith("guid: "));
                if (line == null) continue;
                var key = line.Substring(6).Trim();
                if (known.TryGetValue(key, out var conflict))
                    throw new IOException("Duplicate SDK GUID: " + conflict + " and " + meta);
                known.Add(key, meta);
            }
            foreach (var path in paths)
            {
                if (path.StartsWith("Resources/") || path.StartsWith("Library/")) continue;
                var guid = AssetDatabase.AssetPathToGUID(path);
                if (!Guid.TryParseExact(guid, "N", out _)) throw new IOException("Missing GUID: " + path);
                if (path.StartsWith(Lil + "/", StringComparison.Ordinal))
                {
                    if (known.TryGetValue(guid, out var duplicate) &&
                        !Path.GetFullPath(duplicate).Equals(Path.GetFullPath(Path.Combine(project, path + ".meta")), StringComparison.OrdinalIgnoreCase))
                        throw new IOException("lilToon GUID conflict: " + duplicate);
                    var pkg = Package.FindForAssetPath(path);
                    lilToonVersion = pkg.version;
                    var dst = Path.Combine(project, Lil);
                    if (!Directory.Exists(dst))
                    {
                        var temp = stage + "-lil";
                        try
                        {
                            WarudoProject.CopyTree(pkg.resolvedPath, temp);
                            Directory.Move(temp, dst);
                        }
                        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
                    }
                    if (!File.Exists(Path.Combine(project, path)) ||
                        !File.ReadLines(Path.Combine(project, path + ".meta")).Contains("guid: " + guid) ||
                        Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(Path.Combine(dst, "package.json")))["version"]?.ToString() != pkg.version)
                        throw new IOException("Incompatible lilToon package in build project: " + path);
                    dependencies.Add(guid, path);
                    continue;
                }
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".cs": case ".dll": case ".asmdef": case ".asmref":
                        excludedScripts.Add(path);
                        continue;
                }
                if (known.TryGetValue(guid, out var existing))
                    throw new IOException("GUID conflict: " + path + " and " + existing);
                var relative = path == prefab ? "Character.prefab" : "Dependencies/" + path;
                var dest = Path.Combine(stage, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(dest));
                var source = Physical(path);
                File.Copy(source, dest);
                File.Copy(source + ".meta", dest + ".meta");
                dependencies.Add(guid, Input + "/" + relative);
            }
        }
    }
}
#endif
