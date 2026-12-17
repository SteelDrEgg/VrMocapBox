#if VMB_VRC
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Descriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;
using Mode = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.ParameterBehaviorTargetMode;
using Gaze = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor.CustomEyeLookSettings.EyeGazeMode;

namespace VrMocapBox.Integrations
{
    internal sealed class DescriptorSnapshot
    {
        internal const string InvalidMappings = "No valid FT mappings.";
        internal static string Diagnose(Descriptor descriptor) =>
            descriptor && descriptor.enableFaceTracking ? null : "Native face tracking is disabled on the Avatar Descriptor.";

        private readonly List<FaceRule> parameters = new List<FaceRule>();
        private readonly List<(string set, string shape, ShapeCompiler.Part part)> shapes =
            new List<(string, string, ShapeCompiler.Part)>();
        private readonly List<SkinnedMeshRenderer> renderers = new List<SkinnedMeshRenderer>();
        private readonly List<string> paths = new List<string>();
        private readonly List<string> notes = new List<string>();
        private EyeLimits eyes;
        private bool optionalEyes;
        public string Name;
        public bool Active;

        internal bool Preview;
        internal FaceParameter[] TrackingDefaults;
        internal int Expressions { get; private set; }
        internal readonly List<string> Warnings = new List<string>();
        internal readonly List<string> Information = new List<string>();
        internal void Warn(string message) { Warnings.Add(message); notes.Add(message); }
        internal void Info(string message) { Information.Add(message); notes.Add(message); }
        internal void Summary(string message) => notes.Insert(0, message);

        public void Capture(Descriptor d)
        {
            Name = d.name;
            var keys = new HashSet<string>();
            for (int i = 0; i < (int)Descriptor.FaceTrackingKey.Max; i++)
                if (d.useAllTrackingKeys || Descriptor.IsBasicFaceTrackingKey(i))
                    keys.Add(((Descriptor.FaceTrackingKey)i).ToString());

            var defaults = new Dictionary<string, float>();
            var weights = new Dictionary<string, FaceRule>();
            var effects = new List<(Descriptor.FaceTrackingParameterBehavior behavior, FaceRule rule)>();
            if (d.faceTrackingBlendshapesSetList != null)
            foreach (var set in d.faceTrackingBlendshapesSetList)
            {
                if (set == null || string.IsNullOrWhiteSpace(set.setName)) continue;
                if (defaults.ContainsKey(set.setName)) Warn("Duplicate set: " + set.setName);
                else defaults.Add(set.setName, set.setWeight);
            }
            if (d.faceTrackingParameterBehaviors != null)
            foreach (var b in d.faceTrackingParameterBehaviors)
            {
                if (b == null) continue;
                string target = b.targetMode == Mode.ForwardToAnimator ? b.outputParameterName :
                    b.targetMode == Mode.ApplyBlendSetWeight ? b.targetBlendSetName : b.targetBlendshapeName;
                try
                {
                    var rule = Parameter(b, keys, target);
                    rule.min = rule.program != null && b.targetMode == Mode.ForwardToAnimator ? -1 : 0;
                    rule.max = 1;
                    new FaceProfile { version = FaceProfile.CurrentVersion, mode = "native", rules = new[] { rule } }.Validate();
                    if (rule.program != null) Expressions++;
                    switch (b.targetMode)
                    {
                        case Mode.ForwardToAnimator: parameters.Add(rule); break;
                        case Mode.ApplyBlendSetWeight:
                            if (!defaults.ContainsKey(target)) Warn("Missing set: " + target);
                            else if (weights.ContainsKey(target)) Warn("Skipped duplicate weight: " + target);
                            else weights.Add(target, rule);
                            break;
                        case Mode.ApplyToBlendshape:
                        case Mode.LimitBlendshapeMin:
                        case Mode.LimitBlendshapeMax: effects.Add((b, rule)); break;
                        default: Warn("Unsupported behavior: " + b.targetMode); break;
                    }
                }
                catch (FormatException e) { Warn($"Skipped {b.targetMode} {target}: {e.Message}"); }
            }

            foreach (var (b, rule) in effects)
            {
                string name = b.weightBlendSetName;
                var part = new ShapeCompiler.Part { source = rule, kind =
                    b.targetMode == Mode.LimitBlendshapeMin ? ShapeCompiler.Kind.Lower :
                    b.targetMode == Mode.LimitBlendshapeMax ? ShapeCompiler.Kind.Upper : ShapeCompiler.Kind.Value };
                if (!string.IsNullOrWhiteSpace(name) && !weights.TryGetValue(name, out part.weight))
                {
                    if (!defaults.TryGetValue(name, out part.scale))
                    {
                        Warn($"Skipped {rule.target}: missing weight set {name}");
                        continue;
                    }
                    if (part.scale == 0) continue;
                }
                shapes.Add((name, rule.target, part));
            }
            var eye = d.customEyeLookSettings;
            bool bonesOnly = d.enableEyeLook && eye.eyeGazeMode == Gaze.BoneRotation;
            bool legacyBlink = d.enableEyeLook && eye.eyelidType != Descriptor.EyelidType.None &&
                eye.eyelidType != Descriptor.EyelidType.FaceTracking;
            if (d.faceTrackingMeshes != null)
                renderers.AddRange(d.faceTrackingMeshes.Take(16));
            if (d.faceTrackingMeshes?.Count > 16) Warn("Only the first 16 face meshes are used");
            if (d.faceTrackingBlendshapesSetList != null)
            foreach (var set in d.faceTrackingBlendshapesSetList)
            {
                if (set?.faceTrackingBlendshapeNames == null) continue;
                weights.TryGetValue(set.setName ?? "", out var weight);
                if (weight == null && set.setWeight == 0) continue;
                int start = shapes.Count;
                for (int i = 0; i < set.faceTrackingBlendshapeNames.Length; i++)
                {
                    string shape = set.faceTrackingBlendshapeNames[i];
                    if (string.IsNullOrWhiteSpace(shape)) continue;
                    string key = ((Descriptor.FaceTrackingKey)i).ToString();
                    if ((bonesOnly && key.StartsWith("EyeLook", StringComparison.Ordinal)) ||
                        (legacyBlink && key.StartsWith("EyeClosed", StringComparison.Ordinal)))
                    {
                        Info($"Skipped {shape}: Eye Look mode disables {key}");
                        continue;
                    }
                    if (!keys.Contains(key)) { Warn($"Skipped {set.setName}/{shape}: unavailable key {key}"); continue; }
                    float scale = set.faceTrackingBlendshapeMultipliers != null && i < set.faceTrackingBlendshapeMultipliers.Length
                        ? set.faceTrackingBlendshapeMultipliers[i] : 1;
                    if (scale != 0) shapes.Add((set.setName, shape, new ShapeCompiler.Part {
                        mapping = Expression.Input(key, (weight == null ? set.setWeight : 1) * scale), weight = weight }));
                }
                Info($"Set {set.setName}: {shapes.Count - start} inputs, weight " +
                    (weight == null ? set.setWeight.ToString() : "dynamic"));
            }
            if (d.enableEyeLook)
            {
                optionalEyes = eye.eyeGazeMode == Gaze.FaceTracking;
                if (optionalEyes) Info("Eye Bone Tracking is optional in Warudo.");
                CaptureLimits(d);
            }
            Active = true;
            if (!Preview) Debug.Log($"[VMB] Captured {Name}: {parameters.Count} parameters, {shapes.Count} direct inputs, {renderers.Count} meshes");
        }

