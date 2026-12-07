using System.ComponentModel;
using System.Diagnostics;

namespace VrMocapBox.Runtime;

public enum FirewallFixResult
{
    /// <summary>Inbound UDP now reaches the program on private networks.</summary>
    Done,
    /// <summary>The program's rules were fixed, but something else (another rule, "block all", policy) still blocks it.</summary>
    StillBlocked,
    /// <summary>The user declined the UAC prompt; nothing changed.</summary>
    Cancelled,
    Failed,
    Unsupported,
}

public sealed record FirewallFixOutcome(FirewallFixResult Result, int ExitCode = 0, string? Error = null);

/// <summary>
/// What a front end needs for the firewall: a read-only check (blocking, call it off the UI thread), the one-click fix (an elevated
/// helper process behind a UAC prompt). Implemented by <see cref="WindowsFirewallAccess"/>; tests and
/// smoke runs substitute their own.
/// </summary>
public interface IFirewallAccess
{
    /// <summary>False when there is no Windows Firewall (not Windows): front ends hide the feature.</summary>
    bool IsSupported { get; }

    /// <summary>The program the rules are about (null when it cannot be determined, e.g. started through <c>dotnet app.dll</c>).</summary>
    string? ProgramPath { get; }

    /// <summary>Checks the firewall for <see cref="ProgramPath"/> and the given listening UDP ports. Never throws.</summary>
    FirewallStatus Check(IReadOnlyCollection<int> ports);

    /// <summary>Runs the fix elevated (UAC prompt) and waits for it. Never throws.</summary>
    Task<FirewallFixOutcome> AllowAsync(CancellationToken cancellationToken = default);
}

/// <summary>The real Windows Firewall, through <see cref="WindowsFirewallStore"/> (read) and <see cref="FirewallHelper"/> (elevated fix).</summary>
public sealed class WindowsFirewallAccess : IFirewallAccess
{
    private const int ErrorCancelled = 1223; // ERROR_CANCELLED: the user declined the UAC prompt
    private static readonly TimeSpan HelperTimeout = TimeSpan.FromMinutes(2);

    /// <param name="programPath">The program to allow; default: this process (<see cref="FirewallHelper.CurrentProgramPath"/>). The elevated
    /// helper is this same executable, so a different path only makes sense for checks.</param>
    public WindowsFirewallAccess(string? programPath = null) => ProgramPath = programPath ?? FirewallHelper.CurrentProgramPath();

    public bool IsSupported => OperatingSystem.IsWindows();
    public string? ProgramPath { get; }

    public FirewallStatus Check(IReadOnlyCollection<int> ports)
    {
        var portList = ports.ToList();
        if (!IsSupported) return FirewallStatus.NotSupported;
        if (ProgramPath is null) return FirewallStatus.Failed(L.T("runtime.firewall.no_program_path"), portList);
        try
        {
            using var store = WindowsFirewallStore.Open();
            return FirewallEvaluator.Evaluate(store.Read(), ProgramPath, portList);
        }
        catch (Exception ex) { return FirewallStatus.Failed(ex.Message, portList); }
    }

    public async Task<FirewallFixOutcome> AllowAsync(CancellationToken cancellationToken = default)
    {
        if (!IsSupported || ProgramPath is null) return new(FirewallFixResult.Unsupported);
        Process? process;
        try
        {
            // The helper is this program itself, elevated: it always allows its own path (never a path passed on the command line).
            process = Process.Start(new ProcessStartInfo(ProgramPath, FirewallHelper.AllowArgument) { UseShellExecute = true, Verb = "runas" });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled) { return new(FirewallFixResult.Cancelled); }
        catch (Exception ex) { return new(FirewallFixResult.Failed, Error: ex.Message); }
        if (process is null) return new(FirewallFixResult.Failed);
        using (process)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(HelperTimeout);
            try { await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return new(FirewallFixResult.Failed, Error: L.T("runtime.firewall.helper_timeout")); }
            try { return FirewallHelper.OutcomeFromExitCode(process.ExitCode); }
            catch (Exception ex) { return new(FirewallFixResult.Failed, Error: ex.Message); }
        }
    }
}

