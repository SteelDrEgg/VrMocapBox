#if VMB_VRC
using System;
using System.Collections.Generic;
using UnityEditor.Animations;
using UnityEngine;
using Descriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;

namespace VrMocapBox.Integrations
{
    internal static class FaceAnalysis
    {
        // Settings belong to the source component. All avatar data must come
        // from the same copy that will be staged, after any NDMF processing.
        internal static FaceProfile Analyze(GameObject root, VmbFaceTracking source, DescriptorSnapshot snapshot)
        {
            var descriptor = root.GetComponent<Descriptor>();
            if (!descriptor) throw new InvalidOperationException("Missing VRChat Avatar Descriptor.");
            var mode = source.Mode;
            if (mode == FaceTrackingMode.Auto)
                mode = descriptor.enableFaceTracking ? FaceTrackingMode.Native : FaceTrackingMode.VRCFT;
            if (mode == FaceTrackingMode.VRCFT) return Collect(descriptor, snapshot);
            if (mode != FaceTrackingMode.Native) throw new InvalidOperationException("Unknown face tracking mode.");
            var error = DescriptorSnapshot.Diagnose(descriptor);
            if (error != null) throw new InvalidOperationException(error);
            snapshot.Capture(descriptor);
            snapshot.ResolvePaths(root);
            var profile = snapshot.Bind(root, source.IncludeInactiveMeshes);
            if (profile.TargetCount == 0) throw new InvalidOperationException(DescriptorSnapshot.InvalidMappings);
            profile.Validate();
            return profile;
        }

        private static FaceProfile Collect(Descriptor descriptor, DescriptorSnapshot snapshot)
        {
            var inputs = new List<FaceParameter>();
            var declarations = new List<FaceParameter>();
            int direct = 0, binary = 0, switches = 0;
            bool gaze = false;
            var parameters = descriptor.expressionParameters;
            // Local-only declarations are just as important as networked ones.
            // An FX float with no declaration may be a binary decoder output.
            if (!parameters || parameters.parameters == null)
                throw new InvalidOperationException("Missing Expression Parameters for VRCFT.");
            foreach (var p in parameters.parameters)
            {
                if (string.IsNullOrWhiteSpace(p?.name)) continue;
                var declaration = new FaceParameter { name = p.name, type = p.valueType.ToString(), defaultValue = p.defaultValue };
                if (!Vrcft.TryParse(p.name, out string key, out int bit))
                {
                    if (p.name.StartsWith("v2/", StringComparison.Ordinal) || p.name.Contains("/v2/"))
                        snapshot.Warn("Skipped unsupported VRCFT parameter: " + p.name);
                    else declarations.Add(declaration);
                    continue;
                }
                if (Vrcft.IsSwitch(key))
                {
                    switches++;
                    snapshot.Info($"{p.name} ({p.valueType}) default: {p.defaultValue}");
                }
                else if (bit == 0) direct++;
                else binary++;
                if (key == "EyeX" || key == "EyeY" || key == "EyeLeftX" || key == "EyeRightX" ||
                    key == "EyeLeftY" || key == "EyeRightY") gaze = true;
                inputs.Add(declaration);
                declarations.Add(declaration);
            }
            if (direct + binary == 0)
                throw new InvalidOperationException("No supported VRCFT v2 inputs in the avatar's Expression Parameters.");
            var profile = new FaceProfile { version = FaceProfile.CurrentVersion, mode = "vrcft", parameters = inputs.ToArray() };
            snapshot.BindVrcftEyes(descriptor, profile, gaze);
            profile.Validate();
            snapshot.TrackingDefaults = VrcftTargets.Plan(Controllers(descriptor), profile, declarations,
                snapshot.Info, snapshot.Warn);
            var eyes = profile.eyeBones != null ? "on" : profile.optionalEyeBones != null ? "optional" : "off";
            snapshot.Summary($"VRCFT · {direct} direct, {binary} binary inputs, {switches} switches, eyes={eyes}");
            return profile;
        }

        private static IEnumerable<AnimatorController> Controllers(Descriptor descriptor)
        {
            if (descriptor.baseAnimationLayers == null) yield break;
            // Match the worker's parameter merge order, including FX defaults
            // taking precedence when both controllers declare a parameter.
            foreach (var type in new[] { Descriptor.AnimLayerType.FX, Descriptor.AnimLayerType.Additive })
            foreach (var layer in descriptor.baseAnimationLayers)
            {
                if (layer.isDefault || layer.type != type) continue;
                var controller = layer.animatorController;
                while (controller is AnimatorOverrideController wrapper) controller = wrapper.runtimeAnimatorController;
                if (controller is AnimatorController fx) yield return fx;
                break;
            }
        }
    }
}
#endif