        private void CaptureLimits(Descriptor d)
        {
            var e = d.customEyeLookSettings;
            if (e.eyesLookingStraight == null || e.eyesLookingRight == null || e.eyesLookingLeft == null ||
                e.eyesLookingUp == null || e.eyesLookingDown == null)
            {
                Warn("Skipped eye bones: missing rotation settings");
                return;
            }
            var rest = e.eyesLookingStraight;
            float Pair(Quaternion l, Quaternion r) =>
                Mathf.Min(Quaternion.Angle(rest.left, l), Quaternion.Angle(rest.right, r));
            var limits = new EyeLimits {
                inward = Pair(e.eyesLookingRight.left, e.eyesLookingLeft.right),
                outward = Pair(e.eyesLookingLeft.left, e.eyesLookingRight.right),
                up = Pair(e.eyesLookingUp.left, e.eyesLookingUp.right),
                down = Pair(e.eyesLookingDown.left, e.eyesLookingDown.right)
            };
            try { limits.Validate(); eyes = limits; }
            catch (FormatException) { Warn("Skipped eye bones: invalid or zero rotation limits"); }
        }

        private static FaceRule Parameter(Descriptor.FaceTrackingParameterBehavior b, HashSet<string> allowed, string target)
        {
            if (b.combineMode == Descriptor.ParameterBehaviorCombineMode.Custom)
                return Expression.Compile(target, b.customExpression, allowed);
            var terms = new List<FaceTerm>();
            for (int i = 0; i < (b.inputTrackingKeys?.Length ?? 0); i++)
            {
                string key = ((Descriptor.FaceTrackingKey)b.inputTrackingKeys[i]).ToString();
                if (!allowed.Contains(key)) throw new FormatException("Unknown or disabled key " + key);
                terms.Add(Expression.Input(key, 1, b.inputInverted != null && i < b.inputInverted.Length && b.inputInverted[i]));
            }
            string mode = b.combineMode.ToString();
            return new FaceRule { target = target, terms = terms.ToArray(), combine = mode == "Add" ? null : mode };
        }

