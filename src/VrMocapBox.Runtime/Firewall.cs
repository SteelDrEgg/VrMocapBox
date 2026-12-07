namespace VrMocapBox.Runtime;

/// <summary>Windows Firewall network profiles (values of <c>NET_FW_PROFILE_TYPE2</c>).</summary>
[Flags]
public enum FirewallProfiles
{
    None = 0,
    Domain = 1,
    Private = 2,
    Public = 4,
    All = Domain | Private | Public,
}

public enum FirewallRuleAction { Block = 0, Allow = 1 }

/// <summary>
/// One inbound Windows Firewall rule, reduced to what matters for receiving UDP. Only inbound rules for UDP or "any protocol" are read
/// (<see cref="WindowsFirewallStore"/>). <see cref="ApplicationName"/> null = all programs; <see cref="LocalPorts"/> null or <c>*</c> = all ports.
/// <see cref="PackageId"/>: the rule only applies to that app package (AppContainer SID, e.g. a Microsoft Store app), never to a desktop
/// program. <see cref="Conditional"/>: the rule only applies to some local users or to authenticated (IPsec) traffic, so it cannot be
/// relied on to let ordinary UDP senders in.
/// </summary>
public sealed record FirewallRule(
    string Name,
    bool Enabled,
    FirewallRuleAction Action,
    int Protocol,
    FirewallProfiles Profiles,
    string? ApplicationName = null,
    string? ServiceName = null,
    string? LocalPorts = null,
    string? PackageId = null,
    bool Conditional = false)
{
    public const int ProtocolUdp = 17;
    public const int ProtocolAny = 256;
}

/// <summary>Per-profile switches: firewall on, "block all incoming connections", default inbound action.</summary>
public sealed record FirewallProfileSettings(bool Enabled = true, bool BlockAllInbound = false, bool DefaultInboundAllow = false);

/// <summary>
/// What the firewall looks like right now. <see cref="LocalRulesIgnored"/>: local rules have no effect (group policy override or inbound
/// blocked by policy), so neither existing nor added rules help.
/// </summary>
public sealed record FirewallSnapshot(
    FirewallProfiles CurrentProfiles,
    FirewallProfileSettings Domain,
    FirewallProfileSettings Private,
    FirewallProfileSettings Public,
    IReadOnlyList<FirewallRule> Rules,
    bool LocalRulesIgnored = false)
{
    public FirewallProfileSettings Settings(FirewallProfiles profile) => profile switch
    {
        FirewallProfiles.Domain => Domain,
        FirewallProfiles.Private => Private,
        FirewallProfiles.Public => Public,
        _ => throw new ArgumentOutOfRangeException(nameof(profile), profile, "Expected a single profile."),
    };
}

public enum FirewallVerdict
{
    /// <summary>Not Windows: there is no Windows Firewall to check.</summary>
    NotSupported,
    /// <summary>The firewall could not be read (see <see cref="FirewallStatus.Error"/>).</summary>
    Unknown,
    /// <summary>Windows Firewall is off on every current network.</summary>
    FirewallOff,
    /// <summary>Inbound UDP reaches the program on private networks and on the current network (other current profiles may still block).</summary>
    Allowed,
    /// <summary>Private networks block the program: the fix (a private-only allow rule) helps unless <see cref="FirewallStatus.InboundRestricted"/>.</summary>
    NotAllowed,
    /// <summary>Private networks allow the program, but every current network is public (or domain), where it is still blocked.</summary>
    NonPrivateNetwork,
}

/// <summary>
/// Result of a firewall check for one program and the UDP ports its sources listen on (<see cref="Ports"/> empty = port-independent check).
/// </summary>
public sealed record FirewallStatus(
    FirewallVerdict Verdict,
    IReadOnlyList<int> Ports,
    FirewallProfiles CurrentProfiles = FirewallProfiles.None,
    FirewallProfiles BlockedProfiles = FirewallProfiles.None,
    bool HasProgramBlockRules = false,
    IReadOnlyList<string>? OtherBlockingRules = null,
    bool InboundRestricted = false,
    string? Error = null)
{
    public IReadOnlyList<string> OtherBlockingRuleNames => OtherBlockingRules ?? [];

    /// <summary>Worth a notice: data from other computers does not arrive.</summary>
    public bool NeedsAttention => Verdict is FirewallVerdict.NotAllowed or FirewallVerdict.NonPrivateNetwork;

    /// <summary>The one-click fix (<see cref="FirewallEvaluator.PlanFix"/>) can help.</summary>
    public bool CanFix => Verdict == FirewallVerdict.NotAllowed && !InboundRestricted;

    public static FirewallStatus NotSupported { get; } = new(FirewallVerdict.NotSupported, []);
    public static FirewallStatus Failed(string error, IReadOnlyList<int> ports) => new(FirewallVerdict.Unknown, ports, Error: error);
}

