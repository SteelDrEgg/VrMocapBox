using System.Text.Json;
using VrMocapBox.Runtime;
using static VrMocapBox.Runtime.FirewallProfiles;

namespace VrMocapBox.Runtime.Tests;

/// <summary>Pure firewall evaluation / fix planning, plus read-only checks against the real Windows Firewall (Windows only).</summary>
public sealed class FirewallTests
{
    private static readonly string Exe = Path.Combine(Path.GetTempPath(), "vmb-fw", "VrMocapBox.exe");
    private static readonly string OtherExe = Path.Combine(Path.GetTempPath(), "vmb-fw", "Other.exe");
    private const int Udp = FirewallRule.ProtocolUdp, Tcp = 6, AnyProtocol = FirewallRule.ProtocolAny;

    private static FirewallSnapshot Snap(FirewallProfiles current, params FirewallRule[] rules)
        => new(current, new(), new(), new(), rules);

    private static FirewallRule Allow(string? app = null, FirewallProfiles profiles = Private, string? ports = "*", int protocol = Udp, bool enabled = true, string name = "allow", string? service = null)
        => new(name, enabled, FirewallRuleAction.Allow, protocol, profiles, app, service, ports);

    private static FirewallRule Block(string? app = null, FirewallProfiles profiles = Private, string? ports = "*", int protocol = Udp, bool enabled = true, string name = "block")
        => new(name, enabled, FirewallRuleAction.Block, protocol, profiles, app, null, ports);

    // ---- building blocks ----

    [Theory]
    [InlineData("*", 39540, true)]
    [InlineData("39540", 39540, true)]
    [InlineData("39541", 39540, false)]
    [InlineData("39000-40000", 39540, true)]
    [InlineData("40000-41000", 39540, false)]
    [InlineData("RPC,39540", 39540, true)]
    [InlineData(" 1000 , 39540 ", 39540, true)]
    [InlineData("RPC", 39540, false)]
    [InlineData("abc,5-3", 4, false)]
    public void PortListContains(string list, int port, bool expected) => Assert.Equal(expected, FirewallEvaluator.PortListContains(list, port));

    [Fact]
    public void ProgramPathsAreComparedExpandedAndCaseInsensitively()
    {
        Environment.SetEnvironmentVariable("VMB_FW_TEST_DIR", Path.GetDirectoryName(Exe));
        var rule = Allow("%VMB_FW_TEST_DIR%" + Path.DirectorySeparatorChar + "VrMocapBox.exe");
        Assert.True(FirewallEvaluator.IsForProgram(rule, Exe));
        Assert.True(FirewallEvaluator.IsForProgram(Allow("\"" + Exe.ToUpperInvariant() + "\""), Exe.ToLowerInvariant()));
        Assert.False(FirewallEvaluator.IsForProgram(Allow(OtherExe), Exe));
        Assert.False(FirewallEvaluator.IsForProgram(Allow(null), Exe)); // all programs: applies, but is not "for" the program
        Assert.True(FirewallEvaluator.AppliesToProgram(Allow(null), Exe));
        Assert.False(FirewallEvaluator.AppliesToProgram(Allow(null, service: "Dnscache"), Exe));
        Assert.False(FirewallEvaluator.AppliesToProgram(Allow(Exe, service: "*"), Exe));
    }

    [Fact]
    public void ProtocolAndPortCoverage()
    {
        Assert.True(FirewallEvaluator.CoversUdpPort(Allow(ports: "*"), null));
        Assert.True(FirewallEvaluator.CoversUdpPort(Allow(ports: null), null));
        Assert.False(FirewallEvaluator.CoversUdpPort(Allow(ports: "39540"), null)); // port-independent check: only all-port rules
        Assert.True(FirewallEvaluator.CoversUdpPort(Allow(ports: "39540"), 39540));
        Assert.True(FirewallEvaluator.CoversUdpPort(Allow(protocol: AnyProtocol, ports: null), 39540));
        Assert.False(FirewallEvaluator.CoversUdpPort(Allow(protocol: Tcp), 39540));
    }

    // ---- evaluation ----