/// <summary>
/// The elevated side of the fix. A front end that supports the fix starts its own executable with <see cref="AllowArgument"/> as the
/// only argument (verb <c>runas</c>) and calls <see cref="RunAllow"/> from <c>Main</c> before anything else; the exit code tells the
/// result (<see cref="OutcomeFromExitCode"/>).
/// </summary>
public static class FirewallHelper
{
    public const string AllowArgument = "--firewall-allow-udp";

    public const int ExitAllowed = 0;
    public const int ExitStillBlocked = 2;
    public const int ExitError = 3;
    public const int ExitUnsupported = 4;
    public const int ExitAccessDenied = 5;

    /// <summary>Description of the added rule, as shown in the Windows Firewall console (not localized: the rule outlives the UI language).</summary>
    public const string RuleDescription = "Lets VrMocapBox receive motion data (VMC / OSC over UDP) on private networks. Added by VrMocapBox.";

    /// <summary>This process's executable, or null when it is the dotnet host (a rule for dotnet.exe would allow every .NET program).</summary>
    public static string? CurrentProgramPath()
    {
        string? path = Environment.ProcessPath;
        if (string.IsNullOrEmpty(path)) return null;
        return string.Equals(Path.GetFileNameWithoutExtension(path), "dotnet", StringComparison.OrdinalIgnoreCase) ? null : path;
    }

    /// <summary>
    /// Applies <see cref="FirewallEvaluator.PlanFix"/> for <paramref name="programPath"/> (must run elevated), then re-reads the firewall.
    /// Returns <see cref="ExitAllowed"/> when inbound UDP reaches the program on private networks afterwards.
    /// </summary>
    public static int RunAllow(string? programPath)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(programPath)) return ExitUnsupported;
        try
        {
            using var store = WindowsFirewallStore.Open();
            var plan = FirewallEvaluator.PlanFix(store.Read(), programPath);
            if (plan.HasChanges) store.Apply(plan, programPath, RuleDescription);
            var after = store.Read();
            return FirewallEvaluator.IsAllowed(after, FirewallEvaluator.TargetProfile, programPath, null) ? ExitAllowed : ExitStillBlocked;
        }
        catch (UnauthorizedAccessException) { return ExitAccessDenied; }
        catch (Exception) { return ExitError; }
    }

    public static FirewallFixOutcome OutcomeFromExitCode(int exitCode) => exitCode switch
    {
        ExitAllowed => new(FirewallFixResult.Done),
        ExitStillBlocked => new(FirewallFixResult.StillBlocked, exitCode),
        ExitUnsupported => new(FirewallFixResult.Unsupported, exitCode),
        ExitAccessDenied => new(FirewallFixResult.Failed, exitCode, L.T("runtime.firewall.result.access_denied")),
        _ => new(FirewallFixResult.Failed, exitCode),
    };
}

/// <summary>Localized texts of the firewall check and fix (keys <c>runtime.firewall.*</c>). Front ends only display them.</summary>
public static class FirewallTexts
{
    public static string ProfileNames(FirewallProfiles profiles)
        => string.Join(L.T("runtime.firewall.separator"), FirewallEvaluator.Split(profiles).Select(p => p switch
        {
            FirewallProfiles.Domain => L.T("runtime.firewall.profile.domain"),
            FirewallProfiles.Private => L.T("runtime.firewall.profile.private"),
            _ => L.T("runtime.firewall.profile.public"),
        }));

