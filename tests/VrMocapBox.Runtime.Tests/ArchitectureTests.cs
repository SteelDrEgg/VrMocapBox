using System.Xml.Linq;

namespace VrMocapBox.Runtime.Tests;

/// <summary>
/// Guards the documented module layout: every project under src/ has a README.md, and project references follow the layering
/// rules stated in docs/development.md and the per-project READMEs. Pure file inspection (parses the .csproj files).
/// </summary>
public class ArchitectureTests
{
    private sealed record ProjectInfo(string Name, string Dir, IReadOnlyList<string> ProjectRefs, IReadOnlyList<string> Packages);

    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly IReadOnlyList<ProjectInfo> Projects = LoadProjects();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VrMocapBox.slnx"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("VrMocapBox.slnx not found above " + AppContext.BaseDirectory);
    }

    private static IReadOnlyList<ProjectInfo> LoadProjects()
    {
        var src = Path.Combine(RepoRoot, "src");
        var result = new List<ProjectInfo>();
        foreach (var csproj in Directory.EnumerateFiles(src, "*.csproj", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, csproj).Replace('\\', '/');
            if (rel.Split('/').Any(p => p is "bin" or "obj")) continue;
            var doc = XDocument.Load(csproj);
            var projectRefs = doc.Descendants("ProjectReference")
                .Select(e => (string?)e.Attribute("Include"))
                .Where(s => !string.IsNullOrEmpty(s))
                .Select(s => Path.GetFileNameWithoutExtension(s!.Replace('\\', '/')))
                .ToList();
            var packages = doc.Descendants("PackageReference")
                .Select(e => (string?)e.Attribute("Include") ?? (string?)e.Attribute("Update"))
                .Where(s => !string.IsNullOrEmpty(s))
                .Select(s => s!)
                .ToList();
            result.Add(new ProjectInfo(Path.GetFileNameWithoutExtension(csproj), Path.GetDirectoryName(csproj)!, projectRefs, packages));
        }
        return result;
    }

    private static bool IsAdapter(string name) => name.StartsWith("VrMocapBox.Adapters.", StringComparison.Ordinal);
    private static bool IsUiPackage(string package) =>
        package.StartsWith("Avalonia", StringComparison.OrdinalIgnoreCase) || package.StartsWith("CommunityToolkit", StringComparison.OrdinalIgnoreCase);

    private static ProjectInfo Get(string name) => Projects.Single(p => p.Name == name);

    private static void AssertNoViolations(List<string> violations)
        => Assert.True(violations.Count == 0, Environment.NewLine + string.Join(Environment.NewLine, violations));

    [Fact]
    public void Expected_projects_are_found()
    {
        // Sanity check that discovery works (a broken root lookup would make the other tests vacuous).
        foreach (var name in new[] { "Core", "Osc", "OscTransport", "Adapters.Vmc", "Adapters.Vmb", "Adapters.SteamVR", "Adapters.Vmt", "Adapters.IFacialMocap", "Adapters.PaperTracker", "Runtime", "App", "Cli" })
            Assert.Contains(Projects, p => p.Name == "VrMocapBox." + name);
    }

    [Fact]
    public void Every_src_project_has_a_readme()
    {
        var violations = Projects
            .Where(p => !File.Exists(Path.Combine(p.Dir, "README.md")))
            .Select(p => $"{p.Name}: missing README.md in {Path.GetRelativePath(RepoRoot, p.Dir)} (see the 开发约定 section of docs/development.md)")
            .ToList();
        AssertNoViolations(violations);
    }

    [Fact]
    public void Core_and_Osc_are_leaf_projects()
    {
        // Core and Osc reference neither each other nor anything above them, and have no package dependencies.
        var violations = new List<string>();
        foreach (var name in new[] { "VrMocapBox.Core", "VrMocapBox.Osc" })
        {
            var p = Get(name);
            violations.AddRange(p.ProjectRefs.Select(r => $"{name} must not reference project {r}"));
            violations.AddRange(p.Packages.Select(pkg => $"{name} must not reference package {pkg}"));
        }
        AssertNoViolations(violations);
    }

    [Fact]
    public void OscTransport_only_references_Core_and_Osc()
    {
        var p = Get("VrMocapBox.OscTransport");
        var violations = p.ProjectRefs.Where(r => r is not ("VrMocapBox.Core" or "VrMocapBox.Osc")).Select(r => $"{p.Name} must not reference {r}").ToList();
        violations.AddRange(p.Packages.Select(pkg => $"{p.Name} must not reference package {pkg}"));
        AssertNoViolations(violations);
    }

    [Fact]
    public void Osc_adapters_only_reference_Core_Osc_and_OscTransport()
    {
        var violations = new List<string>();
        foreach (var name in new[] { "VrMocapBox.Adapters.Vmc", "VrMocapBox.Adapters.Vmb" })
        {
            var p = Get(name);
            violations.AddRange(p.ProjectRefs.Where(r => r is not ("VrMocapBox.Core" or "VrMocapBox.Osc" or "VrMocapBox.OscTransport")).Select(r => $"{name} must not reference {r}"));
        }
        AssertNoViolations(violations);
    }

    [Fact]
    public void Adapters_do_not_reference_application_layers()
    {
        var banned = new[] { "VrMocapBox.Runtime", "VrMocapBox.App", "VrMocapBox.Cli" };
        var violations = new List<string>();
        foreach (var p in Projects.Where(p => IsAdapter(p.Name)))
        {
            violations.AddRange(p.ProjectRefs.Where(banned.Contains).Select(r => $"{p.Name} must not reference {r}"));
            violations.AddRange(p.Packages.Where(IsUiPackage).Select(pkg => $"{p.Name} must not reference UI package {pkg}"));
        }
        AssertNoViolations(violations);
    }

    [Fact]
    public void Adapters_only_reference_each_other_where_documented()
    {
        // The only allowed adapter -> adapter reference: Adapters.Vmt reuses the shared OpenVR connection of Adapters.SteamVR.
        var allowed = new Dictionary<string, string[]>
        {
            ["VrMocapBox.Adapters.Vmt"] = ["VrMocapBox.Adapters.SteamVR"],
        };
        var violations = new List<string>();
        foreach (var p in Projects.Where(p => IsAdapter(p.Name)))
        {
            var ok = allowed.GetValueOrDefault(p.Name) ?? [];
            violations.AddRange(p.ProjectRefs.Where(r => IsAdapter(r) && !ok.Contains(r)).Select(r => $"{p.Name} must not reference adapter {r}"));
        }
        AssertNoViolations(violations);
    }

    [Fact]
    public void Runtime_has_no_UI_dependencies()
    {
        var p = Get("VrMocapBox.Runtime");
        var violations = new List<string>();
        violations.AddRange(p.ProjectRefs.Where(r => r is "VrMocapBox.App" or "VrMocapBox.Cli").Select(r => $"{p.Name} must not reference {r}"));
        violations.AddRange(p.Packages.Where(IsUiPackage).Select(pkg => $"{p.Name} must not reference UI package {pkg}"));
        AssertNoViolations(violations);
    }

    [Fact]
    public void Nothing_references_App_or_Cli_and_only_App_uses_UI_packages()
    {
        var violations = new List<string>();
        foreach (var p in Projects)
        {
            violations.AddRange(p.ProjectRefs.Where(r => r is "VrMocapBox.App" or "VrMocapBox.Cli").Select(r => $"{p.Name} must not reference {r}"));
            if (p.Name != "VrMocapBox.App")
                violations.AddRange(p.Packages.Where(IsUiPackage).Select(pkg => $"{p.Name} must not reference UI package {pkg} (only VrMocapBox.App may)"));
        }
        AssertNoViolations(violations);
    }
}
