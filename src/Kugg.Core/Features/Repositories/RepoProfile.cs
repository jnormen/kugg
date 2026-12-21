using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kugg.Features.Repositories;

/// <summary>A front end found in the repo: its kind (React, Vue, …), folder relative to the repo root
/// and the command that runs its tests, if it has one.</summary>
public sealed record Frontend(string Kind, string Directory, string? TestCommand);

/// <summary>
/// What the factory knows about a repo before any agent runs: the .NET solution, target frameworks,
/// test projects, Aspire, Blazor and any JavaScript front end. Read deterministically from the files
/// (csproj, package.json) so two runs on the same repo always agree.
/// </summary>
public sealed record RepoProfile(
    string Name,
    IReadOnlyList<string> Solutions,
    IReadOnlyList<string> TargetFrameworks,
    IReadOnlyList<string> TestProjects,
    IReadOnlyList<string> TestFrameworks,
    bool HasAspire,
    bool HasBlazor,
    IReadOnlyList<Frontend> Frontends,
    IReadOnlyList<string> TestCommands,
    IReadOnlyList<string> ConventionFiles)
{
    /// <summary>Folders never worth scanning: build output, dependencies and VCS.</summary>
    private static readonly HashSet<string> SkippedDirectories =
    [
        with(StringComparer.OrdinalIgnoreCase),
        ".git", "bin", "obj", "node_modules", "dist", "build", "out", ".vs", ".idea", "artifacts",
        "packages", "TestResults", "coverage", ".next", ".nuxt",
    ];

    private static readonly string[] ConventionCandidates =
    [
        "AGENTS.md", "CLAUDE.md", ".editorconfig", "Directory.Build.props", "Directory.Packages.props",
        "global.json", ".github/copilot-instructions.md",
    ];

    private static readonly (string Package, string Kind)[] FrontendPackages =
    [
        ("next", "React (Next.js)"), ("react", "React"), ("nuxt", "Vue (Nuxt)"), ("vue", "Vue"),
        ("@angular/core", "Angular"), ("svelte", "Svelte"),
    ];

    private static readonly Regex TargetFrameworkPattern =
        new(@"<TargetFrameworks?>\s*([^<]+?)\s*</TargetFrameworks?>", RegexOptions.Compiled);

    public bool HasFrontend => HasBlazor || Frontends.Count > 0;

    // Board installation only needs one bit. Stop at the first positive match.
    internal static bool ContainsFrontend(string root) => Walk(root, maxDepth: 6).Any(path =>
        path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && UsesBlazor(File.ReadAllText(path)) ||
        Path.GetFileName(path).Equals("package.json", StringComparison.OrdinalIgnoreCase) && ReadFrontend(root, path) != null);

    private static bool UsesBlazor(string text) =>
        text.Contains("Microsoft.NET.Sdk.BlazorWebAssembly", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("Microsoft.AspNetCore.Components", StringComparison.OrdinalIgnoreCase);

    public static RepoProfile Inspect(string root)
    {
        var files = Walk(root, maxDepth: 6).ToList();
        string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

        var solutions = files
            .Where(f => f.EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            .Select(Relative).Order(StringComparer.Ordinal).ToList();

        var frameworks = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var testProjects = new List<string>();
        var testFrameworks = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var hasAspire = false;
        var hasBlazor = files.Any(f => f.EndsWith(".razor", StringComparison.OrdinalIgnoreCase));

        foreach (var project in files.Where(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)))
        {
            var text = File.ReadAllText(project);
            foreach (Match match in TargetFrameworkPattern.Matches(text))
                foreach (var tfm in match.Groups[1].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    frameworks.Add(tfm);

            hasAspire |= text.Contains("Aspire.AppHost.Sdk", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Aspire.Hosting.AppHost", StringComparison.OrdinalIgnoreCase);
            hasBlazor |= UsesBlazor(text);

            var found = TestFrameworksIn(text);
            if (found.Count > 0 || text.Contains("<IsTestProject>true</IsTestProject>", StringComparison.OrdinalIgnoreCase))
            {
                testProjects.Add(Relative(project));
                testFrameworks.UnionWith(found);
            }
        }

        var frontends = files
            .Where(f => Path.GetFileName(f).Equals("package.json", StringComparison.OrdinalIgnoreCase))
            .Select(f => ReadFrontend(root, f))
            .OfType<Frontend>()
            .OrderBy(f => f.Directory, StringComparer.Ordinal)
            .ToList();

        var testCommands = new List<string>();
        if (testProjects.Count > 0)
            testCommands.Add(solutions.Count == 1 ? $"dotnet test {solutions[0]}" : "dotnet test");
        testCommands.AddRange(frontends.Where(f => f.TestCommand is not null)
            .Select(f => f.Directory == "." ? f.TestCommand! : $"cd {f.Directory} && {f.TestCommand}"));

        var conventions = ConventionCandidates.Where(c => File.Exists(Path.Combine(root, c))).ToList();

        return new RepoProfile(new DirectoryInfo(root).Name, solutions, [.. frameworks], testProjects,
            [.. testFrameworks], hasAspire, hasBlazor, frontends, testCommands, conventions);
    }

    private static List<string> TestFrameworksIn(string project)
    {
        var found = new List<string>();
        if (project.Contains("\"xunit.v3", StringComparison.OrdinalIgnoreCase)) found.Add("xUnit v3");
        else if (project.Contains("\"xunit", StringComparison.OrdinalIgnoreCase)) found.Add("xUnit");
        if (project.Contains("\"NUnit", StringComparison.OrdinalIgnoreCase)) found.Add("NUnit");
        if (project.Contains("\"MSTest", StringComparison.OrdinalIgnoreCase)) found.Add("MSTest");
        if (project.Contains("\"TUnit", StringComparison.OrdinalIgnoreCase)) found.Add("TUnit");
        if (project.Contains("\"NSubstitute", StringComparison.OrdinalIgnoreCase)) found.Add("NSubstitute");
        if (project.Contains("\"Moq", StringComparison.OrdinalIgnoreCase)) found.Add("Moq");
        return found;
    }

    private static Frontend? ReadFrontend(string root, string packageJson)
    {
        using var document = ReadJson(packageJson);
        if (document is not { RootElement: { ValueKind: JsonValueKind.Object } package })
            return null;

        bool Has(string section, string name) =>
            package.TryGetProperty(section, out var deps) && deps.ValueKind == JsonValueKind.Object && deps.TryGetProperty(name, out _);

        var kind = FrontendPackages
            .Where(p => Has("dependencies", p.Package) || Has("devDependencies", p.Package))
            .Select(p => p.Kind)
            .FirstOrDefault();

        var scripts = package.TryGetProperty("scripts", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
        bool HasScript(string name) => scripts.ValueKind == JsonValueKind.Object && scripts.TryGetProperty(name, out _);

        // A package.json without a UI framework is only a front end when it builds something.
        if (kind is null && !HasScript("build"))
            return null;

        var directory = Path.GetDirectoryName(packageJson)!;
        var manager = File.Exists(Path.Combine(directory, "pnpm-lock.yaml")) ? "pnpm"
            : File.Exists(Path.Combine(directory, "yarn.lock")) ? "yarn"
            : "npm";
        var relative = Path.GetRelativePath(root, directory).Replace('\\', '/');
        return new Frontend(kind ?? "Web front end", relative, HasScript("test") ? $"{manager} test" : null);
    }

    private static JsonDocument? ReadJson(string path)
    {
        try { return JsonDocument.Parse(File.ReadAllText(path)); }
        catch (JsonException) { return null; }
    }

    private static IEnumerable<string> Walk(string directory, int maxDepth)
    {
        IEnumerable<string> files;
        IEnumerable<string> children;
        try
        {
            files = Directory.EnumerateFiles(directory).ToList();
            children = Directory.EnumerateDirectories(directory).ToList();
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            yield break;
        }

        foreach (var file in files)
            yield return file;
        if (maxDepth == 0)
            yield break;
        foreach (var child in children.Where(c => !SkippedDirectories.Contains(Path.GetFileName(c))))
            foreach (var file in Walk(child, maxDepth - 1))
                yield return file;
    }
}
