namespace VrMocapBox.Integrations
{
    using System;
    using System.Collections.Generic;
    using Warudo.Core;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using Cysharp.Threading.Tasks;
    using Newtonsoft.Json;
    using UnityEngine;
    using Warudo.Core.Attributes;
    using Warudo.Core.Data;
    using Warudo.Core.Scenes;
    using Warudo.Plugins.Core.Assets.Character;

    [AssetType(Id = TypeId, Title = "VMB Face Tracking", Category = "VMB")]
    public class VmbFaceTrackingAsset : Asset
    {
        public const string TypeId = "3ca96d78-e57d-4291-b536-e9c4e81aab44";
        private const int DefaultPort = 39590;
        [Markdown] public string Status = "Receiver stopped";
        [DataInput, Label("Enable Receiver")] public bool Listen;
        [DataInput, Label("Port")] public int Port = DefaultPort;
        [DataInput, Label("Target Character")] public CharacterAsset Target;
        [DataInput, Label("Mirror Tracking")] public bool Mirror;
        [DataInput, Label("Eye Bone Tracking")] public EyeBoneMode EyeBones = EyeBoneMode.Profile;
        [DataInput, Label("Face Profile"), AutoComplete(nameof(Profiles), true)] public string Profile;

        [Trigger, Label("Open Profile Folder")]
        public void OpenProfileFolder()
        {
            EnsureFolder();
            Application.OpenURL(new Uri(Context.PersistentDataManager.GetFullPath(Folder)).AbsoluteUri);
        }

        [DataInput, Disabled, Transient, Label("Mapping")] public string Binding;
        [DataInput, Label("Monitor UE Values")] public bool Monitor;
        [DataInput, Disabled, Transient, MultilineInput, Label("UE Values")] public string Values;

        private const string Folder = "VmbFaceTracking";
        private static void EnsureFolder()
        {
            const string marker = Folder + "/.keep";
            var data = Context.PersistentDataManager;
            if (!data.HasFile(marker)) data.WriteFile(marker, "");
        }
        private readonly byte[] packet = new byte[1401];
        private Socket receiver;
        private int? attemptedPort;
        private string socketError;
        private FaceStream stream = new FaceStream();
        private readonly Dictionary<string, float> mirrored = new Dictionary<string, float>();
        private IReadOnlyDictionary<string, float> tracking;
        private string loaded, profileError, binding;
        private FaceProfile profile;
        private FaceDriver driver;
        private EyeBoneMode appliedEyeMode;
        private CharacterAsset previous;
        private Animator profileAnimator;
        internal static Animator AnimatorOf(CharacterAsset character) =>
            character?.Animator;
        internal string EmbeddedJson { get; private set; }
        private float retry, refresh;
        internal int BoundPort => receiver == null ? 0 : ((IPEndPoint)receiver.LocalEndPoint).Port;
        internal FaceStream Stream => stream;

        public override void Deserialize(Warudo.Core.Serializations.SerializedAsset serialized)
        {
            base.Deserialize(serialized);
            if (Port == 0) SetDataInput(nameof(Port), DefaultPort);
        }