    [Fact]
    public void NoRulesMeansNotAllowedAndFixable()
    {
        var s = FirewallEvaluator.Evaluate(Snap(Private), Exe, [39540]);
        Assert.Equal(FirewallVerdict.NotAllowed, s.Verdict);
        Assert.True(s.NeedsAttention);
        Assert.True(s.CanFix);
        Assert.False(s.HasProgramBlockRules);
        Assert.Equal(Private, s.BlockedProfiles);
        Assert.Equal(new[] { 39540 }, s.Ports);
    }

    [Fact]
    public void ProgramAllowRuleOnPrivateAllows()
    {
        var s = FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe)), Exe, [39540, 39541]);
        Assert.Equal(FirewallVerdict.Allowed, s.Verdict);
        Assert.False(s.NeedsAttention);
        Assert.Equal(FirewallProfiles.None, s.BlockedProfiles);
    }

    [Fact]
    public void WindowsPromptAllowOnPrivateBlocksPublic()
    {
        // what the Windows "allow access" prompt creates with only "Private" ticked: allow on private, block on public (TCP and UDP each)
        FirewallRule[] rules =
        [
            Allow(Exe, Private, name: "vmb"), Allow(Exe, Private, protocol: Tcp, name: "vmb"),
            Block(Exe, Public, name: "vmb"), Block(Exe, Public, protocol: Tcp, name: "vmb"),
        ];
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(Snap(Private, rules), Exe, [39540]).Verdict);

        var both = FirewallEvaluator.Evaluate(Snap(Private | Public, rules), Exe, [39540]);
        Assert.Equal(FirewallVerdict.Allowed, both.Verdict);
        Assert.Equal(Public, both.BlockedProfiles); // e.g. a virtual adapter on an "unidentified" public network

        var pub = FirewallEvaluator.Evaluate(Snap(Public, rules), Exe, [39540]);
        Assert.Equal(FirewallVerdict.NonPrivateNetwork, pub.Verdict);
        Assert.True(pub.NeedsAttention);
        Assert.False(pub.CanFix);
        Assert.False(FirewallEvaluator.PlanFix(Snap(Public, rules), Exe).HasChanges); // public is never opened
    }

    [Fact]
    public void WindowsPromptCancelBlocksAndTheFixNarrowsOnlyTheProgramsUdpBlockRules()
    {
        FirewallRule[] rules =
        [
            Block(Exe, Private | Public, name: "vmb udp"),
            Block(Exe, Private, protocol: Tcp, name: "vmb tcp"),
            Block(Exe, Private, name: "vmb udp private"),
            Block(OtherExe, Private, name: "other"),
            Allow(Exe, Private, enabled: true, name: "allowed but overridden"),
        ];
        var snap = Snap(Private, rules);
        var s = FirewallEvaluator.Evaluate(snap, Exe, [39540]);
        Assert.Equal(FirewallVerdict.NotAllowed, s.Verdict);
        Assert.True(s.HasProgramBlockRules);
        Assert.True(s.CanFix);
        Assert.Empty(s.OtherBlockingRuleNames);

        var plan = FirewallEvaluator.PlanFix(snap, Exe);
        Assert.False(plan.AddRule); // an enabled allow rule exists; only the block rules are in the way
        Assert.Null(plan.RepairOwnRule);
        Assert.Equal(
            new[] { new FirewallRuleChange(0, Public, false), new FirewallRuleChange(2, FirewallProfiles.None, true) },
            plan.NarrowBlockRules);
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(ApplyPlan(snap, plan), Exe, [39540]).Verdict);
    }

    [Fact]
    public void BlockRuleForAllProfilesKeepsBlockingDomainAndPublic()
    {
        var snap = Snap(Private, Block(Exe, FirewallProfiles.All));
        var plan = FirewallEvaluator.PlanFix(snap, Exe);
        Assert.True(plan.AddRule);
        Assert.Equal(new[] { new FirewallRuleChange(0, Domain | Public, false) }, plan.NarrowBlockRules);
        var after = ApplyPlan(snap, plan);
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(after, Exe, []).Verdict);
        Assert.False(FirewallEvaluator.IsAllowed(after, Public, Exe, null));
        Assert.False(FirewallEvaluator.IsAllowed(after, Domain, Exe, null));
    }

    [Fact]
    public void PortRulesForAllProgramsCountForTheirPortsOnly()
    {
        var snap = Snap(Private, Allow(null, ports: "39540", name: "VMC 39540"));
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(snap, Exe, [39540]).Verdict);
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(snap, Exe, [39540, 39541]).Verdict);
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(snap, Exe, []).Verdict);
        // the fix still adds the program rule (port independent)
        Assert.True(FirewallEvaluator.PlanFix(snap, Exe).AddRule);
    }

    [Fact]
    public void BlockRulesForAllProgramsAreReportedButNeverChanged()
    {
        var snap = Snap(Private, Allow(Exe), Block(null, ports: "39540", name: "no vmc"), Block(null, ports: "1-100", name: "unrelated"));
        var s = FirewallEvaluator.Evaluate(snap, Exe, [39540]);
        Assert.Equal(FirewallVerdict.NotAllowed, s.Verdict);
        Assert.Equal(new[] { "no vmc" }, s.OtherBlockingRuleNames);
        Assert.False(FirewallEvaluator.PlanFix(snap, Exe).HasChanges);
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(snap, Exe, [39541]).Verdict);
    }

    [Fact]
    public void RulesOfOtherProgramsServicesAndDisabledRulesDoNotCount()
    {
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(OtherExe)), Exe, []).Verdict);
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(null, service: "Svc")), Exe, []).Verdict);
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe, enabled: false)), Exe, []).Verdict);
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe, protocol: Tcp)), Exe, []).Verdict);
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe, Public)), Exe, []).Verdict);
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe), Block(Exe, enabled: false)), Exe, []).Verdict);
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe, protocol: AnyProtocol, ports: null)), Exe, [5]).Verdict);
    }

    [Fact]
    public void StoreAppRulesAndConditionalAllowRulesDoNotAllowTheProgram()
    {
        // Microsoft Store apps get "any protocol, any port, no program" allow rules scoped to their package (seen as a false "allowed")
        var storeApp = new FirewallRule("Microsoft Store", true, FirewallRuleAction.Allow, AnyProtocol, All, PackageId: "S-1-15-2-1-2-3");
        var snap = Snap(Private, storeApp);
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(snap, Exe, [39540]).Verdict);
        Assert.True(FirewallEvaluator.PlanFix(snap, Exe).AddRule);

        // a package block rule does not block a desktop program either, and is not reported as an all-program block
        var status = FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe), storeApp with { Action = FirewallRuleAction.Block }), Exe, [39540]);
        Assert.Equal(FirewallVerdict.Allowed, status.Verdict);
        Assert.Empty(status.OtherBlockingRuleNames);

        // allow rules for some users only / IPsec-authenticated traffic only cannot be relied on; such block rules still block
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe) with { Conditional = true }), Exe, []).Verdict);
        Assert.Equal(FirewallVerdict.NotAllowed, FirewallEvaluator.Evaluate(Snap(Private, Allow(Exe), Block(Exe) with { Conditional = true }), Exe, []).Verdict);
    }

    [Fact]
    public void ProfileSwitches()
    {
        var off = new FirewallSnapshot(Private | Public, new(), new(Enabled: false), new(Enabled: false), []);
        Assert.Equal(FirewallVerdict.FirewallOff, FirewallEvaluator.Evaluate(off, Exe, [39540]).Verdict);

        var defaultAllow = new FirewallSnapshot(Private, new(), new(DefaultInboundAllow: true), new(), []);
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(defaultAllow, Exe, [39540]).Verdict);

        var blockAll = new FirewallSnapshot(Private, new(), new(BlockAllInbound: true), new(), [Allow(Exe)]);
        var s = FirewallEvaluator.Evaluate(blockAll, Exe, [39540]);
        Assert.Equal(FirewallVerdict.NotAllowed, s.Verdict);
        Assert.True(s.InboundRestricted);
        Assert.False(s.CanFix);

        var policy = new FirewallSnapshot(Private, new(), new(), new(), [Allow(Exe)], LocalRulesIgnored: true);
        var p = FirewallEvaluator.Evaluate(policy, Exe, [39540]);
        Assert.Equal(FirewallVerdict.NotAllowed, p.Verdict);
        Assert.False(p.CanFix);

        // no network: evaluated as private
        Assert.Equal(FirewallVerdict.Allowed, FirewallEvaluator.Evaluate(Snap(FirewallProfiles.None, Allow(Exe)), Exe, []).Verdict);
    }

    // ---- fix plan ----

    [Fact]
    public void ExistingAllowRuleMeansNothingToDo()
    {
        Assert.False(FirewallEvaluator.PlanFix(Snap(Private, Allow(Exe, Private | Public)), Exe).HasChanges);
        Assert.False(FirewallEvaluator.PlanFix(Snap(Private, Allow(Exe, protocol: AnyProtocol)), Exe).HasChanges);
    }

    [Fact]
    public void OwnRuleIsRepairedInsteadOfDuplicated()
    {
        var snap = Snap(Private, Allow(OtherExe, name: FirewallEvaluator.RuleName), Allow(Exe, enabled: false, name: FirewallEvaluator.RuleName));
        var plan = FirewallEvaluator.PlanFix(snap, Exe);
        Assert.False(plan.AddRule);
        Assert.Equal(1, plan.RepairOwnRule);

        // an own rule that became a block rule is repaired, not also narrowed
        var blocked = Snap(Private, Block(Exe, name: FirewallEvaluator.RuleName));
        var plan2 = FirewallEvaluator.PlanFix(blocked, Exe);
        Assert.Equal(0, plan2.RepairOwnRule);
        Assert.Empty(plan2.NarrowBlockRules);
    }

    /// <summary>What <see cref="WindowsFirewallStore.Apply"/> does, on the pure model.</summary>
    private static FirewallSnapshot ApplyPlan(FirewallSnapshot s, FirewallFixPlan plan)
    {
        var rules = s.Rules.ToList();
        foreach (var c in plan.NarrowBlockRules)
            rules[c.Index] = c.Disable ? rules[c.Index] with { Enabled = false } : rules[c.Index] with { Profiles = c.NewProfiles };
        if (plan.RepairOwnRule is int i)
            rules[i] = rules[i] with { Enabled = true, Action = FirewallRuleAction.Allow, Protocol = Udp, LocalPorts = "*", Profiles = rules[i].Profiles | Private };
        if (plan.AddRule) rules.Add(new FirewallRule(FirewallEvaluator.RuleName, true, FirewallRuleAction.Allow, Udp, Private, Exe, null, "*"));
        return s with { Rules = rules };
    }

    // ---- ports, texts, helper contract ----

    [Fact]
    public void NetworkListenPortsSkipLoopbackAndUnclaimedSources()
    {
        using var host = new EngineHost(new RuntimeServices(), ownsServices: true);
        static JsonElement J(string json) => JsonDocument.Parse(json).RootElement.Clone();
        host.AddSource("vmc", "a", J("""{"port":39541}"""));
        host.AddSource("vmc", "b", J("""{"port":39540,"loopbackOnly":false}"""));
        host.AddSource("vmc", "lo", J("""{"port":39542,"loopbackOnly":true}"""));
        host.AddSource("vmc", "ephemeral", J("""{"port":0}"""));
        host.AddSource("steamvr", "svr", J("{}"));
        Assert.Equal(new[] { 39540, 39541 }, EndpointInfo.NetworkListenPorts(host.Engine.Sources, host.Registry));
    }

    [Fact]
    public void TextsFollowTheVerdict()
    {
        var notAllowed = FirewallEvaluator.Evaluate(Snap(Private, Block(Exe)), Exe, [39540]);
        Assert.Equal(3, FirewallTexts.StatusLines(notAllowed).Count); // blocked, network, allowed: no
        Assert.DoesNotContain("39540", FirewallTexts.Summary(notAllowed));
        var publicNet = FirewallEvaluator.Evaluate(Snap(Public, Block(Exe)), Exe, [39540]);
        Assert.Equal(4, FirewallTexts.StatusLines(publicNet).Count); // + edit the rules by hand
        string confirm = FirewallTexts.FixConfirmation(notAllowed, Exe);
        Assert.Contains(FirewallEvaluator.RuleName, confirm);
        Assert.Contains(Exe, confirm);
        Assert.True(confirm.Length > FirewallTexts.FixConfirmation(FirewallEvaluator.Evaluate(Snap(Private), Exe, []), Exe).Length); // + unblock line

        var allowed = FirewallEvaluator.Evaluate(Snap(Private), Exe, []) with { Verdict = FirewallVerdict.Allowed };
        Assert.Equal(3, FirewallTexts.StatusLines(allowed).Count);
        Assert.NotEqual(FirewallTexts.StatusLines(notAllowed)[0], FirewallTexts.StatusLines(allowed)[0]);
        Assert.Contains("boom", FirewallTexts.Summary(FirewallStatus.Failed("boom", [])));
        foreach (var r in Enum.GetValues<FirewallFixResult>()) Assert.NotEqual("", FirewallTexts.FixResult(new(r, 7)));
    }

    [Fact]
    public void HelperExitCodesMapToOutcomes()
    {
        Assert.Equal(FirewallFixResult.Done, FirewallHelper.OutcomeFromExitCode(FirewallHelper.ExitAllowed).Result);
        Assert.Equal(FirewallFixResult.StillBlocked, FirewallHelper.OutcomeFromExitCode(FirewallHelper.ExitStillBlocked).Result);
        Assert.Equal(FirewallFixResult.Unsupported, FirewallHelper.OutcomeFromExitCode(FirewallHelper.ExitUnsupported).Result);
        var denied = FirewallHelper.OutcomeFromExitCode(FirewallHelper.ExitAccessDenied);
        Assert.Equal(FirewallFixResult.Failed, denied.Result);
        Assert.False(string.IsNullOrEmpty(denied.Error));
        Assert.Equal(FirewallFixResult.Failed, FirewallHelper.OutcomeFromExitCode(-1).Result);
        Assert.Equal(FirewallHelper.ExitUnsupported, FirewallHelper.RunAllow(null));
    }

    // ---- the real Windows Firewall (read-only) ----

    [Fact]
    public void ReadsTheRealFirewallWithoutChangingIt()
    {
        if (!OperatingSystem.IsWindows()) return;
        var access = new WindowsFirewallAccess(Exe);
        Assert.True(access.IsSupported);
        var status = access.Check([39540]);
        Assert.True(status.Verdict != FirewallVerdict.Unknown, status.Error);

        using var store = WindowsFirewallStore.Open();
        var snap = store.Read();
        Assert.NotEmpty(snap.Rules); // Windows ships many inbound UDP rules (DHCP, mDNS, ...)
        Assert.All(snap.Rules, r => Assert.True(r.Protocol is FirewallRule.ProtocolUdp or FirewallRule.ProtocolAny));
        Assert.Equal(FirewallProfiles.None, snap.CurrentProfiles & ~FirewallProfiles.All);
        // Store-app rules (names are package resource strings "@{Package?ms-resource://...}") are read with their package
        Assert.All(snap.Rules.Where(r => r.Name.StartsWith("@{", StringComparison.Ordinal) && r.Name.Contains("ms-resource:", StringComparison.Ordinal)),
            r => Assert.False(string.IsNullOrEmpty(r.PackageId), r.Name));
    }

    [Fact]
    public void DetachedRuleRoundTripsThroughTheComObject()
    {
        if (!OperatingSystem.IsWindows()) return;
        // a standalone NetFwRule object, never added to the firewall: exercises every property setter the fix uses
        var rule = WindowsFirewallStore.BuildDetachedRule(Exe, FirewallHelper.RuleDescription);
        Assert.Equal(new FirewallRule(FirewallEvaluator.RuleName, true, FirewallRuleAction.Allow, Udp, Private, Exe, null, "*"), rule);
    }
}
