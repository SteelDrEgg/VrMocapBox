using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;
using Descriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;
using Parameters = VRC.SDK3.Avatars.ScriptableObjects.VRCExpressionParameters;
using ParamType = UnityEngine.AnimatorControllerParameterType;

namespace VrMocapBox.Integrations
{
    // Copy into the package's Editor directory in a disposable project to run with -executeMethod.
    internal static class ProfileSmoke
    {
        public static void Run()
        {
            var root = new GameObject("Fixture");
            var mesh = new Mesh { vertices = new[] { Vector3.zero } };
            try
            {
                mesh.AddBlendShapeFrame("Open", 100, new[] { Vector3.one }, null, null);
                var d = root.AddComponent<Descriptor>();
                d.useAllTrackingKeys = true;
                d.enableEyeLook = false;
                d.faceTrackingMeshes = new List<SkinnedMeshRenderer>();
                foreach (var name in new[] { "Left", "Right" })
                {
                    var obj = new GameObject(name);
                    obj.transform.SetParent(root.transform);
                    var renderer = obj.AddComponent<SkinnedMeshRenderer>();
                    renderer.sharedMesh = mesh;
                    d.faceTrackingMeshes.Add(renderer);
                }
                int key = (int)Descriptor.FaceTrackingKey.JawOpen;
                var names = new string[key + 1];
                names[key] = "Open";
                names[0] = "Missing";
                var weights = Enumerable.Repeat(1f, names.Length).ToArray();
                weights[key] = .5f;
                d.faceTrackingBlendshapesSetList = new List<Descriptor.FaceTrackingBlendshapesSet> {
                    new Descriptor.FaceTrackingBlendshapesSet { setName = "fixture", setWeight = .4f,
                        faceTrackingBlendshapeNames = names, faceTrackingBlendshapeMultipliers = weights }
                };
                d.faceTrackingParameterBehaviors = new List<Descriptor.FaceTrackingParameterBehavior> {
                    new Descriptor.FaceTrackingParameterBehavior {
                        targetMode = Descriptor.ParameterBehaviorTargetMode.ForwardToAnimator,
                        outputParameterName = "NoFloat", inputTrackingKeys = new[] { key }
                    },
                    new Descriptor.FaceTrackingParameterBehavior {
                        targetMode = Descriptor.ParameterBehaviorTargetMode.ApplyBlendSetWeight,
                        targetBlendSetName = "unknown", inputTrackingKeys = new[] { key }
                    }
                };
                var preview = new DescriptorSnapshot { Preview = true };
                preview.Capture(d);
                preview.ResolvePaths(root);
                preview.Bind(root, false);
                if (preview.Report.Contains("Missing Animator float") || !preview.Warnings.Any(x => x.Contains("Missing set")))
                    throw new Exception(preview.Report);
                var snapshot = new DescriptorSnapshot();
                snapshot.Capture(d);
                snapshot.ResolvePaths(root);
                var profile = snapshot.Bind(root, false);
                profile.Validate();
                var values = new Dictionary<string, float> { ["JawOpen"] = .75f };
                if (profile.rules.Length != 2 || profile.rules.Any(r => Mathf.Abs(r.Evaluate(values) - .15f) > .00001f)
                    || !snapshot.Report.Contains("Missing shape") || !snapshot.Report.Contains("Missing Animator float")
                    || !snapshot.Report.Contains("Missing set"))
                    throw new Exception(snapshot.Report);
                var sets = d.faceTrackingBlendshapesSetList;
                sets[0].setWeight = .6f;
                sets.Add(new Descriptor.FaceTrackingBlendshapesSet { setName = "second", setWeight = .7f,
                    faceTrackingBlendshapeNames = names });
                void Verify(float jaw, float expected)
                {
                    var s = new DescriptorSnapshot();
                    s.Capture(d);
                    s.ResolvePaths(root);
                    var json = ProfileJson.Serialize(s.Bind(root, false));
                    var result = Newtonsoft.Json.JsonConvert.DeserializeObject<FaceProfile>(json);
                    result.Validate();
                    values["JawOpen"] = jaw;
                    if (result.rules.Length != 2 || result.rules.Any(r => Mathf.Abs(r.Evaluate(values) - expected) > .00001f))
                        throw new Exception(s.Report + json);
                }
                Verify(1, .7f);
                sets.Reverse();
                Verify(1, .7f);
                sets[0].setWeight = 0;
                var behaviors = d.faceTrackingParameterBehaviors;
                behaviors[1].targetBlendSetName = "second";
                Verify(.5f, .25f);
                sets.Clear();
                behaviors.Clear();
                void Add(Descriptor.ParameterBehaviorTargetMode mode, string expression) =>
                    behaviors.Add(new Descriptor.FaceTrackingParameterBehavior { targetMode = mode,
                        targetBlendshapeName = "Open", combineMode = Descriptor.ParameterBehaviorCombineMode.Custom,
                        customExpression = expression });
                Add(Descriptor.ParameterBehaviorTargetMode.ApplyToBlendshape, "JawOpen");
                Add(Descriptor.ParameterBehaviorTargetMode.LimitBlendshapeMin, "0.2");
                Add(Descriptor.ParameterBehaviorTargetMode.LimitBlendshapeMax, "0.8");
                Verify(0, .2f);
                Verify(1, .8f);
                Verify(.5f, .5f);
                behaviors.Clear();
                names[0] = "Open";
                names[key] = null;
                sets.Add(new Descriptor.FaceTrackingBlendshapesSet { setName = "eyes", setWeight = 1,
                    faceTrackingBlendshapeNames = names });
                d.enableEyeLook = true;
                foreach (var mode in new[] { Descriptor.CustomEyeLookSettings.EyeGazeMode.BoneRotation,
                    Descriptor.CustomEyeLookSettings.EyeGazeMode.Both, Descriptor.CustomEyeLookSettings.EyeGazeMode.FaceTracking })
                {
                    var eye = d.customEyeLookSettings;
                    eye.eyeGazeMode = mode;
                    d.customEyeLookSettings = eye;
                    var s = new DescriptorSnapshot();
                    s.Capture(d);
                    s.ResolvePaths(root);
                    var bound = s.Bind(root, false);
                    bool mapping = mode != Descriptor.CustomEyeLookSettings.EyeGazeMode.BoneRotation;
                    if (bound.rules.Length != (mapping ? 2 : 0) || !s.Report.Contains("Skipped eye bones"))
                        throw new Exception(mode + " " + s.Report);
                }
                Debug.Log("[VMB] Multi-mesh fixture passed: " + snapshot.Report);
                CheckVrcft(root, d);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        private static void CheckVrcft(GameObject root, Descriptor d)
        {
            var component = root.AddComponent<VmbFaceTracking>();
            var expressions = ScriptableObject.CreateInstance<Parameters>();
            var fx = new AnimatorController();
            var additive = new AnimatorController();
            AnimatorController worker = null;
            var path = AssetDatabase.GenerateUniqueAssetPath("Assets/VmbProfileSmoke.controller");
            try
            {
                const string jaw = "Avatar/FT/v2/JawOpen", menu = "Menu/Enable";
                Parameters.Parameter Bool(string name, float value = 0) => new Parameters.Parameter {
                    name = name, valueType = Parameters.ValueType.Bool, networkSynced = true, defaultValue = value };
                expressions.parameters = new[] {
                    new Parameters.Parameter { name = jaw, valueType = Parameters.ValueType.Float, networkSynced = false },
                    Bool("v2/JawX1"), Bool("v2/JawX2"), Bool("v2/JawXNegative"), Bool("EyeTrackingActive"),
                    Bool(menu, 1), Bool("Drive/FT/v2/JawOpen")
                };
                AnimatorControllerParameter Target(string name, ParamType type = ParamType.Float) =>
                    new AnimatorControllerParameter { name = name, type = type };
                fx.parameters = new[] {
                    Target("v2/JawX1"), Target("v2/JawX2"), Target("v2/JawXNegative", ParamType.Bool),
                    Target("v2/JawX"), Target("EyeTrackingActive"), Target(menu), Target("Drive/FT/v2/JawOpen")
                };
                additive.parameters = new[] { Target(jaw) };
                d.expressionParameters = expressions;
                d.baseAnimationLayers = new[] {
                    new Descriptor.CustomAnimLayer { type = Descriptor.AnimLayerType.FX, animatorController = fx },
                    new Descriptor.CustomAnimLayer { type = Descriptor.AnimLayerType.Additive, animatorController = additive }
                };
                d.enableEyeLook = false;
                d.enableFaceTracking = false;
                FaceProfile Analyze() => FaceAnalysis.Analyze(root, component, new DescriptorSnapshot { Preview = true });
                void Reject(Action action, string error)
                {
                    try { action(); }
                    catch (InvalidOperationException e) when (e.Message.Contains(error)) { return; }
                    throw new Exception("Expected rejection: " + error);
                }
                var snapshot = new DescriptorSnapshot { Preview = true };
                var profile = FaceAnalysis.Analyze(root, component, snapshot);
                if (!profile.IsVrcft || !profile.parameters.Select(p => p.name).SequenceEqual(
                    expressions.parameters.Take(5).Select(p => p.name)) || snapshot.TrackingDefaults.Single().name != menu)
                    throw new Exception("Incorrect VRCFT input selection: " + snapshot.Report);
                worker = AnimatorController.CreateAnimatorControllerAtPath(path);
                worker.parameters = fx.parameters.Concat(additive.parameters).ToArray();
                VrcftTargets.Validate(worker, profile, Debug.Log, snapshot.TrackingDefaults);
                if (worker.parameters.Single(p => p.name == menu).defaultFloat != 1 ||
                    fx.parameters.Single(p => p.name == menu).defaultFloat != 0)
                    throw new Exception("Expression default was not isolated to the exported copy.");
                worker.AddParameter("IsLocal", ParamType.Bool);
                worker.AddParameter("TrackingType", ParamType.Int);
                FaceParameter[] Defaults() => VrcftTargets.Plan(new[] { worker }, profile,
                    Array.Empty<FaceParameter>(), Debug.Log, Debug.LogWarning);
                if (Defaults().Single().name != "IsLocal") throw new Exception("Unexpected built-in defaults");
                var machine = worker.layers[0].stateMachine;
                machine.AddState("Running").AddTransition(machine.AddState("Init"))
                    .AddCondition(AnimatorConditionMode.Equals, 0, "TrackingType");
                VrcftTargets.Validate(worker, profile, Debug.Log, Defaults());
                if (!worker.parameters.Single(p => p.name == "IsLocal").defaultBool ||
                    worker.parameters.Single(p => p.name == "TrackingType").defaultInt != 3 || Defaults().Length != 0)
                    throw new Exception("Local Humanoid initialization mismatch");
                Reject(() => VrcftTargets.Validate(fx, profile, Debug.Log), jaw);
                additive.parameters = new[] { Target(jaw, ParamType.Bool) };
                Reject(() => Analyze(), "type mismatch");
                additive.parameters = new[] { Target(jaw), Target(menu, ParamType.Bool) };
                Reject(() => Analyze(), "type conflict");
                additive.parameters = new[] { Target(jaw) };
                component.Mode = FaceTrackingMode.Native;
                Reject(() => Analyze(), "Native face tracking");
                component.Mode = FaceTrackingMode.Auto;
                d.enableFaceTracking = true;
                if (Analyze().IsVrcft) throw new Exception("Auto ignored valid native mappings.");
                d.faceTrackingBlendshapesSetList.Clear();
                Reject(() => Analyze(), DescriptorSnapshot.InvalidMappings);
                component.Mode = FaceTrackingMode.VRCFT;
                if (!Analyze().IsVrcft) throw new Exception("Explicit VRCFT mode ignored.");
                Debug.Log("[VMB] VRCFT fixture passed: " + snapshot.Report);
            }
            finally
            {
                if (worker) AssetDatabase.DeleteAsset(path);
                UnityEngine.Object.DestroyImmediate(fx);
                UnityEngine.Object.DestroyImmediate(additive);
                UnityEngine.Object.DestroyImmediate(expressions);
            }
        }
    }
}