/// <summary>A change to an existing rule: the profiles it keeps applying to, or <see cref="Disable"/> when none would remain.</summary>
public sealed record FirewallRuleChange(int Index, FirewallProfiles NewProfiles, bool Disable);

/// <summary>
/// What the one-click fix changes (indices refer to <see cref="FirewallSnapshot.Rules"/>): add the program's own allow rule (or repair the
/// existing one, <see cref="RepairOwnRule"/>), and take <see cref="FirewallProfiles.Private"/> out of the block rules for this program.
/// Nothing else is touched: rules of other programs, all-program rules and the public / domain profiles stay as they are.
/// </summary>
public sealed record FirewallFixPlan(bool AddRule, int? RepairOwnRule, IReadOnlyList<FirewallRuleChange> NarrowBlockRules)
{
    public bool HasChanges => AddRule || RepairOwnRule is not null || NarrowBlockRules.Count > 0;
}

/// <summary>
/// Pure Windows Firewall logic: does inbound UDP reach a program, and the minimal change that lets it in on private networks.
/// Follows the firewall's precedence: profile off → allowed; "block all inbound" → blocked; any matching block rule → blocked;
/// matching allow rule or default-allow → allowed; else blocked. Address / interface restrictions of rules are not evaluated.
/// </summary>
public static class FirewallEvaluator
{
    /// <summary>Name of the rule the fix adds (also how the fix recognizes its own rule).</summary>
    public const string RuleName = "VrMocapBox (UDP-In)";

    /// <summary>The only profile the fix opens. Public networks are deliberately left alone.</summary>
    public const FirewallProfiles TargetProfile = FirewallProfiles.Private;

    private static readonly FirewallProfiles[] SingleProfiles = [FirewallProfiles.Domain, FirewallProfiles.Private, FirewallProfiles.Public];

    /// <summary>The single profiles contained in <paramref name="profiles"/>.</summary>
    public static IEnumerable<FirewallProfiles> Split(FirewallProfiles profiles) => SingleProfiles.Where(p => (profiles & p) != 0);

    /// <summary>True when the rule names exactly this program (environment variables expanded, full paths compared case-insensitively).</summary>
    public static bool IsForProgram(FirewallRule rule, string programPath)
        => !string.IsNullOrWhiteSpace(rule.ApplicationName) && SamePath(rule.ApplicationName!, programPath);

    /// <summary>
    /// True when the rule applies to this program: no service or app-package restriction, and either all programs or exactly this one.
    /// </summary>
    public static bool AppliesToProgram(FirewallRule rule, string programPath)
        => NotScoped(rule) && (string.IsNullOrWhiteSpace(rule.ApplicationName) || IsForProgram(rule, programPath));

    private static bool NotScoped(FirewallRule rule) => string.IsNullOrWhiteSpace(rule.ServiceName) && string.IsNullOrWhiteSpace(rule.PackageId);

    private static bool IsUdp(FirewallRule rule) => rule.Protocol is FirewallRule.ProtocolUdp or FirewallRule.ProtocolAny;

    private static bool AllPorts(string? ports) => string.IsNullOrWhiteSpace(ports) || ports.Trim() == "*";

    /// <summary>
    /// True when the rule covers UDP to <paramref name="port"/>; with <paramref name="port"/> null only rules for all ports count.
    /// </summary>
    public static bool CoversUdpPort(FirewallRule rule, int? port)
    {
        if (!IsUdp(rule)) return false;
        if (rule.Protocol == FirewallRule.ProtocolAny || AllPorts(rule.LocalPorts)) return true;
        return port is int p && PortListContains(rule.LocalPorts!, p);
    }

    /// <summary>Port list of a rule: <c>*</c>, or comma-separated numbers and ranges (<c>a-b</c>); keywords such as <c>RPC</c> match nothing.</summary>
    public static bool PortListContains(string list, int port)
    {
        foreach (var raw in list.Split(','))
        {
            var item = raw.Trim();
            if (item == "*") return true;
            int dash = item.IndexOf('-');
            if (dash > 0)
            {
                if (int.TryParse(item.AsSpan(0, dash), out int lo) && int.TryParse(item.AsSpan(dash + 1), out int hi) && port >= lo && port <= hi) return true;
            }
            else if (int.TryParse(item, out int single) && single == port) return true;
        }
        return false;
    }

    private static bool Matches(FirewallRule rule, FirewallProfiles profile, string programPath, int? port)
        => rule.Enabled && (rule.Profiles & profile) != 0 && AppliesToProgram(rule, programPath) && CoversUdpPort(rule, port);

    /// <summary>Does inbound UDP to <paramref name="port"/> (null = any port) reach the program on <paramref name="profile"/> (a single profile)?</summary>
    public static bool IsAllowed(FirewallSnapshot snapshot, FirewallProfiles profile, string programPath, int? port)
    {
        var settings = snapshot.Settings(profile);
        if (!settings.Enabled) return true;
        if (settings.BlockAllInbound) return false;
        if (snapshot.LocalRulesIgnored) return settings.DefaultInboundAllow;
        // conditional block rules still count (they may block), conditional allow rules do not (they may not allow)
        if (snapshot.Rules.Any(r => r.Action == FirewallRuleAction.Block && Matches(r, profile, programPath, port))) return false;
        return settings.DefaultInboundAllow || snapshot.Rules.Any(r => IsUsableAllow(r) && Matches(r, profile, programPath, port));
    }