        public UniTask<AutoCompleteList> Profiles()
        {
            EnsureFolder();
            var files = Context.PersistentDataManager.GetFileEntries(Folder, "*.json")
                .Where(f => f.relativePath == f.fileName && f.fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
            return UniTask.FromResult(AutoCompleteList.Single(files.Select(f => new AutoCompleteEntry
                { label = f.fileName.Substring(0, f.fileName.Length - 5), value = f.fileName })));
        }

        [Trigger, Label("Reload Profile")]
        public void ReloadProfile()
        {
            Release();
            loaded = Profile;
            previous = Target;
            profileAnimator = AnimatorOf(Target);
            EmbeddedJson = null;
            profile = null;
            profileError = null;
            try
            {
                if (profileAnimator) EmbeddedJson = ReadEmbedded(profileAnimator.gameObject);
                if (EmbeddedJson == null && string.IsNullOrEmpty(Profile)) return;
                if (EmbeddedJson != null && System.Text.Encoding.UTF8.GetByteCount(EmbeddedJson) > 1048576)
                    throw new FormatException("Embedded profile exceeds 1 MiB");
                var next = JsonConvert.DeserializeObject<FaceProfile>(EmbeddedJson ?? ReadExternal());
                if (next == null) throw new FormatException("Empty profile");
                next.Validate();
                profile = next;
            }
            catch (Exception e) { profileError = e.Message; }
        }

        // Each character Mod has its own uMod assembly, even for the same authoring type.
        internal static string ReadEmbedded(GameObject root)
        {
            string json = null;
            foreach (var component in root.GetComponents<MonoBehaviour>())
            {
                if (!component) continue;
                var type = component.GetType();
                bool authoring = type.FullName == "VrMocapBox.VmbFaceTracking";
                if (!authoring && !type.FullName.StartsWith("VrMocapBox.Baked.VmbProfile_", StringComparison.Ordinal))
                    continue;
                string value = Newtonsoft.Json.Linq.JObject.Parse(JsonUtility.ToJson(component))
                    .Value<string>("ProfileJson");
                if (string.IsNullOrEmpty(value))
                {
                    if (authoring) continue;
                    throw new FormatException("Empty baked profile");
                }
                if (json != null) throw new FormatException("Multiple embedded profiles");
                json = value;
            }
            if (json != null) return json;
            // Compatibility with the original P2.5a fixture.
            var marker = root.transform.Find("__VMB_FaceProfile");
            if (!marker) return null;
            var text = marker.GetComponent<TextMesh>();
            if (!text) throw new FormatException("Invalid embedded profile");
            return text.text;
        }

        private string ReadExternal()
        {
            if (string.IsNullOrEmpty(Profile) || Profile.IndexOfAny(new[] { '/', '\\', ':', '\0' }) >= 0 ||
                !Profile.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new FormatException("Select a JSON file from VmbFaceTracking");
            var json = Context.PersistentDataManager.ReadFile(Folder + "/" + Profile);
            if (System.Text.Encoding.UTF8.GetByteCount(json) > 1048576) throw new FormatException("Profile exceeds 1 MiB");
            return json;
        }

        public override void OnUpdate()
        {
            base.OnUpdate();
            float now = Time.realtimeSinceStartup;
            Receive(now);
            // Both animation passes consume the same input. Keep the UE monitor raw.
            if (Mirror) TrackingInputs.Mirror(stream.Values, mirrored);
            tracking = Mirror ? mirrored : stream.Values;
            var animator = AnimatorOf(Target);
            if (loaded != Profile || Target != previous || !ReferenceEquals(profileAnimator, animator)
                || (driver != null && !driver.Matches(animator))) ReloadProfile();
            if (profile == null) binding = profileError ?? "Select a profile";
            else if (!animator) binding = "Waiting for character";
            else if (driver == null && now >= retry)
            {
                try
                {
                    driver = new FaceDriver(animator, profile, EyeBones);
                    appliedEyeMode = EyeBones;
                    binding = "Ready: " + profile.TargetCount + (profile.IsVrcft ? " VRCFT inputs" : " targets");
                    if (EmbeddedJson != null) binding += " (embedded)";
                    Debug.Log($"[VMB] {binding}" + (EmbeddedJson == null ? $" ({Profile})" : ""));
                }
                catch (Exception e) { binding = e.Message; retry = now + 1; }
            }

            if (driver != null && appliedEyeMode != EyeBones)
            {
                driver.ConfigureEyes(profile, EyeBones);
                appliedEyeMode = EyeBones;
                refresh = 0;
            }
            if (!stream.Live) driver?.Reset();

            if (now < refresh) return;
            refresh = now + 0.2f;
            string status = !Listen ? "Receiver stopped" : socketError ?? (stream.Incompatible ? "Incompatible VMB version"
                : stream.Live ? "Receiving face data"
                : stream.Frames == 0 ? "Receiver started, waiting for data" : "Stream lost");
            if (Status != status) SetDataInput(nameof(Status), status, true);
            SetDataInput(nameof(Binding), binding + driver?.EyeNote, true);
            SetDataInput(nameof(Values), Monitor && stream.Live
                ? $"#{stream.Sequence} | {stream.Values.Count} values | gaps {stream.Gaps}\n" +
                  string.Join("\n", stream.Values.OrderBy(x => x.Key).Select(x => $"{x.Key} = {x.Value:G6}"))
                : "", true);
        }

        // Run after graph Update, before Unity evaluates the character controller.
        public override void OnPostUpdate()
        {
            base.OnPostUpdate();
            if (stream.Live && Target == previous) driver?.Apply(tracking, late: false);
        }

        public override void OnPostLateUpdate()
        {
            base.OnPostLateUpdate();
            if (stream.Live && Target == previous) driver?.Apply(tracking, late: true);
        }

        private void Receive(float now)
        {
            int? requested = Listen ? Port : (int?)null;
            if (requested != attemptedPort)
            {
                CloseReceiver();
                attemptedPort = requested;
                if (!Listen) return;
                if (Port < 1 || Port > 65535) { socketError = "Invalid port"; return; }
                try
                {
                    receiver = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    receiver.Blocking = false;
                    receiver.ExclusiveAddressUse = true;
                    receiver.Bind(new IPEndPoint(IPAddress.Any, Port));
                    SetActive(true);
                    Debug.Log($"[VMB] Listening on {receiver.LocalEndPoint}");
                }
                catch (SocketException e) { CloseReceiver(); socketError = e.SocketErrorCode.ToString(); }
            }
            stream.Tick(now);
            if (receiver == null) return;
            // Bound main-thread work. VMB emits roughly four datagrams per full face frame.
            for (int i = 0; i < 64; i++)
            {
                if (!receiver.Poll(0, SelectMode.SelectRead)) break;
                int count = receiver.Receive(packet, 0, packet.Length, SocketFlags.None, out SocketError error);
                if (error == SocketError.WouldBlock) break;
                if (error == SocketError.MessageSize) continue;
                if (error != SocketError.Success) { CloseReceiver(); socketError = error.ToString(); break; }
                stream.Read(packet, count, now);
            }
        }

        private void Release()
        {
            driver?.Reset();
            driver = null;
            retry = 0;
        }

        private void CloseReceiver()
        {
            receiver?.Dispose();
            receiver = null;
            socketError = null;
            stream = new FaceStream();
            driver?.Reset();
            SetActive(false);
        }

        protected override void OnDestroy()
        {
            CloseReceiver();
            Release();
            base.OnDestroy();
        }
    }
}
