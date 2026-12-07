using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace VrMocapBox.Runtime;

/// <summary>
/// Windows Firewall through its COM API (<c>HNetCfg.FwPolicy2</c>, netfw.h). Uses source-generated COM interop, because the App disables
/// built-in COM (<c>BuiltInComInteropSupport=false</c>). Reading works for standard users; changing rules needs an elevated process
/// (see <see cref="FirewallHelper"/>). Windows only: callers check <see cref="OperatingSystem.IsWindows"/>.
/// The interface declarations mirror the vtable order of netfw.h exactly; slots that are never called are declared as parameterless stubs.
/// </summary>
internal sealed partial class WindowsFirewallStore : IDisposable
{
    private static readonly Guid ClsidNetFwPolicy2 = new("E2B3C97F-6AE1-41AC-817A-F6F92166D7DD");
    private static readonly Guid ClsidNetFwRule = new("2C5BC43E-3369-4C33-AB0C-BE9469677AF4");
    private const uint ClsctxInprocServer = 1;
    private const uint CoinitMultithreaded = 0;
    private const ushort VtUnknown = 13, VtDispatch = 9;
    private const int DirectionIn = 1;
    private const short VariantTrue = -1, VariantFalse = 0;
    private const int AllProfilesMask = 0x7FFFFFFF;

    private static readonly StrategyBasedComWrappers Wrappers = new();

    private readonly INetFwPolicy2 _policy;
    private readonly List<INetFwRule> _handles = new();

    private WindowsFirewallStore(INetFwPolicy2 policy) => _policy = policy;