    /// <summary>
    /// Checks every port in <paramref name="ports"/> (none = a port-independent check: only rules for all ports count) on the current
    /// profiles and on <see cref="TargetProfile"/>. No current profile (no network) is treated as private.
    /// </summary>
    public static FirewallStatus Evaluate(FirewallSnapshot snapshot, string programPath, IReadOnlyCollection<int> ports)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var portList = ports.Where(p => p is > 0 and <= 65535).Distinct().Order().ToList();
        int?[] targets = portList.Count == 0 ? [null] : portList.Select(p => (int?)p).ToArray();
        bool Ok(FirewallProfiles profile) => targets.All(port => IsAllowed(snapshot, profile, programPath, port));

        var current = snapshot.CurrentProfiles & FirewallProfiles.All;
        if (current == FirewallProfiles.None) current = TargetProfile;
        var blocked = Split(current).Where(p => !Ok(p)).Aggregate(FirewallProfiles.None, (a, p) => a | p);
        bool targetOk = Ok(TargetProfile);

        FirewallVerdict verdict;
        if (Split(current).All(p => !snapshot.Settings(p).Enabled)) verdict = FirewallVerdict.FirewallOff;
        else if (blocked == FirewallProfiles.None) verdict = FirewallVerdict.Allowed;
        else if (!targetOk) verdict = FirewallVerdict.NotAllowed;
        else verdict = (current & TargetProfile) != 0 ? FirewallVerdict.Allowed : FirewallVerdict.NonPrivateNetwork;

        bool programBlocks = snapshot.Rules.Any(r => IsProgramBlockRuleOnTarget(r, programPath));
        var others = snapshot.Rules
            .Where(r => r.Action == FirewallRuleAction.Block && r.Enabled && (r.Profiles & TargetProfile) != 0
                        && string.IsNullOrWhiteSpace(r.ApplicationName) && NotScoped(r)
                        && targets.Any(port => CoversUdpPort(r, port)))
            .Select(r => r.Name).Distinct(StringComparer.Ordinal).ToList();
        var target = snapshot.Settings(TargetProfile);
        bool restricted = target.Enabled && (target.BlockAllInbound || snapshot.LocalRulesIgnored && !target.DefaultInboundAllow);

        return new FirewallStatus(verdict, portList, current, blocked, programBlocks, others, restricted);
    }

    private static bool IsProgramBlockRuleOnTarget(FirewallRule r, string programPath)
        => r.Action == FirewallRuleAction.Block && r.Enabled && (r.Profiles & TargetProfile) != 0 && IsUdp(r)
           && NotScoped(r) && IsForProgram(r, programPath);

    private static bool IsUsableAllow(FirewallRule r) => r.Action == FirewallRuleAction.Allow && !r.Conditional;

    /// <summary>
    /// The minimal change that lets inbound UDP reach the program on private networks: an allow rule for exactly this program, UDP,
    /// all local ports, <see cref="TargetProfile"/> only (unless such a rule exists; a disabled or altered rule named <see cref="RuleName"/>
    /// for this program is repaired instead of adding a duplicate), and the program's own block rules no longer applying to private
    /// networks (they keep blocking on the other profiles; a rule left with no profile is disabled). Block rules for all programs are reported
    /// by <see cref="Evaluate"/> but never changed.
    /// </summary>
    public static FirewallFixPlan PlanFix(FirewallSnapshot snapshot, string programPath)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var rules = snapshot.Rules;
        bool hasAllow = rules.Any(r => IsUsableAllow(r) && Matches(r, TargetProfile, programPath, null));
        int? repair = null;
        if (!hasAllow)
        {
            for (int i = 0; i < rules.Count; i++)
                if (rules[i].Name == RuleName && NotScoped(rules[i]) && !rules[i].Conditional && IsForProgram(rules[i], programPath)) { repair = i; break; }
        }
        var narrow = new List<FirewallRuleChange>();
        for (int i = 0; i < rules.Count; i++)
        {
            if (i == repair || !IsProgramBlockRuleOnTarget(rules[i], programPath)) continue;
            var rest = rules[i].Profiles & FirewallProfiles.All & ~TargetProfile;
            narrow.Add(new FirewallRuleChange(i, rest, rest == FirewallProfiles.None));
        }
        return new FirewallFixPlan(!hasAllow && repair is null, repair, narrow);
    }

    private static bool SamePath(string rulePath, string programPath)
    {
        try
        {
            string a = Path.GetFullPath(Environment.ExpandEnvironmentVariables(rulePath.Trim().Trim('"')));
            string b = Path.GetFullPath(programPath);
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }
}
