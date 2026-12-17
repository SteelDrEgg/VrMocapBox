using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using ParameterType = UnityEngine.AnimatorControllerParameterType;
using Targets = System.Collections.Generic.Dictionary<string, UnityEngine.AnimatorControllerParameter>;

namespace VrMocapBox.Integrations
{
    // Shared between the avatar project and the SDK worker, which has no VRChat SDK.
    internal static class VrcftTargets
    {
        // VRChat initializes parameters from Expression Parameters. Stage only
        // differences for the SDK project. Menu controls never enter the profile.
        internal static FaceParameter[] Plan(IEnumerable<AnimatorController> controllers, FaceProfile profile,
            IEnumerable<FaceParameter> declarations, Action<string> info, Action<string> warn)
        {
            var targets = new Targets(StringComparer.Ordinal);
            foreach (var controller in controllers) Add(targets, controller.parameters);
            Check(targets, profile, warn);
            var changes = new List<FaceParameter>();
            foreach (var p in declarations)
            {
                if (p.name == "IsLocal" || p.name == "TrackingType") continue;
                if (!targets.TryGetValue(p.name, out var target) || !Compatible(p, target)) continue;
                float value = target.type == ParameterType.Float ? target.defaultFloat :
                    target.type == ParameterType.Int ? target.defaultInt : target.defaultBool ? 1 : 0;
                if (value == p.defaultValue) continue;
                info($"Export copy default: {p.name} {value} → {p.defaultValue} (Expression {p.type})");
                changes.Add(p);
            }
            // Warudo has no remote avatar or IK initialization step. Returning to
            // Remote on disconnect can decode uninitialized network bits (e.g. a
            // full lip funnel). Keep the exported local avatar local at rest.
            if (targets.TryGetValue("IsLocal", out var local) && local.type == ParameterType.Bool)
            {
                if (!local.defaultBool)
                {
                    info("Export copy default: IsLocal → true (local avatar)");
                    changes.Add(new FaceParameter { name = "IsLocal", type = "Bool", defaultValue = 1 });
                }
                // VRChat desktop Humanoid = 3. Only initialize controllers that
                // branch on the uninitialized value. Never override it per frame.
                if (targets.TryGetValue("TrackingType", out var tracking) && tracking.type == ParameterType.Int &&
                    tracking.defaultInt == 0 && UsesInitializationGate(controllers))
                {
                    info("Export copy default: TrackingType → 3 (desktop Humanoid)");
                    changes.Add(new FaceParameter { name = "TrackingType", type = "Int", defaultValue = 3 });
                }
            }
            return changes.ToArray();
        }

        private static bool UsesInitializationGate(IEnumerable<AnimatorController> controllers)
        {
            var visited = new HashSet<AnimatorStateMachine>();
            bool Gate(AnimatorTransitionBase transition)
            {
                if (!transition) return false;
                foreach (var condition in transition.conditions)
                    if (condition.parameter == "TrackingType" && condition.threshold == 0 &&
                        (condition.mode == AnimatorConditionMode.Equals || condition.mode == AnimatorConditionMode.NotEqual))
                        return true;
                return false;
            }
            bool Gated(AnimatorStateMachine machine)
            {
                if (!machine || !visited.Add(machine)) return false;
                foreach (var transition in machine.anyStateTransitions) if (Gate(transition)) return true;
                foreach (var transition in machine.entryTransitions) if (Gate(transition)) return true;
                foreach (var state in machine.states)
                    if (state.state)
                        foreach (var transition in state.state.transitions) if (Gate(transition)) return true;
                foreach (var child in machine.stateMachines)
                    if (Gated(child.stateMachine)) return true;
                return false;
            }
            foreach (var controller in controllers)
            foreach (var layer in controller.layers)
                if (Gated(layer.stateMachine)) return true;
            return false;
        }

        // Called only on the worker's transferred or merged controller.
        internal static void Validate(AnimatorController controller, FaceProfile profile, Action<string> warn,
            FaceParameter[] defaults = null)
        {
            if (!controller) throw new InvalidOperationException("VRCFT requires an FX or Additive Animator Controller.");
            var parameters = controller.parameters;
            var targets = new Targets(StringComparer.Ordinal);
            Add(targets, parameters);
            Check(targets, profile, warn);
            if (defaults == null || defaults.Length == 0) return;
            foreach (var p in defaults)
            {
                if (!targets.TryGetValue(p.name, out var target) || !Compatible(p, target))
                    throw new InvalidOperationException("Invalid Expression default for " + p.name);
                if (target.type == ParameterType.Float) target.defaultFloat = p.defaultValue;
                else if (target.type == ParameterType.Bool) target.defaultBool = p.defaultValue == 1;
                else target.defaultInt = (int)p.defaultValue;
                warn($"Applied export default: {p.name} = {p.defaultValue}");
            }
            controller.parameters = parameters;
            EditorUtility.SetDirty(controller);
            AssetDatabase.SaveAssetIfDirty(controller);
        }

        private static bool Compatible(FaceParameter p, AnimatorControllerParameter target)
        {
            if (p.name == "IsLocal") return p.type == "Bool" && target.type == ParameterType.Bool && p.defaultValue == 1;
            if (p.name == "TrackingType") return p.type == "Int" && target.type == ParameterType.Int &&
                target.defaultInt == 0 && p.defaultValue == 3;
            // Bool expression parameters often feed Float blend tree weights.
            if (p.type == "Bool") return (target.type == ParameterType.Bool || target.type == ParameterType.Float) &&
                (p.defaultValue == 0 || p.defaultValue == 1);
            if (p.type == "Int") return target.type == ParameterType.Int &&
                p.defaultValue >= 0 && p.defaultValue <= 255 && p.defaultValue == (int)p.defaultValue;
            return p.type == "Float" && target.type == ParameterType.Float &&
                !float.IsNaN(p.defaultValue) && !float.IsInfinity(p.defaultValue);
        }

        private static void Add(Targets targets, AnimatorControllerParameter[] parameters)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in parameters)
            {
                if (!names.Add(p.name))
                    throw new InvalidOperationException("Duplicate Animator parameter: " + p.name);
                if (targets.TryGetValue(p.name, out var other))
                {
                    if (other.type != p.type)
                        throw new InvalidOperationException("FX/Additive parameter type conflict: " + p.name);
                }
                else targets.Add(p.name, p);
            }
        }

        private static void Check(Targets targets, FaceProfile profile, Action<string> warn)
        {
            if (targets.TryGetValue("IsLocal", out var local) && local.type != ParameterType.Bool)
                warn("IsLocal must be an Animator Bool to select the local tracking path.");
            foreach (var input in profile.parameters)
            {
                if (!targets.TryGetValue(input.name, out var target))
                    throw new InvalidOperationException("Missing VRCFT Animator parameter: " + input.name);
                if (!Compatible(input, target))
                    throw new InvalidOperationException($"VRCFT parameter type mismatch: {input.name} " +
                        $"(Expression {input.type}, Animator {target.type}).");
            }
        }
    }
}