    /// <summary>
    /// The status in short lines: whether remote data gets through, the current network type, whether the program is allowed; when the
    /// data is blocked on a network that is not private, a line to edit the rules by hand (the one-click fix only covers private networks).
    /// </summary>
    public static IReadOnlyList<string> StatusLines(FirewallStatus s)
    {
        switch (s.Verdict)
        {
            case FirewallVerdict.NotSupported: return [L.T("runtime.firewall.summary.not_supported")];
            case FirewallVerdict.Unknown: return [L.F("runtime.firewall.summary.unknown", s.Error ?? "")];
        }
        var lines = new List<string>
        {
            L.T(s.Verdict switch
            {
                FirewallVerdict.Allowed or FirewallVerdict.FirewallOff => "runtime.firewall.status.allowed",
                _ => "runtime.firewall.status.blocked",
            }),
            L.F("runtime.firewall.status.network", s.CurrentProfiles == FirewallProfiles.None ? L.T("runtime.firewall.status.unknown") : ProfileNames(s.CurrentProfiles)),
        };
        if (s.Verdict != FirewallVerdict.FirewallOff) lines.Add(L.F("runtime.firewall.status.program", AllowedValue(s)));
        if (s.NeedsAttention && s.CurrentProfiles != FirewallProfiles.None && (s.CurrentProfiles & FirewallEvaluator.TargetProfile) == 0)
            lines.Add(L.F("runtime.firewall.status.edit_manually", ProfileNames(s.CurrentProfiles)));
        return lines;
    }

    private static string AllowedValue(FirewallStatus s) => s.Verdict switch
    {
        FirewallVerdict.NonPrivateNetwork => L.F("runtime.firewall.status.only", ProfileNames(FirewallEvaluator.TargetProfile)),
        FirewallVerdict.Allowed when s.BlockedProfiles != FirewallProfiles.None && (FirewallProfiles.All & ~s.BlockedProfiles) != FirewallProfiles.None
            => L.F("runtime.firewall.status.only", ProfileNames(FirewallProfiles.All & ~s.BlockedProfiles)),
        FirewallVerdict.Allowed => L.T("runtime.firewall.status.yes"),
        _ => L.T("runtime.firewall.status.no"),
    };

    /// <summary>The full status (the Tools menu check): <see cref="StatusLines"/> and the rules for all programs that block it too.</summary>
    public static string Summary(FirewallStatus s)
    {
        var lines = StatusLines(s).ToList();
        if (s.Verdict == FirewallVerdict.NotAllowed && s.OtherBlockingRuleNames.Count > 0)
            lines.Add(L.F("runtime.firewall.summary.other_rules", string.Join(L.T("runtime.firewall.separator"), s.OtherBlockingRuleNames)));
        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>What the fix will change, for the confirmation before the UAC prompt.</summary>
    public static string FixConfirmation(FirewallStatus s, string programPath)
    {
        string nl = Environment.NewLine;
        string text = L.T("runtime.firewall.confirm.intro") + nl + nl + L.F("runtime.firewall.confirm.add_rule", FirewallEvaluator.RuleName);
        if (s.HasProgramBlockRules) text += nl + L.T("runtime.firewall.confirm.unblock");
        text += nl + L.F("runtime.firewall.summary.program", programPath);
        if ((s.CurrentProfiles & FirewallEvaluator.TargetProfile) == 0) text += nl + nl + L.T("runtime.firewall.confirm.non_private_note");
        return text + nl + nl + L.T("runtime.firewall.confirm.tail");
    }

    /// <summary>One line about how the fix went (the front end adds the re-checked <see cref="Summary"/>).</summary>
    public static string FixResult(FirewallFixOutcome o) => o.Result switch
    {
        FirewallFixResult.Done => L.T("runtime.firewall.result.done"),
        FirewallFixResult.StillBlocked => L.T("runtime.firewall.result.still_blocked"),
        FirewallFixResult.Cancelled => L.T("runtime.firewall.result.cancelled"),
        FirewallFixResult.Unsupported => L.T("runtime.firewall.result.unsupported"),
        _ => o.Error is { Length: > 0 } e ? L.F("runtime.firewall.result.failed_error", e) : L.F("runtime.firewall.result.failed", o.ExitCode),
    };
}
