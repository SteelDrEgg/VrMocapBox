namespace VrMocapBox.Integrations
{
    using System;
    using System.Collections.Generic;
    using Warudo.Core;
    using System.Linq;
    using System.Net;
    using System.Net.Sockets;
    using System.Runtime.CompilerServices;
    using Cysharp.Threading.Tasks;
    using Newtonsoft.Json;
    using UnityEngine;
    using Warudo.Core.Attributes;
    using Warudo.Core.Data;
    using Warudo.Core.Scenes;
    using Warudo.Plugins.Core.Assets.Character;

    public class InputMappingEntry : StructuredData<VmbFaceTrackingAsset>, ICollapsibleStructuredData
    {
        [DataInput, Label("Enabled")] public bool ApplyMapping = true;
        [DataInput, Label("Parameter"), AutoComplete(nameof(Choices), true)] public string Parameter;
        // Separate minima keep the correct defaults without resetting saved values on load.
        [DataInput, Label("Source Min"), HiddenIf(nameof(IsSigned))] public float SourceMin;
        [DataInput, Label("Source Min"), HiddenIf(nameof(IsUnsigned))] public float SignedSourceMin = -1;
        [DataInput, Label("Source Center"), HiddenIf(nameof(IsUnsigned))] public float SourceCenter;
        [DataInput, Label("Source Max")] public float SourceMax = 1;
        [DataInput, Label("Target Min"), HiddenIf(nameof(IsSigned))] public float TargetMin;
        [DataInput, Label("Target Min"), HiddenIf(nameof(IsUnsigned))] public float SignedTargetMin = -1;
        [DataInput, Label("Target Center"), HiddenIf(nameof(IsUnsigned))] public float TargetCenter;
        [DataInput, Label("Target Max")] public float TargetMax = 1;
        [DataInput, Disabled, Transient, Label("Raw → Mapped")] public string Preview;

        public bool IsSigned() => InputMapping.Signed(Parameter);
        public bool IsUnsigned() => !IsSigned();
        public string GetHeader() => string.IsNullOrEmpty(Parameter) ? "Select parameter" : Parameter;
        public UniTask<AutoCompleteList> Choices() => UniTask.FromResult(AutoCompleteList.Single(
            InputMapping.Parameters.OrderBy(k => k).Select(k => new AutoCompleteEntry { label = k, value = k })));

        internal void Map(IReadOnlyDictionary<string, float> raw, Dictionary<string, float> output,
            bool enabled, bool duplicate, bool preview)
        {
            string warning = null;
            if (enabled && ApplyMapping && !string.IsNullOrEmpty(Parameter))
            {
                if (duplicate) warning = "Duplicate parameter";
                else if (!InputMapping.Apply(raw, output, Parameter,
                    IsSigned() ? SignedSourceMin : SourceMin, SourceCenter, SourceMax,
                    IsSigned() ? SignedTargetMin : TargetMin, TargetCenter, TargetMax))
                    warning = "Invalid mapping";
            }
            if (!preview) return;
            string value = Parameter != null && raw.TryGetValue(Parameter, out float x)
                ? $"{x:G5} → {output[Parameter]:G5}" : "—";
            if (warning != null) value += " | " + warning;
            if (Preview != value) SetDataInput(nameof(Preview), value, true);
        }
    }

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
        [DataInput, Disabled, Transient, Label("Profile Status")] public string Binding;
        [DataInput, Label("Face Profile"), AutoComplete(nameof(Profiles), true)] public string Profile;

        private readonly Dictionary<string, float> mapped = new Dictionary<string, float>();
        private readonly HashSet<string> seen = new HashSet<string>();
        private readonly HashSet<string> duplicates = new HashSet<string>();

        private IReadOnlyDictionary<string, float> MapInputs(bool preview)
        {
            var raw = stream.Values;
            if (Mappings == null || Mappings.Length == 0 || (!EnableInputMapping && !preview)) return raw;
            mapped.Clear();
            foreach (var pair in raw) mapped.Add(pair.Key, pair.Value);
            seen.Clear();
            duplicates.Clear();
            foreach (var item in Mappings)
                if (item != null && item.ApplyMapping && !seen.Add(item.Parameter)) duplicates.Add(item.Parameter);
            foreach (var item in Mappings)
                item?.Map(raw, mapped, EnableInputMapping, duplicates.Contains(item.Parameter), preview);
            return EnableInputMapping ? mapped : raw;
        }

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
        // Warudo can leave Direct Blend Tree defaults bound to the wrong channels
        // during character setup. Let the graph evaluate once before rebinding.
        // Share this guard across profile reloads and receivers without retaining avatars.
        private sealed class ControllerBinding
        {
            public RuntimeAnimatorController Controller;
            public int Frame;
            public bool Ready;
        }
        private static readonly ConditionalWeakTable<Animator, ControllerBinding> bindings =
            new ConditionalWeakTable<Animator, ControllerBinding>();

        private static bool PrepareController(Animator animator)
        {
            var controller = animator.runtimeAnimatorController;
            if (!controller || !animator.isActiveAndEnabled || !animator.isInitialized) return false;
            var state = bindings.GetValue(animator, _ => new ControllerBinding());
            if (state.Controller != controller)
            {
                state.Controller = controller;
                state.Frame = Time.frameCount;
                state.Ready = false;
            }
            if (state.Ready) return true;
            if (state.Frame == Time.frameCount) return false;
            animator.Rebind();
            state.Ready = true;
            return true;
        }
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

        [Trigger, Label("Open Profile Folder")]
        public void OpenProfileFolder()
        {
            EnsureFolder();
            Application.OpenURL(new Uri(Context.PersistentDataManager.GetFullPath(Folder)).AbsoluteUri);
        }

        [Section("Input Mapping")]
        [DataInput, Label("Enable Input Mapping")] public bool EnableInputMapping;
        [DataInput, Label("Input Mappings")] public InputMappingEntry[] Mappings = Array.Empty<InputMappingEntry>();

        public override void OnUpdate()
        {
            base.OnUpdate();
            float now = Time.realtimeSinceStartup;
            Receive(now);
            // Both animation passes consume the same mapped and mirrored input.
            var inputs = MapInputs(now >= refresh);
            if (Mirror) TrackingInputs.Mirror(inputs, mirrored);
            tracking = Mirror ? mirrored : inputs;
            var animator = AnimatorOf(Target);
            if (loaded != Profile || Target != previous || !ReferenceEquals(profileAnimator, animator)
                || (driver != null && !driver.Matches(animator))) ReloadProfile();
            if (profile == null) binding = profileError ?? "Select a profile";
            else if (!animator) binding = "Waiting for character";
            else if (driver == null && now >= retry)
            {
                try
                {
                    if (profile.IsVrcft && !PrepareController(animator)) binding = "Waiting for Animator";
                    else
                    {
                        driver = new FaceDriver(animator, profile, EyeBones);
                        appliedEyeMode = EyeBones;
                        refresh = 0;
                        binding = "Ready: " + profile.TargetCount + (profile.IsVrcft ? " VRCFT inputs" : " targets");
                        if (EmbeddedJson != null) binding += " (embedded)";
                        Debug.Log($"[VMB] {binding}" + (EmbeddedJson == null ? $" ({Profile})" : ""));
                    }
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
