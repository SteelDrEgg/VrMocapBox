namespace VrMocapBox.Integrations
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Text;
    using Newtonsoft.Json;
    using UnityEngine;
    using Warudo.Core.Scenes;
    using Warudo.Core.Serializations;
    using Warudo.Plugins.Core.Assets.Character;

    // Playground diagnostic for WarudoMatrixSmoke output. All scene and network
    // operations are confined to a disposable scene and a private loopback sender.
    public partial class VmbFaceTrackingPlugin
    {
        private static readonly string[] Cases = { "Fermata", "Mustar", "Triturbo", "Plain", "Disabled", "NoComponent",
            "NativeHash", "NativeFermata", "NativeMustar", "Quest", "Legacy", "External" };
        private static readonly string[] Phases = { "neutral", "left", "mirror", "eyes", "mouth", "lost", "recover", "off" };
        private Scene scene;
        private CharacterAsset character;
        private CharacterAsset alternative;
        private VmbFaceTrackingAsset receiver;
        private UdpClient sender;
        private IPEndPoint port;
        private int index, phase, sequence;
        private float until, timeout;
        private bool restored;
        private string Sample => Cases[index];
        private Animator Animator => character.Animator;
        private readonly Dictionary<string, float> rest = new Dictionary<string, float>();
        private Quaternion restEye;

        public override void OnPreUpdate() { base.OnPreUpdate(); scene?.PreUpdate(); }
        public override void OnPostUpdate() { base.OnPostUpdate(); scene?.PostUpdate(); }
        public override void OnLateUpdate() { base.OnLateUpdate(); scene?.LateUpdate(); }
        public override void OnPostLateUpdate() { base.OnPostLateUpdate(); scene?.PostLateUpdate(); }

        public override void OnUpdate()
        {
            base.OnUpdate();
            if (index >= Cases.Length) return;
            try { Tick(); }
            catch (Exception e) { Debug.LogError("[VMB02] FAIL " + Sample + " " + e); Finish(); }
        }

        private void Tick()
        {
            float now = Time.realtimeSinceStartup;
            if (scene == null)
            {
                scene = new Scene { Name = "VMB private probe" };
                character = scene.AddAsset<CharacterAsset>();
                character.SetDataInput(nameof(character.Source), "character://data/Characters/Vmb02" + Sample + ".warudo", true);
                phase = -1;
                until = 0;
                timeout = now + 45;
                restored = false;
                rest.Clear();
                Debug.Log("[VMB02] Loading " + Sample);
            }
            scene.Update();
            if (alternative != null && alternative.Animator)
                foreach (var r in alternative.Animator.GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = true;
            if (now > timeout) throw new Exception("Timeout " + phase + " " + receiver?.Binding);
            if (!Animator) { until = 0; return; }
            if (phase < 0)
            {
                if (until == 0)
                {
                    Animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
                    foreach (var r in Animator.GetComponentsInChildren<Renderer>(true)) r.forceRenderingOff = true;
                    until = now + 3;
                }
                if (now < until) return;
                var json = VmbFaceTrackingAsset.ReadEmbedded(Animator.gameObject);
                var profile = json == null ? null : JsonConvert.DeserializeObject<FaceProfile>(json);
                profile?.Validate();
                var meshes = Animator.GetComponentsInChildren<SkinnedMeshRenderer>(true);
                if (receiver == null)
                    Debug.Log($"[VMB02] {Sample} human={Animator.isHuman} meshes={meshes.Length} " +
                        $"missingMesh={meshes.Count(m => !m.sharedMesh)} materials={meshes.Sum(m => m.sharedMaterials.Length)} " +
                        $"missingMaterials={meshes.Sum(m => m.sharedMaterials.Count(mat => !mat || !mat.shader))} " +
                        $"eyes={Eye != null} profile={profile?.version} targets={profile?.TargetCount}");
                if (Sample == "Plain" || Sample == "Disabled" || Sample == "NoComponent")
                {
                    if (json != null) throw new Exception("Unexpected carrier");
                    Finish();
                    return;
                }
                if ((Sample == "External") != (json == null)) throw new Exception("Unexpected profile source");
                if (receiver == null)
                {
                    receiver = (VmbFaceTrackingAsset)scene.AddAsset(VmbFaceTrackingAsset.TypeId);
                    using (var temp = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)))
                        port = (IPEndPoint)temp.Client.LocalEndPoint;
                    receiver.SetDataInput(nameof(receiver.Target), character);
                    receiver.SetDataInput(nameof(receiver.Profile), "EggSalt.json");
                    receiver.SetDataInput(nameof(receiver.Port), port.Port);
                    receiver.SetDataInput(nameof(receiver.Listen), true);
                    sender = new UdpClient();
                    until = now + 1;
                    return;
                }
                if (receiver.BoundPort != port.Port || receiver.Binding == null || !receiver.Binding.StartsWith("Ready:"))
                    throw new Exception("Binding failed: " + receiver.Binding);
                Debug.Log("[VMB02] " + Sample + " " + receiver.Binding);
                if (!restored && Sample == "Fermata")
                {
                    var serialized = JsonConvert.SerializeObject(scene.Serialize(false));
                    var a = receiver.Id;
                    var c = character.Id;
                    scene.Destroy();
                    scene = new Scene();
                    scene.Deserialize(JsonConvert.DeserializeObject<SerializedScene>(serialized));
                    receiver = (VmbFaceTrackingAsset)scene.GetAsset(a);
                    character = (CharacterAsset)scene.GetAsset(c);
                    if (receiver.Target != character || receiver.Profile != "EggSalt.json") throw new Exception("Reload mismatch");
                    until = 0;
                    restored = true;
                    timeout = now + 45;
                    return;
                }
                if (restored)
                {
                    alternative = scene.AddAsset<CharacterAsset>();
                    alternative.SetDataInput(nameof(alternative.Source), "character://data/Characters/Vmb02External.warudo", true);
                }
                phase = 0;
                until = now + 1;
            }
            if (now >= until)
            {
                Report();
                if (phase == 6 && restored) CheckRebind();
                if (++phase == Phases.Length) { Finish(); return; }
                until = now + 1.1f;
                receiver.SetDataInput(nameof(receiver.Mirror), phase == 2);
                receiver.SetDataInput(nameof(receiver.EyeBones), phase == 6 ? EyeBoneMode.On :
                    phase == 7 ? EyeBoneMode.Off : EyeBoneMode.Profile);
                if (phase == 7) receiver.SetDataInput(nameof(receiver.Listen), false);
            }
            if (phase == 5 || phase == 7) return;
            // Apply the documented user controls for legacy native fixtures only.
            if (Sample == "NativeHash" || Sample == "Legacy")
            {
                Animator.SetFloat("EyeTrackingActive", 1);
                Animator.SetFloat("LipTrackingActive", 1);
            }
            if (Sample == "NativeFermata")
            {
                Animator.SetFloat("Toggle/LipTracking", 1);
                Animator.SetFloat("FermataNative/GazeStrength", 1);
            }
            float strength = phase == 0 ? 0 : 1;
            if (phase != 4)
            {
                Value("EyeClosedLeft", strength);
                Value("EyeClosedRight", 0);
                Value("EyeLeftX", .5f * strength);
                Value("EyeRightX", .5f * strength);
                Value("EyeLeftY", .35f * strength);
                Value("EyeRightY", .35f * strength);
            }
            if (phase != 3)
            {
                Value("JawOpen", .8f * strength);
                if (Sample == "Mustar")
                {
                    float weight = phase == 1 || phase == 2 ? .04f : phase == 6 ? .2f : 0f;
                    Value("MouthStretchLeft", weight);
                    Value("MouthStretchRight", weight);
                    Value("MouthRaiserLower", weight);
                    Value("LipPuckerUpperLeft", weight);
                    Value("LipPuckerUpperRight", weight);
                    Value("LipPuckerLowerLeft", weight);
                    Value("LipPuckerLowerRight", weight);
                }
                Value("JawLeft", .6f * strength);
                Value("MouthFrownLeft", .6f * strength);
                Value("MouthCornerPullRight", .8f * strength);
                Value("TongueOut", .7f * strength);
                if (Sample == "Quest")
                {
                    Value("TongueLeft", .5f * strength);
                    Value("TongueUp", .75f * strength);
                }
            }
            Send("/VMB/Face/End\0\0\0,i\0\0", BitConverter.GetBytes(++sequence));
        }

        private void Value(string key, float value) =>
            Send("/VMB/Face/Val\0\0\0,sf\0" + key + "\0", BitConverter.GetBytes(value));

        private void Send(string prefix, byte[] value)
        {
            var packet = new byte[((prefix.Length + 3) & ~3) + 4];
            Encoding.ASCII.GetBytes(prefix, 0, prefix.Length, packet, 0);
            if (BitConverter.IsLittleEndian) Array.Reverse(value);
            Array.Copy(value, 0, packet, packet.Length - 4, 4);
            sender.Send(packet, packet.Length, port);
        }

        private Transform Eye => Animator.GetBoneTransform(HumanBodyBones.LeftEye);

        private void CheckRebind()
        {
            if (!alternative.Animator) throw new Exception("Second character did not load");
            receiver.SetDataInput(nameof(receiver.Target), alternative);
            receiver.Update();
            if (receiver.EmbeddedJson != null || Mathf.Abs(Animator.GetFloat("v2/JawOpen")) > .01f)
                throw new Exception("Original inputs not released after switch");
            receiver.OnPostUpdate();
            if (Mathf.Abs(alternative.Animator.GetFloat("FT/v2/JawOpen") - .8f) > .01f)
                throw new Exception("External v1 fallback failed");
            // A malformed embedded profile must not fall back to the valid file.
            var marker = new GameObject("__VMB_FaceProfile");
            marker.transform.SetParent(alternative.Animator.transform, false);
            marker.AddComponent<TextMesh>().text = "{}";
            receiver.ReloadProfile();
            receiver.Update();
            receiver.OnPostUpdate();
            if (receiver.EmbeddedJson != "{}" || Mathf.Abs(alternative.Animator.GetFloat("FT/v2/JawOpen")) > .01f)
                throw new Exception("Invalid profile did not block external fallback");
            UnityEngine.Object.Destroy(marker);
            receiver.SetDataInput(nameof(receiver.Target), character);
            receiver.Update();
            receiver.OnPostUpdate();
            if (receiver.EmbeddedJson == null || Mathf.Abs(Animator.GetFloat("v2/JawOpen") - .8f) > .01f)
                throw new Exception("Embedded v2 rebind failed");
            Debug.Log("[VMB02] PASS scene reload, v2 → external v1 → malformed embedded → v2");
        }

        private void Report()
        {
            var changes = new List<string>();
            foreach (var r in Animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (!r.sharedMesh) continue;
                for (int i = 0; i < r.sharedMesh.blendShapeCount; i++)
                {
                    string key = r.name + "/" + r.sharedMesh.GetBlendShapeName(i);
                    float weight = r.GetBlendShapeWeight(i);
                    if (phase == 0) rest[key] = weight;
                    else if (rest.TryGetValue(key, out float initial) && Math.Abs(weight - initial) > 2)
                        changes.Add(key + "=" + weight.ToString("F1"));
                }
            }
            if (phase == 0 && Eye) restEye = Eye.localRotation;
            var eye = Eye ? Quaternion.Angle(restEye, Eye.localRotation) : -1;
            string[] suffixes = { "JawOpen", "JawX", "EyeLidLeft", "EyeLidRight", "SmileSadLeft", "SmileFrownLeft",
                "Tongue_Out", "TongueOut", "TongueX", "TongueY", "Tongue_Toggle", "TrackingActive", "TrackingEnable", "TrackingBlend",
                "Tracking", "IsLocal", "TrackingType", "GazeStrength" };
            var values = Animator.parameters.Where(p => suffixes.Any(k => p.name.EndsWith(k, StringComparison.Ordinal)))
                .Select(p => p.name + "=" + (p.type == AnimatorControllerParameterType.Float ? Animator.GetFloat(p.nameHash) :
                    p.type == AnimatorControllerParameterType.Int ? Animator.GetInteger(p.nameHash) :
                    p.type == AnimatorControllerParameterType.Bool && Animator.GetBool(p.nameHash) ? 1f : 0f).ToString("F2"));
            Debug.Log($"[VMB02] {Sample} {Phases[phase]} live={receiver.Stream.Live} eye={eye:F1} " +
                $"shapes={changes.Count} {string.Join(" ", changes.Take(28))} | {string.Join(" ", values)}");
            if (receiver.Stream.Live != (phase != 5 && phase != 7)) throw new Exception("Unexpected receiver state");
            if (Sample == "Mustar" && phase != 3 && phase != 5 && phase != 7)
            {
                var body = Animator.GetComponentsInChildren<SkinnedMeshRenderer>(true).First(r => r.name == "Body");
                float expected = phase == 1 || phase == 2 ? 4 : phase == 6 ? 20 : 0;
                foreach (var key in new[] { "MouthStretchLeft", "MouthStretchRight", "MouthRaiserLower", "LipPucker" })
                {
                    int id = body.sharedMesh.GetBlendShapeIndex("FT_" + key);
                    if (id < 0 || Math.Abs(body.GetBlendShapeWeight(id) - expected) > 1)
                        throw new Exception("Unexpected Mustar weight: " + key + " at " + Phases[phase]);
                }
            }
            if (phase == 1 || phase == 2)
            {
                string blink = phase == 1 ? "EyeClosedLeft=" : "EyeClosedRight=";
                if (!changes.Any(s => s.Contains(blink))) throw new Exception("Missing " + blink);
            }
            bool mouth = phase == 1 || phase == 2 || phase == 4 || phase == 6;
            if (Sample == "Quest" && (Animator.GetFloat("QPro/Tongue_Out") > .5f) != mouth)
                throw new Exception("Tongue helper mismatch");
            if (Sample == "Triturbo" && Animator.GetFloat("FT/EyeTrackingBlend") < .95f)
                throw new Exception("Eye tracking faded");
            if (Sample == "Fermata" || Sample == "Quest" || Sample == "Mustar" || Sample == "Triturbo")
            {
                string proxy = Sample == "Mustar" ? "MSFT/P/" : Sample == "Triturbo" ? "Drive/FT/v2/" : "OSCm/Proxy/v2/";
                if (Math.Abs(Animator.GetFloat(proxy + "JawOpen") - (mouth ? .8f : 0)) > .06f)
                    throw new Exception("Jaw proxy mismatch");
            }
        }

        private void Finish()
        {
            sender?.Dispose();
            sender = null;
            scene?.Destroy();
            receiver = null;
            character = null;
            alternative = null;
            scene = null;
            if (++index == Cases.Length) Debug.Log("[VMB02] Finished");
        }
        protected override void OnDestroy() { Finish(); base.OnDestroy(); }
    }
}