    /// <summary>Creates the policy object on the calling thread (joins the multithreaded apartment if the thread has none).</summary>
    public static WindowsFirewallStore Open()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        // S_OK / S_FALSE: now in the MTA (left initialized on purpose: wrappers may be released later on this thread);
        // RPC_E_CHANGED_MODE: the thread already is an STA, which the free-threaded policy object also supports.
        _ = CoInitializeEx(0, CoinitMultithreaded);
        return new WindowsFirewallStore(Create<INetFwPolicy2>(ClsidNetFwPolicy2));
    }

    private static T Create<T>(Guid clsid)
    {
        var (obj, ptr) = CreateWithPointer<T>(clsid);
        Marshal.Release(ptr);
        return obj;
    }

    /// <summary>Creates the object and also returns its native interface pointer (one reference owned by the caller).</summary>
    private static (T Object, nint Pointer) CreateWithPointer<T>(Guid clsid)
    {
        Guid iid = typeof(T).GUID;
        Marshal.ThrowExceptionForHR(CoCreateInstance(clsid, 0, ClsctxInprocServer, iid, out nint ptr));
        try { return ((T)Wrappers.GetOrCreateObjectForComInstance(ptr, CreateObjectFlags.UniqueInstance), ptr); }
        catch { Marshal.Release(ptr); throw; }
    }

    /// <summary>
    /// Reads the profile switches and the inbound rules for UDP / any protocol. The rule objects are kept (same order as
    /// <see cref="FirewallSnapshot.Rules"/>) so that <see cref="Apply"/> can change exactly the rules a plan refers to.
    /// </summary>
    public FirewallSnapshot Read()
    {
        ReleaseHandles();
        var current = (FirewallProfiles)(GetInt(_policy.get_CurrentProfileTypes) & (int)FirewallProfiles.All);
        FirewallProfileSettings Profile(FirewallProfiles p) => new(
            GetBool((ref short v) => _policy.get_FirewallEnabled((int)p, ref v)),
            GetBool((ref short v) => _policy.get_BlockAllInboundTraffic((int)p, ref v)),
            GetInt((ref int v) => _policy.get_DefaultInboundAction((int)p, ref v)) == (int)FirewallRuleAction.Allow);
        var domain = Profile(FirewallProfiles.Domain);
        var priv = Profile(FirewallProfiles.Private);
        var pub = Profile(FirewallProfiles.Public);
        bool localIgnored = GetInt(_policy.get_LocalPolicyModifyState) != 0; // FW_MODIFY_STATE_OK = 0

        var rules = new List<FirewallRule>();
        var collection = _policy.get_Rules();
        var enumerator = collection.get__NewEnum();
        Release(collection);
        try
        {
            while (enumerator.Next(1, out var v, out uint fetched) == 0 && fetched == 1)
            {
                INetFwRule? rule = null;
                try
                {
                    if ((v.vt == VtDispatch || v.vt == VtUnknown) && v.p1 != 0)
                        rule = (INetFwRule)Wrappers.GetOrCreateObjectForComInstance(v.p1, CreateObjectFlags.UniqueInstance);
                }
                finally
                {
                    if ((v.vt == VtDispatch || v.vt == VtUnknown) && v.p1 != 0) Marshal.Release(v.p1);
                }
                if (rule is null) continue;
                if (GetInt(rule.get_Direction) != DirectionIn) { Release(rule); continue; }
                int protocol = GetInt(rule.get_Protocol);
                if (protocol is not (FirewallRule.ProtocolUdp or FirewallRule.ProtocolAny)) { Release(rule); continue; }
                rules.Add(ToModel(rule, protocol));
                _handles.Add(rule);
            }
        }
        finally { Release(enumerator); }
        return new FirewallSnapshot(current, domain, priv, pub, rules, localIgnored);
    }

    /// <summary>Applies <paramref name="plan"/> (computed from the last <see cref="Read"/>). Needs an elevated process.</summary>
    public void Apply(FirewallFixPlan plan, string programPath, string description)
    {
        foreach (var change in plan.NarrowBlockRules)
        {
            var h = _handles[change.Index];
            if (change.Disable) h.put_Enabled(VariantFalse);
            else h.put_Profiles((int)change.NewProfiles);
        }
        if (plan.RepairOwnRule is int own)
        {
            var h = _handles[own];
            h.put_Action((int)FirewallRuleAction.Allow);
            h.put_Protocol(FirewallRule.ProtocolUdp);
            h.put_LocalPorts("*");
            int profiles = GetInt(h.get_Profiles);
            if (profiles != AllProfilesMask) h.put_Profiles((profiles & (int)FirewallProfiles.All) | (int)FirewallEvaluator.TargetProfile);
            h.put_Enabled(VariantTrue);
        }
        if (plan.AddRule)
        {
            // the native pointer goes to Add as is (no managed wrapper in between)
            var (rule, ptr) = CreateWithPointer<INetFwRule>(ClsidNetFwRule);
            var collection = _policy.get_Rules();
            try
            {
                FillNewRule(rule, programPath, description);
                collection.Add(ptr);
            }
            finally { Release(rule); Release(collection); Marshal.Release(ptr); }
        }
    }

    /// <summary>Sets the properties of the rule the fix adds: this program, inbound UDP on all local ports, private profile only.</summary>
    private static void FillNewRule(INetFwRule rule, string programPath, string description)
    {
        rule.put_Name(FirewallEvaluator.RuleName);
        rule.put_Description(description);
        rule.put_ApplicationName(programPath);
        rule.put_Protocol(FirewallRule.ProtocolUdp);
        rule.put_LocalPorts("*");
        rule.put_Direction(DirectionIn);
        rule.put_Action((int)FirewallRuleAction.Allow);
        rule.put_Profiles((int)FirewallEvaluator.TargetProfile);
        rule.put_Enabled(VariantTrue);
    }

    /// <summary>
    /// Builds the rule the fix would add as a standalone object and reads it back, without adding it to the firewall
    /// (exercises the property setters without elevation; used by tests).
    /// </summary>
    internal static FirewallRule BuildDetachedRule(string programPath, string description)
    {
        _ = CoInitializeEx(0, CoinitMultithreaded);
        var rule = Create<INetFwRule>(ClsidNetFwRule);
        try
        {
            FillNewRule(rule, programPath, description);
            if (GetInt(rule.get_Direction) != DirectionIn || rule.get_Description() != description) throw new InvalidOperationException("rule round trip failed");
            return ToModel(rule, GetInt(rule.get_Protocol));
        }
        finally { Release(rule); }
    }

    private static FirewallRule ToModel(INetFwRule rule, int protocol)
    {
        string? package = null;
        bool conditional = false;
        // INetFwRule3 (Windows 8+): Store-app rules carry an AppContainer SID and no program path; they do not apply to desktop programs
        if ((object)rule is INetFwRule3 r3)
        {
            package = r3.get_LocalAppPackageId();
            conditional = !string.IsNullOrWhiteSpace(r3.get_LocalUserAuthorizedList())
                          || !string.IsNullOrWhiteSpace(r3.get_RemoteUserAuthorizedList())
                          || !string.IsNullOrWhiteSpace(r3.get_RemoteMachineAuthorizedList())
                          || GetInt(r3.get_SecureFlags) != 0;
        }
        return new(
            rule.get_Name() ?? "",
            GetBool(rule.get_Enabled),
            GetInt(rule.get_Action) == (int)FirewallRuleAction.Allow ? FirewallRuleAction.Allow : FirewallRuleAction.Block,
            protocol,
            (FirewallProfiles)(GetInt(rule.get_Profiles) & (int)FirewallProfiles.All),
            rule.get_ApplicationName(),
            rule.get_ServiceName(),
            protocol == FirewallRule.ProtocolUdp ? rule.get_LocalPorts() : null,
            string.IsNullOrWhiteSpace(package) ? null : package,
            conditional);
    }

    // Numeric getters take a zero-initialized ref: FirewallAPI ORs profile bits into the caller's out value instead of assigning it
    // (IDispatch callers pass a zeroed VARIANT; the generated stubs would pass an uninitialized local).
    private delegate void IntGetter(ref int value);
    private delegate void BoolGetter(ref short value);

    private static int GetInt(IntGetter getter)
    {
        int v = 0;
        getter(ref v);
        return v;
    }

    private static bool GetBool(BoolGetter getter)
    {
        short v = VariantFalse;
        getter(ref v);
        return v != VariantFalse;
    }

    private static void Release(object o)
    {
        if (o is ComObject c) c.FinalRelease();
    }

    private void ReleaseHandles()
    {
        foreach (var h in _handles) Release(h);
        _handles.Clear();
    }

    public void Dispose()
    {
        ReleaseHandles();
        Release(_policy);
    }

    // ---- native ----

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint coInit);

    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(in Guid rclsid, nint outer, uint clsContext, in Guid riid, out nint ppv);

    /// <summary>A VARIANT (24 bytes on 64-bit, 16 on 32-bit); only <c>VT_DISPATCH</c> / <c>VT_UNKNOWN</c> items are expected.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct RawVariant
    {
        public ushort vt;
        public ushort reserved1, reserved2, reserved3;
        public nint p1;
        public nint p2;
    }

    [GeneratedComInterface]
    [Guid("00020404-0000-0000-C000-000000000046")]
    internal partial interface IEnumVARIANT
    {
        [PreserveSig] int Next(uint celt, out RawVariant item, out uint fetched);
        [PreserveSig] int Skip(uint celt);
        [PreserveSig] int Reset();
        [PreserveSig] int Clone(out nint enumerator);
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("98325047-C671-4174-8D81-DEFCD3F03186")]
    internal partial interface INetFwPolicy2
    {
        // IDispatch (slots 3-6), never called
        [PreserveSig] int GetTypeInfoCount();
        [PreserveSig] int GetTypeInfo();
        [PreserveSig] int GetIDsOfNames();
        [PreserveSig] int Invoke();
        void get_CurrentProfileTypes(ref int profileTypes);  // 7
        void get_FirewallEnabled(int profileType, ref short enabled); // 8
        [PreserveSig] int put_FirewallEnabled();             // 9 (stub)
        [PreserveSig] int get_ExcludedInterfaces();          // 10 (stub)
        [PreserveSig] int put_ExcludedInterfaces();          // 11 (stub)
        void get_BlockAllInboundTraffic(int profileType, ref short block); // 12
        [PreserveSig] int put_BlockAllInboundTraffic();      // 13 (stub)
        [PreserveSig] int get_NotificationsDisabled();       // 14 (stub)
        [PreserveSig] int put_NotificationsDisabled();       // 15 (stub)
        [PreserveSig] int get_UnicastResponsesToMulticastBroadcastDisabled(); // 16 (stub)
        [PreserveSig] int put_UnicastResponsesToMulticastBroadcastDisabled(); // 17 (stub)
        INetFwRules get_Rules();                              // 18
        [PreserveSig] int get_ServiceRestriction();          // 19 (stub)
        [PreserveSig] int EnableRuleGroup();                 // 20 (stub)
        [PreserveSig] int IsRuleGroupEnabled();              // 21 (stub)
        [PreserveSig] int RestoreLocalFirewallDefaults();    // 22 (stub, never call)
        void get_DefaultInboundAction(int profileType, ref int action); // 23
        [PreserveSig] int put_DefaultInboundAction();        // 24 (stub)
        [PreserveSig] int get_DefaultOutboundAction();       // 25 (stub)
        [PreserveSig] int put_DefaultOutboundAction();       // 26 (stub)
        [PreserveSig] int get_IsRuleGroupCurrentlyEnabled(); // 27 (stub)
        void get_LocalPolicyModifyState(ref int state);      // 28
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("9C4C6277-5027-441E-AFAE-CA1F542DA009")]
    internal partial interface INetFwRules
    {
        [PreserveSig] int GetTypeInfoCount();
        [PreserveSig] int GetTypeInfo();
        [PreserveSig] int GetIDsOfNames();
        [PreserveSig] int Invoke();
        void get_Count(ref int count);      // 7
        void Add(nint rule);                // 8 (an INetFwRule*)
        [PreserveSig] int Remove();         // 9 (stub)
        [PreserveSig] int Item();           // 10 (stub)
        IEnumVARIANT get__NewEnum();        // 11
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("AF230D27-BABA-4E42-ACED-F524F22CFCE2")]
    internal partial interface INetFwRule
    {
        [PreserveSig] int GetTypeInfoCount();
        [PreserveSig] int GetTypeInfo();
        [PreserveSig] int GetIDsOfNames();
        [PreserveSig] int Invoke();
        string? get_Name();                       // 7
        void put_Name(string name);               // 8
        string? get_Description();                // 9
        void put_Description(string description); // 10
        string? get_ApplicationName();            // 11
        void put_ApplicationName(string path);    // 12
        string? get_ServiceName();                // 13
        [PreserveSig] int put_ServiceName();      // 14 (stub)
        void get_Protocol(ref int protocol);      // 15
        void put_Protocol(int protocol);          // 16
        string? get_LocalPorts();                 // 17
        void put_LocalPorts(string ports);        // 18
        [PreserveSig] int get_RemotePorts();      // 19 (stub)
        [PreserveSig] int put_RemotePorts();      // 20 (stub)
        [PreserveSig] int get_LocalAddresses();   // 21 (stub)
        [PreserveSig] int put_LocalAddresses();   // 22 (stub)
        [PreserveSig] int get_RemoteAddresses();  // 23 (stub)
        [PreserveSig] int put_RemoteAddresses();  // 24 (stub)
        [PreserveSig] int get_IcmpTypesAndCodes(); // 25 (stub)
        [PreserveSig] int put_IcmpTypesAndCodes(); // 26 (stub)
        void get_Direction(ref int direction);    // 27
        void put_Direction(int direction);        // 28
        [PreserveSig] int get_Interfaces();       // 29 (stub)
        [PreserveSig] int put_Interfaces();       // 30 (stub)
        [PreserveSig] int get_InterfaceTypes();   // 31 (stub)
        [PreserveSig] int put_InterfaceTypes();   // 32 (stub)
        void get_Enabled(ref short enabled);      // 33
        void put_Enabled(short enabled);          // 34
        [PreserveSig] int get_Grouping();         // 35 (stub)
        [PreserveSig] int put_Grouping();         // 36 (stub)
        void get_Profiles(ref int profiles);      // 37
        void put_Profiles(int profiles);          // 38
        [PreserveSig] int get_EdgeTraversal();    // 39 (stub)
        [PreserveSig] int put_EdgeTraversal();    // 40 (stub)
        void get_Action(ref int action);          // 41
        void put_Action(int action);              // 42
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("9C27C8DA-189B-4DDE-89F7-8B39A316782C")]
    internal partial interface INetFwRule2 : INetFwRule
    {
        [PreserveSig] int get_EdgeTraversalOptions(); // 43 (stub)
        [PreserveSig] int put_EdgeTraversalOptions(); // 44 (stub)
    }

    [GeneratedComInterface(StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(BStrStringMarshaller))]
    [Guid("B21563FF-D696-4222-AB46-4E89B73AB34A")]
    internal partial interface INetFwRule3 : INetFwRule2
    {
        string? get_LocalAppPackageId();              // 45
        [PreserveSig] int put_LocalAppPackageId();    // 46 (stub)
        [PreserveSig] int get_LocalUserOwner();       // 47 (stub)
        [PreserveSig] int put_LocalUserOwner();       // 48 (stub)
        string? get_LocalUserAuthorizedList();        // 49
        [PreserveSig] int put_LocalUserAuthorizedList(); // 50 (stub)
        string? get_RemoteUserAuthorizedList();       // 51
        [PreserveSig] int put_RemoteUserAuthorizedList(); // 52 (stub)
        string? get_RemoteMachineAuthorizedList();    // 53
        [PreserveSig] int put_RemoteMachineAuthorizedList(); // 54 (stub)
        void get_SecureFlags(ref int flags);          // 55
        [PreserveSig] int put_SecureFlags();          // 56 (stub)
    }
}
