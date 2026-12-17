namespace VrMocapBox.Integrations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using UnityEngine;

    public enum EyeBoneMode { Profile, On, Off }

    internal sealed class FaceDriver
    {
        private readonly Animator animator;
        private readonly RuntimeAnimatorController controller;
        private readonly List<Binding> bindings = new List<Binding>();
        private readonly VrcftDriver vrcft;
        private bool driven;
        private Eye leftEye, rightEye;
        public string EyeNote { get; private set; }

        public void ConfigureEyes(FaceProfile profile, EyeBoneMode mode)
        {
            leftEye?.Reset();
            rightEye?.Reset();
            leftEye = rightEye = null;
            EyeNote = "";
            if (mode == EyeBoneMode.Off) return;
            var limits = profile.eyeBones;
            if (mode == EyeBoneMode.On && limits == null)
            {
                limits = profile.optionalEyeBones;
                if (limits == null)
                {
                    // Older profiles omitted limits when gaze was handled by the FX controller.
                    limits = new EyeLimits { inward = 30, outward = 30, up = 25, down = 25 };
                    EyeNote = " | Eye bones: default limits";
                }
            }
            if (limits == null) return;
            if (!animator.isHuman || !animator.GetBoneTransform(HumanBodyBones.LeftEye) ||
                !animator.GetBoneTransform(HumanBodyBones.RightEye))
            {
                EyeNote = " | Eye bones unavailable";
                return;
            }
            leftEye = new Eye(animator, limits, true);
            rightEye = new Eye(animator, limits, false);
        }
        private readonly int? userEyeTracking, userFaceTracking;
        private bool? previousEyeTracking, previousFaceTracking;

        private sealed class Eye
        {
            private readonly Transform bone;
            private readonly Quaternion rest;
            private readonly EyeLimits limits;
            private readonly bool left;
            private bool applied;

            public Eye(Animator animator, EyeLimits limits, bool left)
            {
                this.limits = limits;
                this.left = left;
                bone = animator.GetBoneTransform(left ? HumanBodyBones.LeftEye : HumanBodyBones.RightEye);
                if (!bone) throw new ArgumentException(left ? "Missing left eye bone" : "Missing right eye bone");
                rest = bone.localRotation;
            }

            public void Apply(IReadOnlyDictionary<string, float> values)
            {
                if (!bone) return;
                bool hasX = values.TryGetValue(left ? "EyeLeftX" : "EyeRightX", out float x);
                bool hasY = values.TryGetValue(left ? "EyeLeftY" : "EyeRightY", out float y);
                if (!hasX && !hasY) { Reset(); return; }
                bone.localRotation = rest * Quaternion.Euler(limits.Pitch(y), limits.Yaw(x, left), 0);
                applied = true;
            }

            public void Reset()
            {
                if (applied && bone) bone.localRotation = rest;
                applied = false;
            }
        }

        private sealed class Binding
        {
            public FaceRule Rule;
            public SkinnedMeshRenderer Renderer;
            public Mesh Mesh;
            public int Id;
            public bool IsShape => !string.IsNullOrEmpty(Rule.mesh);
        }

        public FaceDriver(Animator animator, FaceProfile profile, EyeBoneMode mode = EyeBoneMode.Profile)
        {
            this.animator = animator;
            controller = animator.runtimeAnimatorController;
            ConfigureEyes(profile, mode);
            var parameters = animator.parameters;
            if (profile.IsVrcft)
            {
                vrcft = new VrcftDriver(animator, parameters, profile.parameters);
                return;
            }
            // VRChat's built-in availability flag can gate eye and brow layers.
            userEyeTracking = parameters.FirstOrDefault(p => p.name == "UserEyeTracking" &&
                p.type == AnimatorControllerParameterType.Bool)?.nameHash;
            userFaceTracking = parameters.FirstOrDefault(p => p.name == "UserFaceTracking" &&
                p.type == AnimatorControllerParameterType.Bool)?.nameHash;
            foreach (var rule in profile.rules)
            {
                var binding = new Binding { Rule = rule };
                if (string.IsNullOrEmpty(rule.mesh))
                {
                    var p = parameters.FirstOrDefault(x => x.name == rule.target &&
                        x.type == AnimatorControllerParameterType.Float);
                    if (p == null) throw new ArgumentException("Missing Animator float: " + rule.target);
                    binding.Id = p.nameHash;
                }
                else
                {
                    var child = rule.mesh == "." ? animator.transform : animator.transform.Find(rule.mesh);
                    var renderer = child == null ? null : child.GetComponent<SkinnedMeshRenderer>();
                    if (!renderer || !renderer.sharedMesh)
                        throw new ArgumentException("Missing renderer: " + rule.mesh);
                    binding.Renderer = renderer;
                    binding.Mesh = renderer.sharedMesh;
                    binding.Id = binding.Mesh.GetBlendShapeIndex(rule.target);
                    if (binding.Id < 0) throw new ArgumentException("Missing shape: " + rule.mesh + "/" + rule.target);
                }
                bindings.Add(binding);
            }
        }

        public bool Matches(Animator target)
        {
            if (!target || target != animator || animator.runtimeAnimatorController != controller) return false;
            foreach (var b in bindings)
                if (b.IsShape && (!b.Renderer || !b.Mesh || b.Renderer.sharedMesh != b.Mesh)) return false;
            return true;
        }

        public void Apply(IReadOnlyDictionary<string, float> values, bool late)
        {
            if (!late && animator && animator.runtimeAnimatorController == controller)
            {
                vrcft?.Apply(values);
                if (userEyeTracking.HasValue)
                    SetTracking(userEyeTracking.Value, TrackingInputs.Eyes(values), ref previousEyeTracking);
                if (userFaceTracking.HasValue)
                    SetTracking(userFaceTracking.Value, TrackingInputs.Face(values), ref previousFaceTracking);
            }
            driven = true;
            if (late)
            {
                leftEye?.Apply(values);
                rightEye?.Apply(values);
            }
            foreach (var b in bindings)
            {
                if (late != b.IsShape) continue;
                Write(b, b.Rule.Evaluate(values));
            }
        }

        private void SetTracking(int id, bool available, ref bool? original)
        {
            if (!original.HasValue) original = animator.GetBool(id);
            animator.SetBool(id, available || original.Value);
        }

        public void Reset()
        {
            if (!driven) return;
            driven = false;
            vrcft?.Reset(animator && animator.runtimeAnimatorController == controller);
            if (previousEyeTracking.HasValue && animator && animator.runtimeAnimatorController == controller)
                animator.SetBool(userEyeTracking.Value, previousEyeTracking.Value);
            previousEyeTracking = null;
            if (previousFaceTracking.HasValue && animator && animator.runtimeAnimatorController == controller)
                animator.SetBool(userFaceTracking.Value, previousFaceTracking.Value);
            previousFaceTracking = null;
            leftEye?.Reset();
            rightEye?.Reset();
            foreach (var b in bindings) Write(b, b.Rule.Neutral());
        }

        private void Write(Binding b, float value)
        {
            if (!b.IsShape)
            {
                if (animator && animator.runtimeAnimatorController == controller) animator.SetFloat(b.Id, value);
            }
            else if (b.Renderer && b.Mesh && b.Renderer.sharedMesh == b.Mesh)
            {
                float weight = 100f * value;
                b.Renderer.SetBlendShapeWeight(b.Id, float.IsInfinity(weight) ? 0f : weight);
            }
        }
    }

    // Bind the declared external inputs once. FX owns decoder outputs and smoothing.
    internal sealed class VrcftDriver
    {
        private sealed class Output
        {
            internal int Id;
            internal bool Bool;
            internal FaceParameter Input;
            internal float Previous;

            internal void Write(Animator animator, float value)
            {
                if (Bool) animator.SetBool(Id, value != 0);
                else animator.SetFloat(Id, value);
            }
        }

        private sealed class ExpressionGroup
        {
            internal string Key;
            internal readonly List<Output> Outputs = new List<Output>();
        }

        private readonly Animator animator;
        private readonly List<ExpressionGroup> groups = new List<ExpressionGroup>();
        private readonly Vrcft.PupilRange pupils = new Vrcft.PupilRange();
        private bool driving;

        internal VrcftDriver(Animator animator, AnimatorControllerParameter[] parameters, FaceParameter[] inputs)
        {
            this.animator = animator;
            var targets = parameters.ToDictionary(p => p.name, StringComparer.Ordinal);
            var expressions = new Dictionary<string, ExpressionGroup>(StringComparer.Ordinal);
            void Bind(AnimatorControllerParameter target, string key, FaceParameter input)
            {
                if (!expressions.TryGetValue(key, out var group))
                {
                    group = new ExpressionGroup { Key = key };
                    expressions.Add(key, group);
                    groups.Add(group);
                }
                group.Outputs.Add(new Output { Id = target.nameHash, Input = input,
                    Bool = target.type == AnimatorControllerParameterType.Bool });
            }
            if (targets.TryGetValue("IsLocal", out var local) && local.type == AnimatorControllerParameterType.Bool)
                Bind(local, "IsLocal", null);
            foreach (var input in inputs)
            {
                if (!targets.TryGetValue(input.name, out var target))
                    throw new ArgumentException("Missing VRCFT input: " + input.name);
                if (target.type != AnimatorControllerParameterType.Float &&
                    !(target.type == AnimatorControllerParameterType.Bool && input.type == "Bool"))
                    throw new ArgumentException("Incompatible VRCFT input: " + input.name);
                Bind(target, input.Key, input);
            }
        }

        internal void Apply(IReadOnlyDictionary<string, float> values)
        {
            foreach (var group in groups)
            {
                float value;
                switch (group.Key)
                {
                    case "IsLocal": value = 1; break;
                    case "EyeTrackingActive": value = TrackingInputs.Eyes(values) ? 1 : 0; break;
                    case "LipTrackingActive":
                    case "ExpressionTrackingActive": value = TrackingInputs.Face(values) ? 1 : 0; break;
                    default: value = Vrcft.Evaluate(group.Key, values, pupils); break;
                }
                if (float.IsNaN(value) || float.IsInfinity(value)) value = 0;
                foreach (var output in group.Outputs)
                {
                    if (!driving)
                        output.Previous = output.Bool ? (animator.GetBool(output.Id) ? 1 : 0) : animator.GetFloat(output.Id);
                    var input = output.Input;
                    output.Write(animator, input?.Group == null ? value :
                        Vrcft.Encode(value, input.Bit, input.Group.Mask, input.Group.Signed));
                }
            }
            driving = true;
        }

        internal void Reset(bool sameController)
        {
            if (!driving) return;
            driving = false;
            pupils.Reset();
            if (!sameController) return;
            foreach (var group in groups)
                foreach (var output in group.Outputs)
                    output.Write(animator, output.Previous);
        }
    }
}