        public void ResolvePaths(GameObject root)
        {
            foreach (var r in renderers)
            {
                if (!r || !r.transform.IsChildOf(root.transform)) { Warn("Missing face mesh reference"); continue; }
                string path = r.transform == root.transform ? "." : AnimationUtility.CalculateTransformPath(r.transform, root.transform);
                if ((path == "." ? root.transform : root.transform.Find(path)) != r.transform ||
                    r.GetComponents<SkinnedMeshRenderer>().Length != 1)
                {
                    Warn("Ambiguous mesh path: " + path);
                    continue;
                }
                if (!paths.Contains(path)) paths.Add(path);
            }
            if (!Preview) Debug.Log($"[VMB] Resolved paths: {string.Join(", ", paths)}");
        }

        private static bool ActiveMesh(Transform child, Transform root)
        {
            for (var t = child; t != root; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        public FaceProfile Bind(GameObject prefab, bool includeInactive)
        {
            var animator = prefab.GetComponent<Animator>();
            var controller = animator ? animator.runtimeAnimatorController : null;
            while (controller is AnimatorOverrideController wrapper) controller = wrapper.runtimeAnimatorController;
            var floats = new HashSet<string>();
            if (controller is AnimatorController fx)
                foreach (var p in fx.parameters)
                    if (p.type == AnimatorControllerParameterType.Float) floats.Add(p.name);
            var rules = new List<FaceRule>();
            foreach (var group in parameters.GroupBy(x => x.target))
            {
                if (group.Count() != 1) Warn("Duplicate Animator target: " + group.Key);
                // Standalone profiles may target an FX controller assigned later by the exporter.
                else if (Preview || floats.Contains(group.Key)) rules.Add(group.First());
                else Warn("Missing Animator float: " + group.Key + ". Check the exported FX controller.");
            }
            int count = rules.Count;
            var meshes = new Dictionary<string, Mesh>();
            var inactive = new HashSet<string>();
            foreach (var path in paths)
            {
                var child = path == "." ? prefab.transform : prefab.transform.Find(path);
                var r = child ? child.GetComponent<SkinnedMeshRenderer>() : null;
                if (!r || !r.sharedMesh) Warn("Missing renderer: " + path);
                else
                {
                    meshes.Add(path, r.sharedMesh);
                    if (!includeInactive && !ActiveMesh(child, prefab.transform)) inactive.Add(path);
                }
            }
            var skipped = new Dictionary<string, int>();
            foreach (var group in shapes.GroupBy(x => x.shape))
            {
                bool found = false;
                foreach (var mesh in meshes)
                {
                    if (mesh.Value.GetBlendShapeIndex(group.Key) < 0) continue;
                    found = true;
                    if (inactive.Contains(mesh.Key))
                    {
                        skipped.TryGetValue(mesh.Key, out int n);
                        skipped[mesh.Key] = n + 1;
                        continue;
                    }
                    rules.Add(new ShapeCompiler().Compile(group.Key, mesh.Key, group.Select(x => x.part).ToList()));
                }
                if (!found) Warn($"Missing shape: {group.First().set}/{group.Key}");
            }
            foreach (var pair in skipped) Info($"Skipped inactive mesh {pair.Key}: {pair.Value} shapes");
            var profile = new FaceProfile { version = FaceProfile.CurrentVersion, mode = "native", rules = rules.ToArray() };
            BindEyes(animator, profile);
            if (!Preview && rules.Count == 0) Warn("No valid mappings. Check the exported Animator and mesh paths.");
            Summary($"Bound {count} Animator floats, {rules.Count - count} shapes, eyes=" +
                (eyes == null ? "off" : optionalEyes ? "optional" : "on"));
            return profile;
        }

        internal void BindVrcftEyes(Descriptor descriptor, FaceProfile profile, bool gazeInputs)
        {
            if (!descriptor.enableEyeLook) return;
            // A controller with gaze inputs can already animate the eyes. Keep its
            // rotation unless the user explicitly requests eye bone compensation.
            optionalEyes = gazeInputs || descriptor.customEyeLookSettings.eyeGazeMode == Gaze.FaceTracking;
            CaptureLimits(descriptor);
            BindEyes(descriptor.GetComponent<Animator>(), profile);
        }

        private void BindEyes(Animator animator, FaceProfile profile)
        {
            if (eyes != null && (!animator || !animator.isHuman || !animator.GetBoneTransform(HumanBodyBones.LeftEye)
                || !animator.GetBoneTransform(HumanBodyBones.RightEye)))
            {
                eyes = null;
                Warn("Skipped eye bones: missing humanoid eyes");
            }
            if (optionalEyes) profile.optionalEyeBones = eyes;
            else profile.eyeBones = eyes;
        }

        public string Report => string.Join("\n", notes);
    }
}
#endif
