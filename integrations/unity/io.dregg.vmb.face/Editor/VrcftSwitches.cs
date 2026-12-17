#if VMB_VRC
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using VRC.SDK3.Avatars.Components;
using VRC.SDKBase;

namespace VrMocapBox.Integrations
{
    // Warudo cannot run VRChat StateMachineBehaviours. A pair of empty states
    // that exclusively sets an internal float to 0/1 can use constant curves.
    // The original transitions still decide when to switch, including hysteresis.
    internal static class VrcftSwitches
    {
        internal static void Bake(AnimatorController fx, VRCAvatarDescriptor descriptor, string dir)
        {
            if (!fx || !Owned(fx, dir)) return;
            var declared = new HashSet<string>(descriptor.expressionParameters.parameters
                .Where(p => p != null && !string.IsNullOrEmpty(p.name)).Select(p => p.name), StringComparer.Ordinal);
            var inputs = declared.Where(p => Vrcft.TryParse(p, out var key, out int bit) &&
                bit == 0 && !Vrcft.IsSwitch(key)).ToArray();
            if (inputs.Length == 0) return;
            var drivers = fx.GetBehaviours<VRCAvatarParameterDriver>();
            foreach (var layer in fx.layers)
            {
                var machine = layer.stateMachine;
                if (!machine || layer.syncedLayerIndex >= 0 || layer.defaultWeight != 1 || layer.avatarMask ||
                    layer.blendingMode != AnimatorLayerBlendingMode.Override || machine.stateMachines.Length != 0 ||
                    machine.anyStateTransitions.Length != 0 || machine.entryTransitions.Length != 0) continue;
                var states = machine.states.Select(s => s.state).ToArray();
                if (states.Any(s => !s || s.motion || !Owned(s, dir) ||
                    s.transitions.Any(t => !t || t.duration != 0 || t.hasExitTime))) continue;
                var pair = states.Where(s => s.behaviours.Length != 0).ToArray();
                if (pair.Length != 2 || !Set(pair[0], out var first) || !Set(pair[1], out var second) ||
                    first.name != second.name || first.value == second.value || declared.Contains(first.name)) continue;
                var name = first.name;
                var on = first.value == 1 ? pair[0] : pair[1];
                var off = first.value == 0 ? pair[0] : pair[1];
                var target = fx.parameters.FirstOrDefault(p => p.name == name);
                if (target == null || target.type != AnimatorControllerParameterType.Float || target.defaultFloat != 0 ||
                    on.transitions.Length != 1 || on.transitions[0].destinationState != off ||
                    !off.transitions.Any(t => t.destinationState == on) ||
                    drivers.Count(d => d && d.parameters != null && d.parameters.Any(p => p.name == name)) != 2) continue;
                // Require an actual declared face input, or its smoothed proxy,
                // on the enabling transition. Leave unrelated menu logic alone.
                if (!off.transitions.Where(t => t.destinationState == on).SelectMany(t => t.conditions)
                    .Any(c => c.parameter != null && inputs.Any(p => c.parameter == p ||
                        c.parameter.EndsWith("/" + p, StringComparison.Ordinal)))) continue;
                if (fx.animationClips.Any(clip => clip && AnimationUtility.GetCurveBindings(clip)
                    .Any(b => b.type == typeof(Animator) && b.propertyName == name))) continue;
                Write(off, name, 0, dir);
                Write(on, name, 1, dir);
                Debug.Log($"[VMB] Baked Parameter Driver switch: {layer.name} / {name}");
            }
        }

        private static bool Owned(UnityEngine.Object obj, string dir) =>
            AssetDatabase.GetAssetPath(obj).StartsWith(dir + "/", StringComparison.Ordinal);

        private static bool Set(AnimatorState state, out VRC_AvatarParameterDriver.Parameter parameter)
        {
            parameter = null;
            if (state.behaviours.Length != 1 || !(state.behaviours[0] is VRCAvatarParameterDriver driver) ||
                driver.parameters == null || driver.parameters.Count != 1) return false;
            parameter = driver.parameters[0];
            return parameter.type == VRC_AvatarParameterDriver.ChangeType.Set && (parameter.value == 0 || parameter.value == 1);
        }

        private static void Write(AnimatorState state, string name, int value, string dir)
        {
            var clip = new AnimationClip { name = state.name };
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve("", typeof(Animator), name),
                AnimationCurve.Constant(0, 1f / 60, value));
            AssetDatabase.CreateAsset(clip, AssetDatabase.GenerateUniqueAssetPath(dir + "/VmbSwitch.anim"));
            state.motion = clip;
            EditorUtility.SetDirty(state);
        }
    }
}
#endif
