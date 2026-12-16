namespace VrMocapBox.Integrations
{
    using System;
    using Warudo.Core;
    using Newtonsoft.Json;
    using UnityEngine;
    using Warudo.Core.Scenes;
    using Warudo.Core.Serializations;
    using Warudo.Plugins.Core.Assets.Character;

    // Isolated test only. Never replace or serialize the user's open scene.
    public partial class VmbFaceTrackingPlugin
    {
        private Scene scene;
        private VmbFaceTrackingAsset asset;
        private CharacterAsset embedded, plain;
        private int step;
        private float deadline;
        private float stableSince;
        private const string Source = "character://data/Characters/";

        public override void OnUpdate()
        {
            base.OnUpdate();
            if (step < 0) return;
            try
            {
                if (step == 0)
                {
                    Debug.Log("[VMB] Embedded probe started");
                    scene = new Scene { Name = "VMB embed probe" };
                    embedded = scene.AddAsset<CharacterAsset>();
                    embedded.SetDataInput(nameof(embedded.Source), Source + "SaltBakeTest.warudo", true);
                    plain = scene.AddAsset<CharacterAsset>();
                    plain.SetDataInput(nameof(plain.Source), Source + "SaltAudit.warudo", true);
                    asset = (VmbFaceTrackingAsset)scene.AddAsset(VmbFaceTrackingAsset.TypeId);
                    asset.SetDataInput(nameof(asset.Profile), "EggSalt.json");
                    asset.SetDataInput(nameof(asset.Target), embedded);
                    deadline = Time.realtimeSinceStartup + 30;
                    step++;
                    return;
                }
                embedded.Update();
                plain.Update();
                asset.Update();
                if (Time.realtimeSinceStartup > deadline)
                    throw new Exception($"Timeout step={step} binding={asset.Binding}");
                if (!VmbFaceTrackingAsset.AnimatorOf(embedded) || !VmbFaceTrackingAsset.AnimatorOf(plain)) return;
                bool fallback = step == 2 || step == 5;
                if (asset.Binding != (fallback ? "Ready: 12 targets" : "Ready: 46 targets (embedded)"))
                {
                    stableSince = 0;
                    return;
                }
                // Allow asynchronous ragdoll initialization to finish before replacing a character.
                if (stableSince == 0) stableSince = Time.realtimeSinceStartup;
                if (Time.realtimeSinceStartup - stableSince < 3) return;
                stableSince = 0;
                if (fallback ? asset.EmbeddedJson != null : asset.EmbeddedJson !=
                    Context.PersistentDataManager.ReadFile("VmbFaceTracking/Salt_FT.json"))
                    throw new Exception("Profile content mismatch");
                Debug.Log($"[VMB] Embedded PASS step={step} {asset.Binding}");
                if (step == 1) asset.SetDataInput(nameof(asset.Target), plain);
                else if (step == 2) asset.SetDataInput(nameof(asset.Target), embedded);
                else if (step == 3)
                {
                    var json = JsonConvert.SerializeObject(scene.Serialize(false));
                    var a = asset.Id;
                    var e = embedded.Id;
                    var p = plain.Id;
                    scene.Destroy();
                    scene = new Scene();
                    scene.Deserialize(JsonConvert.DeserializeObject<SerializedScene>(json));
                    asset = (VmbFaceTrackingAsset)scene.GetAsset(a);
                    embedded = (CharacterAsset)scene.GetAsset(e);
                    plain = (CharacterAsset)scene.GetAsset(p);
                    if (asset.Target != embedded || asset.Profile != "EggSalt.json") throw new Exception("Scene mismatch");
                    deadline = Time.realtimeSinceStartup + 30;
                }
                else if (step == 4 || step == 5)
                    embedded.SetDataInput(nameof(embedded.Source), Source +
                        (step == 4 ? "SaltAudit.warudo" : "SaltBakeTest.warudo"), true);
                else { Finish(); return; }
                step++;
            }
            catch (Exception e) { Debug.LogError("[VMB] Embedded probe failed: " + e); Finish(); }
        }

        private void Finish()
        {
            step = -1;
            scene?.Destroy();
            scene = null;
        }

        protected override void OnDestroy()
        {
            Finish();
            base.OnDestroy();
        }
    }
}
