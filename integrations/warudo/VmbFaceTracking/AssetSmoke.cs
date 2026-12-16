namespace VrMocapBox.Integrations
{
    using System;
    using System.Linq;
    using System.IO;
    using System.Net;
    using System.Net.Sockets;
    using Newtonsoft.Json;
    using UnityEngine;
    using Warudo.Core;
    using Warudo.Core.Graphs;
    using Warudo.Core.Scenes;
    using Warudo.Core.Serializations;
    using Warudo.Plugins.Core.Assets.Character;

    public partial class VmbFaceTrackingPlugin
    {
        private float cleanupAt;
        private bool pending;
        private Graph probe;
        private Node node;
        private float deadline;
        private int port;

        protected override void OnCreate()
        {
            base.OnCreate();
            Debug.Log("[VMB] Loaded");
            pending = true;
        }

        public override void OnUpdate()
        {
            base.OnUpdate();
            if (cleanupAt > 0 && Time.realtimeSinceStartup >= cleanupAt)
            {
                cleanupAt = 0;
                StopAssetTest();
                foreach (var asset in Context.OpenedScene.GetAssets<VmbFaceTrackingAsset>())
                    Debug.Log($"[VMB] After reload: {asset.Status}, {asset.Binding}, profile={asset.Profile}, target={asset.Target?.Source}");
            }
            if (!pending && probe == null) return;

            // Run after registration, outside the user's scene.
            try
            {
                if (pending)
                {
                    pending = false;
                    RunAssetTest();
                    var count = Context.NodeTypeRegistry.GetRegisteredTypes().Values
                        .Count(meta => meta.Type.FullName == typeof(VmbProbeNode).FullName);
                    if (count != 1) throw new InvalidOperationException($"Found {count} probe registrations");

                    probe = new Graph();
                    node = (VmbProbeNode)probe.AddNode(VmbProbeNode.TypeId);
                    port = (int)node.GetDataOutputPort(nameof(VmbProbeNode.Port)).ComputedValue();
                    deadline = Time.realtimeSinceStartup + 2f;
                    using (var sender = new UdpClient())
                    {
                        sender.Send(new byte[] { 42 }, 1, new IPEndPoint(IPAddress.Loopback, port));
                    }
                }

                var received = true;
                CheckAssetPacket(ref received);
                if (!received || (int)node.GetDataOutputPort(nameof(VmbProbeNode.LastByte)).ComputedValue() != 42)
                {
                    if (Time.realtimeSinceStartup < deadline) return;
                    throw new TimeoutException("UDP probe failed");
                }

                StopProbe();
                // CharacterAsset starts asynchronous ragdoll setup on the next Unity frame.
                cleanupAt = Time.realtimeSinceStartup + 3f;
                using (var check = new UdpClient(new IPEndPoint(IPAddress.Loopback, port)))
                    Debug.Log($"[VMB] PASS registrations=1 UDP=42 rebound={port}");
            }
            catch (Exception error)
            {
                StopProbe();
                StopAssetTest();
                Debug.LogError($"[VMB] Probe failed: {error}");
            }
        }

        private void StopProbe()
        {
            probe?.Destroy();
            probe = null;
            node = null;
        }

        protected override void OnDestroy()
        {
            StopAssetTest();
            StopProbe();
            Debug.Log("[VMB] Unloaded");
            base.OnDestroy();
        }

        private Scene testScene;
        private VmbFaceTrackingAsset testAsset;
        private int testPort;

        private void RunAssetTest()
        {
            // Resolve the exported fixture against a loaded character without writing animation values.
            var exported = Path.Combine(Application.streamingAssetsPath, "VmbFaceTracking", "Salt_FT.json");
            var loaded = Context.OpenedScene.GetAssets<CharacterAsset>()
                .FirstOrDefault(x => x.Source != null && x.Source.EndsWith("/SaltAudit.warudo") && x.Animator);
            if (loaded != null && File.Exists(exported))
            {
                var profile = JsonConvert.DeserializeObject<FaceProfile>(File.ReadAllText(exported));
                profile.Validate();
                new FaceDriver(loaded.Animator, profile);
                Debug.Log($"[VMB] PASS exported profile v{profile.version}: {profile.rules.Length} targets, eyes={profile.eyeBones != null}");
            }
            if (Context.AssetTypeRegistry.GetRegisteredTypes().Values
                .Count(meta => meta.Type.FullName == typeof(VmbFaceTrackingAsset).FullName) != 1)
                throw new InvalidOperationException("Unexpected asset registration count");

            testScene = new Scene { Name = "VMB isolated test" };
            try
            {
                var character = testScene.AddAsset<CharacterAsset>();
                var asset = (VmbFaceTrackingAsset)testScene.AddAsset(VmbFaceTrackingAsset.TypeId);
                asset.SetDataInput(nameof(asset.Target), character);
                if (asset.Port != 39590) throw new Exception("Unexpected default port");
                using (var temporary = new UdpClient(new IPEndPoint(IPAddress.Any, 0)))
                    testPort = ((IPEndPoint)temporary.Client.LocalEndPoint).Port;
                asset.SetDataInput(nameof(asset.Port), testPort);
                asset.SetDataInput(nameof(asset.Profile), "EggSalt.json");
                asset.SetDataInput(nameof(asset.Listen), true);
                asset.Update();
                if (asset.BoundPort != testPort) throw new Exception("Wrong port");
                if (!asset.Active || testPort == 0) throw new Exception("Inactive probe");
                var source = Context.OpenedScene.GetAssets<CharacterAsset>()
                    .FirstOrDefault(x => x.Source != null && x.Source.EndsWith("/SaltAudit.warudo"))?.Source;
                character.Enabled = false;
                if (source != null) character.Source = source;
                string json;
                var path = Path.Combine(Application.temporaryCachePath, Path.GetRandomFileName());
                using (var file = new FileStream(path,
                    FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.DeleteOnClose))
                {
                    var bytes = System.Text.Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(testScene.Serialize(false)));
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush();
                    using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(input)) json = reader.ReadToEnd();
                }
                testScene.Destroy();

                testScene = new Scene();
                testScene.Deserialize(JsonConvert.DeserializeObject<SerializedScene>(json));
                var restored = (VmbFaceTrackingAsset)testScene.GetAsset(asset.Id);
                restored.Update();
                if (restored.Target == null || restored.Target == character ||
                    restored.Target != testScene.GetAsset(character.Id) ||
                    (source != null && restored.Target.Source != source) || restored.Profile != "EggSalt.json" || !restored.Listen || restored.Port != testPort || restored.BoundPort != testPort)
                    throw new Exception("Asset round trip failed");

                restored.SetDataInput(nameof(restored.Listen), false);
                restored.Update();
                using (new UdpClient(new IPEndPoint(IPAddress.Loopback, testPort))) { }
                restored.SetDataInput(nameof(restored.Listen), true);
                restored.Update();
                if (!restored.Active || restored.BoundPort != testPort) throw new Exception("Restart failed");
                testAsset = restored;
                using (var sender = new UdpClient())
                {
                    var destination = new IPEndPoint(IPAddress.Loopback, testPort);
                    var val = System.Text.Encoding.ASCII.GetBytes("/VMB/Face/Val\0\0\0,sf\0EyeLeftX\0\0\0\0\0\0\0\0");
                    val[val.Length-4] = 0xbf; // -0.5, network byte order
                    var end = System.Text.Encoding.ASCII.GetBytes("/VMB/Face/End\0\0\0,i\0\0\0\0\0\0");
                    sender.Send(val, val.Length, destination);
                    sender.Send(end, end.Length, destination);
                }
            }
            catch
            {
                StopAssetTest();
                throw;
            }
        }

        private void CheckAssetPacket(ref bool received)
        {
            testAsset.Update();
            received = testAsset.Stream.Values.TryGetValue("EyeLeftX", out float x) && x == -0.5f;
            if (!received) return;
            var target = testAsset.Target;
            if (target.Source != null && target.Source.EndsWith("/SaltAudit.warudo"))
            {
                if (!target.Animator) { received = false; return; }
                var animator = target.Animator;
                var body = animator.transform.Find("Body").GetComponent<SkinnedMeshRenderer>();
                int key = body.sharedMesh.GetBlendShapeIndex("FT_JawLeft");
                var data = new System.Collections.Generic.Dictionary<string, float>
                    { ["JawOpen"] = 0.6f, ["JawLeft"] = 0.4f, ["EyeClosedLeft"] = 1f };
                var rules = JsonConvert.DeserializeObject<FaceProfile>(File.ReadAllText(
                    Path.Combine(Application.streamingAssetsPath, "VmbFaceTracking", "EggSalt.json")));
                var driver = new FaceDriver(animator, rules);
                driver.Apply(data, false);
                body.SetBlendShapeWeight(key, 10f);
                driver.Apply(data, true);
                if (!Mathf.Approximately(body.GetBlendShapeWeight(key), 40) ||
                    !Mathf.Approximately(animator.GetFloat("FT/v2/JawOpen"), 0.6f))
                    throw new Exception("Driver readback failed");
                driver.Reset();
                if (body.GetBlendShapeWeight(key) != 0 || animator.GetFloat("FT/v2/EyeLidLeft") != 0.75f)
                    throw new Exception("Driver reset failed");
                // Feed a second packet to the real asset, then detach and rebind its target.
                var val = System.Text.Encoding.ASCII.GetBytes("/VMB/Face/Val\0\0\0,sf\0JawOpen\0?\0\0\0");
                var end = System.Text.Encoding.ASCII.GetBytes("/VMB/Face/End\0\0\0,i\0\0\0\0\0\u0001");
                testAsset.Stream.Read(val, val.Length, Time.realtimeSinceStartup);
                testAsset.Stream.Read(end, end.Length, Time.realtimeSinceStartup);
                testAsset.PostUpdate();
                if (animator.GetFloat("FT/v2/JawOpen") != 0.5f) throw new Exception("Asset write failed");
                testAsset.SetDataInput(nameof(testAsset.Target), null);
                testAsset.Update();
                if (animator.GetFloat("FT/v2/JawOpen") != 0f) throw new Exception("Detach failed");
                testAsset.SetDataInput(nameof(testAsset.Target), target);
                testAsset.Update();
                testAsset.PostUpdate();
                if (animator.GetFloat("FT/v2/JawOpen") != 0.5f) throw new Exception("Rebind failed");
                testAsset.SetDataInput(nameof(testAsset.Listen), false);
                testAsset.Update();
                Debug.Log("[VMB] Disk model PASS animator, mesh, competing write, reset, detach, rebind");
            }
            Debug.Log($"[VMB] Asset PASS registrations=1 disk scene, character={testAsset.Target.Source}, toggle, UDP=-0.5 port={testPort}");
        }

        private void StopAssetTest()
        {
            if (testScene == null) return;
            testScene.Destroy();
            testScene = null;
            testAsset = null;
            if (testPort == 0) return;
            using (new UdpClient(new IPEndPoint(IPAddress.Loopback, testPort)))
                Debug.Log($"[VMB] Asset destroyed, rebound={testPort}");
        }
    }
}
