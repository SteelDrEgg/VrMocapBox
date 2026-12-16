using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Descriptor = VRC.SDK3.Avatars.Components.VRCAvatarDescriptor;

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
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
                UnityEngine.Object.DestroyImmediate(mesh);
            }
        }
    }
}
