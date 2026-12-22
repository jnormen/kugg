using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Cli.Features.LocalServer;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Installation;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Processes;
using Kugg.Infrastructure.Storage;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Kugg.Tests.Features.Runners;

namespace Kugg.Tests.Features.Skills;

/// <summary>Tests for the unified two-tier skill library, Markdown subagent frontmatter,
/// experts-only filtering, immutable board snapshots, SkillsApi CRUD/upload security,
/// and custom non-template boards.</summary>
public sealed class SkillCatalogTests : IDisposable
{
    private readonly string _repo = TestWorkspace.NewCheckout("skill-catalog-tests-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_repo);

    [Fact]
    public void SubagentFrontmatter_ParsesModelToolsSkillsAndInfersReadOnlyAccess()
    {
        const string markdown = """
            ---
            name: security-reviewer
            description: Reviews code for security vulnerabilities.
            model: sonnet
            tools: Read, Grep, Glob
            skills:
              - owasp-review
              - dotnet-security
              - secret-detection
            ---

            # Role

            You are a senior application security engineer.
            """;

        var profile = SkillProfile.Parse(markdown);

        Assert.Equal("security-reviewer", profile.Name);
        Assert.Equal("Reviews code for security vulnerabilities.", profile.Description);
        Assert.Equal(["Read", "Grep", "Glob"], profile.AllowedTools);
        Assert.Equal(["owasp-review", "dotnet-security", "secret-detection"], profile.Skills);
        Assert.Equal(SkillProfile.ReadOnly, profile.Access);
        Assert.Contains("senior application security engineer", profile.Body);

        // Claude CLI passes --tools with Write added when the runner expects a report file.
        var tools = AgentCli.EffectiveClaudeTools(profile.AllowedTools, needsReportWrite: true);
        Assert.Equal("Read,Grep,Glob,Write", tools);
        var readOnlyTools = AgentCli.EffectiveClaudeTools(profile.AllowedTools, needsReportWrite: false);
        Assert.Equal("Read,Grep,Glob", readOnlyTools);
    }

    [Fact]
    public void SubagentFrontmatter_WithMutatingTools_InfersWriteAccess()
    {
        const string markdown = """
            ---
            name: builder-agent
            effort: HIGH
            tools: [Read, Edit, Write, Bash]
            ---

            Build the feature.
            """;

        var profile = SkillProfile.Parse(markdown);

        Assert.Equal(SkillProfile.Write, profile.Access);
        Assert.Equal("high", profile.Effort);
        Assert.Equal(["Read", "Edit", "Write", "Bash"], profile.AllowedTools);
    }

    [Fact]
    public void Effort_IsValidatedAndMappedToEachSupportedCli()
    {
        Assert.Throws<InvalidDataException>(() => SkillProfile.Parse("---\neffort: turbo\n---\nBody"));

        Assert.Equal("--effort low", AgentCli.EffortArguments("claude", "  --effort <level>", "low"));
        Assert.Equal("", AgentCli.EffortArguments("claude", "no flag here", "low"));

        Assert.Equal("--reasoning-effort high", AgentCli.EffortArguments("copilot", "  --reasoning-effort <level>", "HIGH"));
        Assert.Equal("", AgentCli.EffortArguments("copilot", "no flag here", "high"));

        Assert.Equal("-c model_reasoning_effort=medium", AgentCli.EffortArguments("codex", "  -c, --config <key=value>", "medium"));
        Assert.Equal("", AgentCli.EffortArguments("codex", "no flag here", "medium"));

        Assert.Contains("--effort low", AgentCli.Arguments("claude", "go", "u.json", "", "sonnet", "--effort low"));
        Assert.Contains("-c model_reasoning_effort=high \"go\"", AgentCli.Arguments("codex", "go", "u.json", "", "gpt-5", "-c model_reasoning_effort=high"));
        Assert.Contains("--reasoning-effort medium", AgentCli.Arguments("copilot", "go", "u.json", "", "auto", "--reasoning-effort medium"));
    }

    [Fact]
    public void Resolve_PrefersBoardOverWorkspaceOverGlobal()
    {
        var workspace = WorkspaceRepos.WorkspaceOf(_repo)!;
        // An empty board has no imported workspace copy of the packaged skills.
        var boardFolder = BoardFolders.DirectoryFor(_repo, "precedence");
        Directory.CreateDirectory(boardFolder);

        // 1. Global skill resolves first.
        var globalEntry = SkillCatalog.Resolve("review/security-review", boardFolder);
        Assert.NotNull(globalEntry);
        Assert.Equal(SkillCatalog.GlobalScope, globalEntry.Scope);

        // 2. Workspace override shadows global.
        var wsSkillDir = Path.Combine(workspace.Folder, "skills", "review", "security-review");
        Directory.CreateDirectory(wsSkillDir);
        File.WriteAllText(Path.Combine(wsSkillDir, "SKILL.md"), "---\nname: Workspace Security\n---\nWorkspace rules.\n");
        var wsEntry = SkillCatalog.Resolve("review/security-review", boardFolder);
        Assert.NotNull(wsEntry);
        Assert.Equal(SkillCatalog.WorkspaceScope, wsEntry.Scope);
        Assert.Equal("Workspace Security", wsEntry.Profile.Name);

        // 3. Board override shadows workspace.
        var boardSkillDir = Path.Combine(boardFolder, "skills", "review", "security-review");
        Directory.CreateDirectory(boardSkillDir);
        File.WriteAllText(Path.Combine(boardSkillDir, "SKILL.md"), "---\nname: Board Security\n---\nBoard rules.\n");
        var boardEntry = SkillCatalog.Resolve("review/security-review", boardFolder);
        Assert.NotNull(boardEntry);
        Assert.Equal(SkillCatalog.BoardScope, boardEntry.Scope);
        Assert.Equal("Board Security", boardEntry.Profile.Name);
    }

    [Fact]
    public void ExpertsForBoard_ReturnsOnlySkillsInsideTheExpertsFolder()
    {
        var workspace = WorkspaceRepos.WorkspaceOf(_repo)!;
        BoardInstaller.Create(_repo, "experts-check");
        var boardFolder = BoardFolders.DirectoryFor(_repo, "experts-check");

        // Add a custom workspace expert and a custom workspace non-expert.
        var wsExpert = Path.Combine(workspace.Folder, "skills", "experts", "java-architect");
        var wsOther = Path.Combine(workspace.Folder, "skills", "guidelines", "java-style");
        Directory.CreateDirectory(wsExpert);
        Directory.CreateDirectory(wsOther);
        File.WriteAllText(Path.Combine(wsExpert, "SKILL.md"), "---\nname: Java Architect\nmodel: local-advisor\ndescription: Advises on JVM services.\n---\nGive JVM advice.\n");
        File.WriteAllText(Path.Combine(wsOther, "SKILL.md"), "---\nname: Java Style\n---\nJava formatting.\n");

        var experts = SkillCatalog.ExpertsForBoard(boardFolder);

        Assert.NotEmpty(experts);
        foreach (var expert in experts)
        {
            var member = new StepMember { Id = "advisor" };
            member.Apply(expert);
            Assert.Empty(member.Models);
        }
        Assert.All(experts, e => Assert.Equal(SkillCatalog.ExpertsFolder, e.Folder));
        Assert.Contains(experts, e => e.Id == "experts/architect");
        Assert.Contains(experts, e => e.Id == "experts/analyst" && e.Profile.Access == SkillProfile.ReadOnly);
        Assert.Contains(experts, e => e.Id == "experts/product" && e.Profile.Access == SkillProfile.ReadOnly);
        Assert.Contains(experts, e => e.Id == "experts/panel" && e.Profile.Access == SkillProfile.ReadOnly);
        Assert.Contains(experts, e => e.Id == "experts/java-architect" && e.Scope == SkillCatalog.WorkspaceScope);
        Assert.DoesNotContain(experts, e => e.Id.StartsWith("workflow/", StringComparison.Ordinal));
        Assert.DoesNotContain(experts, e => e.Id == "guidelines/java-style");
        Assert.Contains("## Draft answer", SkillCatalog.Resolve(SkillCatalog.ConsultSkill, boardFolder)!.Profile.Body);
        Assert.Equal(SkillProfile.ReadOnly, SkillCatalog.Resolve("review/spec-critique", boardFolder)?.Profile.Access);
        Assert.Equal(SkillProfile.ReadOnly, SkillCatalog.Resolve("workflow/research", boardFolder)?.Profile.Access);
        Assert.Equal(SkillProfile.ReadOnly, SkillCatalog.Resolve("workflow/retrospective", boardFolder)?.Profile.Access);
        Assert.Contains("Evidence firewall", SkillCatalog.Resolve("workflow/intake", boardFolder)!.Profile.Body);
    }

    [Fact]
    public void EarlierAssignmentsKeepTheirToolsAndTravelWithTheFrozenBoard()
    {
        BoardInstaller.Create(_repo, "legacy-roles");
        var folder = BoardFolders.DirectoryFor(_repo, "legacy-roles");
        var path = Path.Combine(folder, "steps", "build.yaml");
        var before = File.ReadAllText(path);
        File.WriteAllText(path, before.Replace("skill: workflow/build", "skill: workflow/text-edit")
            .Replace("skills: [", "skills: [workflow/triage, docs/suggest-doc-modules, "));
        var version = BoardVersions.Save(_repo, "legacy-roles");
        var snapshot = BoardVersions.FolderOf(_repo, "legacy-roles", version);
        var sut = BoardDefinition.Load(snapshot);
        Assert.Equal(SkillProfile.Write, sut.ResolveSkill("workflow/text-edit")?.Profile.Access);
        Assert.Equal(["Read"], sut.ResolveSkill("workflow/triage")!.Profile.AllowedTools);
        Assert.Equal(SkillProfile.ReadOnly, sut.ResolveSkill("docs/suggest-doc-modules")?.Profile.Access);
        Assert.Contains("NEEDS_SPEC", StepPrompts.AgentInstructions(sut, sut.Steps["build"].Agents.Single()));
        Assert.StartsWith(snapshot, sut.ResolveSkill("workflow/triage")!.SkillFile);
        var local = Path.Combine(folder, "skills", "workflow", "triage");
        Directory.CreateDirectory(local);
        File.WriteAllText(Path.Combine(local, "SKILL.md"), "Owner version");
        Assert.Equal("Owner version", BoardDefinition.Load(folder).ResolveSkill("workflow/triage")!.Profile.Body);
        Assert.NotEqual("Owner version", sut.ResolveSkill("workflow/triage")!.Profile.Body);
    }

    [Fact]
    public void BoardVersions_MaterializesReferencedWorkspaceAndGlobalSkillsIntoSnapshot()
    {
        var workspace = WorkspaceRepos.WorkspaceOf(_repo)!;
        BoardInstaller.Create(_repo, "frozen");
        var boardFolder = BoardFolders.DirectoryFor(_repo, "frozen");

        // Customize a workspace skill referenced by the board before freezing a version.
        var wsSkill = Path.Combine(workspace.Folder, "skills", "guidelines", "add-feature", "SKILL.md");
        Directory.CreateDirectory(Path.GetDirectoryName(wsSkill)!);
        File.WriteAllText(wsSkill, "---\nname: Add Feature v1\n---\nVersion 1 instructions.\n");

        var version = BoardVersions.Save(_repo, "frozen");
        var snapshotDir = BoardVersions.FolderOf(_repo, "frozen", version);

        // Mutate the live workspace skill after the snapshot was taken.
        File.WriteAllText(wsSkill, "---\nname: Add Feature v2\n---\nVersion 2 instructions.\n");

        // The snapshot keeps its own frozen copy of both global and workspace skills.
        var frozenGuideline = Path.Combine(snapshotDir, "skills", "guidelines", "add-feature", "SKILL.md");
        var frozenWorkflow = Path.Combine(snapshotDir, "skills", "workflow", "build", "SKILL.md");
        Assert.True(File.Exists(frozenGuideline));
        Assert.True(File.Exists(frozenWorkflow));
        var frozen = BoardDefinition.Load(snapshotDir);
        var selector = frozen.ResolveSkill("guidelines/project-stack")!;
        Assert.True(File.Exists(Path.Combine(selector.Directory, "detect.py")));
        foreach (var stack in selector.Profile.Skills)
        {
            var entry = Assert.IsType<SkillEntry>(frozen.ResolveSkill(stack));
            Assert.StartsWith(snapshotDir, entry.SkillFile);
            Assert.Contains("GUIDE.md", entry.Files);
        }
        var prompt = StepPrompts.AgentInstructions(frozen, frozen.Steps["gate"].Agents.Single());
        Assert.Contains("guidelines/project-stack/SKILL.md", prompt);
        Assert.Contains("workflow/test-checks/results.py", prompt);
        Assert.Contains("workflow/test-checks/revision.py", prompt);
        Assert.True(File.Exists(Path.Combine(frozen.ResolveSkill("workflow/test-checks")!.Directory, "revision.py")));
        Assert.DoesNotContain("{{skill:", prompt);
        Assert.DoesNotContain("guidelines/csharp-15/SKILL.md", prompt);
        Assert.Contains("Version 1 instructions.", File.ReadAllText(frozenGuideline));
        Assert.Equal("Add Feature v1", SkillCatalog.Resolve("guidelines/add-feature", snapshotDir)?.Profile.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SavedSkillDoesNotResolveAgainstLaterGlobalAdditions(bool qualified)
    {
        var name = "fruit" + Guid.NewGuid().ToString("N");
        var folder = TestWorkspace.CreateEmptyBoard(_repo, WorkspaceRepos.WorkspaceOf(_repo)!, "orchard");
        var reference = qualified ? $"garden/{name}" : name;
        var skill = Directory.CreateDirectory(Path.Combine(folder, "skills", "garden", name));
        File.WriteAllText(Path.Combine(folder, "steps", "work.yaml"),
            $"id: work\nname: Harvest\nagents:\n  - id: worker\n    skill: {reference}\nroutes:\n  - outcome: completed\n    to: done\n");
        File.WriteAllText(Path.Combine(skill.FullName, "SKILL.md"), "---\naccess: read-only\ntools: Read\n---\nCount pears.");
        var version = BoardVersions.Save(_repo, "orchard");
        BoardDefinition Reopen() => BoardDefinition.Load(BoardVersions.Checked(_repo, "orchard", version));
        Assert.Equal("read-only", Reopen().Steps["work"].Agents.Single().Access);

        var global = Directory.CreateDirectory(Path.Combine(HomeLayout.Skills, name));
        File.WriteAllText(Path.Combine(global.FullName, "SKILL.md"), "---\naccess: write\ntools: Edit\n---\nReplace fruit.");
        var frozen = Reopen();
        var member = Assert.Single(frozen.Steps["work"].Agents);
        Assert.Equal("read-only", member.Access);
        Assert.Equal(["Read"], member.AllowedTools);
        Assert.Contains("Count pears.", StepPrompts.AgentInstructions(frozen, member));
        Assert.Equal(qualified ? "read-only" : "write", BoardDefinition.Load(folder).Steps["work"].Agents.Single().Access);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SnapshotPreservesFlatAndGroupedSkillsFromDifferentScopes(bool flatOnBoard)
    {
        var ws = WorkspaceRepos.WorkspaceOf(_repo)!;
        var board = TestWorkspace.CreateEmptyBoard(_repo, ws, "orchard");
        var flat = Directory.CreateDirectory(Path.Combine(flatOnBoard ? board : ws.Folder, "skills", "fruit")).FullName;
        var group = Directory.CreateDirectory(Path.Combine(flatOnBoard ? ws.Folder : board, "skills", "fruit", "pick")).FullName;
        File.WriteAllText(Path.Combine(flat, "SKILL.md"), "---\naccess: write\n---\nPlant trees.");
        File.WriteAllText(Path.Combine(group, "SKILL.md"), "---\naccess: read-only\n---\nCount pears.");
        var companion = Directory.CreateDirectory(Path.Combine(flat, "pick")).FullName;
        File.WriteAllText(Path.Combine(companion, "SKILL.md"), "Companion, never a member.");
        File.WriteAllText(Path.Combine(board, "steps", "work.yaml"),
            "id: work\nname: Orchard\nagents:\n  - skill: fruit\n  - skill: fruit/pick\nroutes:\n  - outcome: completed\n    to: done\n");
        static void Check(BoardDefinition definition)
        {
            var members = definition.Steps["work"].Agents;
            Assert.Equal(["write", "read-only"], members.Select(m => m.Access));
            Assert.Contains("Plant trees.", StepPrompts.AgentInstructions(definition, members[0]));
            Assert.Contains("Count pears.", StepPrompts.AgentInstructions(definition, members[1]));
            Assert.Equal("Companion, never a member.", File.ReadAllText(Path.Combine(definition.ResolveSkill("fruit")!.Directory, "pick", "SKILL.md")));
        }
        Check(BoardDefinition.Load(board));
        var version = BoardVersions.Save(_repo, "orchard");
        File.WriteAllText(Path.Combine(group, "SKILL.md"), "Changed.");
        Check(BoardDefinition.Load(BoardVersions.Checked(_repo, "orchard", version)));
    }

    [Fact]
    public void SnapshotFollowsCyclicDependenciesAndKeepsCompanionFoldersInsideFlatSkills()
    {
        BoardInstaller.Create(_repo, "cycle");
        var skills = Path.Combine(WorkspaceRepos.WorkspaceOf(_repo)!.Folder, "skills");
        var expert = Directory.CreateDirectory(Path.Combine(skills, "experts", "local")).FullName;
        var helper = Directory.CreateDirectory(Path.Combine(skills, "helper")).FullName;
        var examples = Directory.CreateDirectory(Path.Combine(helper, "examples")).FullName;
        File.WriteAllText(Path.Combine(expert, "SKILL.md"), "---\nskills: [helper]\n---\nAsk for help.");
        File.WriteAllText(Path.Combine(helper, "SKILL.md"), "---\nskills: [experts/local]\n---\nHelp.");
        File.WriteAllText(Path.Combine(examples, "SKILL.md"), "Sample companion");

        var snapshot = BoardVersions.FolderOf(_repo, "cycle", BoardVersions.Save(_repo, "cycle"));
        var frozen = SkillCatalog.ReadRoot(Path.Combine(snapshot, "skills"), SkillCatalog.BoardScope).ToDictionary(entry => entry.Id);
        Assert.Contains("experts/local", frozen.Keys);
        Assert.Contains("examples/SKILL.md", frozen["helper"].Files);
        Assert.DoesNotContain("helper/examples", frozen.Keys);
    }

    private static HttpClient SkillClient(McpDashboard dashboard)
    {
        var http = new HttpClient { BaseAddress = new Uri(dashboard.Server.Url + "api/skills/") };
        http.DefaultRequestHeaders.Add("Origin", dashboard.Server.Url.TrimEnd('/'));
        http.DefaultRequestHeaders.Add("X-Kugg-Dashboard", "workspace");
        return http;
    }

    private static async Task<HttpStatusCode> PostAsync(HttpClient http, string action, object body)
    {
        using var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await http.PostAsync(action, content, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    [Fact]
    public async Task SkillsApi_ListsSkillsAndProtectsScanAndSave()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = SkillClient(dashboard);
        var token = TestContext.Current.CancellationToken;
        var workspace = sample.Workspace.Id;
        var query = $"?workspace={Uri.EscapeDataString(workspace)}&board={Uri.EscapeDataString(sample.BoardId)}";
        using var list = JsonDocument.Parse(await http.GetStringAsync(dashboard.Server.Url + "api/skills" + query, token));
        Assert.True(list.RootElement.GetProperty("global").GetArrayLength() > 0);
        Assert.Contains("experts", list.RootElement.GetProperty("folders").EnumerateArray().Select(e => e.GetString()));

        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(http, "scan",
            new { scope = "workspace", workspace, id = "../other", run = true }));
        using var outside = new HttpClient();
        using var response = await outside.PostAsync(dashboard.Server.Url + "api/skills/scan", new StringContent("{}"), token);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        const string content = "---\nname: DB Expert\ndescription: PostgreSQL advisor.\nmodel: sonnet\ntools: Read, Grep\n---\nCheck indexes.\n";
        foreach (var id in new[] { "../escape", "experts/CON" })
            Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(http, "save", new { scope = "workspace", workspace, id, content }));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "save",
            new { scope = "workspace", workspace, id = "experts/db-expert", content }));
    }

    [Fact]
    [Trait("Category", "Smoke")]
    public async Task SkillsApi_UploadsReadsAndDeletesSkillWithCompanion()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = SkillClient(dashboard);
        var token = TestContext.Current.CancellationToken;
        var workspace = sample.Workspace.Id;
        const string skill = "java-stack/spring-boot";
        var fileUrl = $"file?scope=workspace&workspace={Uri.EscapeDataString(workspace)}&id={Uri.EscapeDataString(skill)}&file=";

        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "upload", new
        {
            scope = "workspace", workspace, folder = "java-stack",
            files = new[] { new { name = "spring-boot.md", content = "---\nname: Spring Boot\n---\nUse constructor injection.\n" } }
        }));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "upload", new
        {
            scope = "workspace", workspace, skill,
            files = new[]
            {
                new { name = "checklist.md", content = "- Check transactional boundaries.\n" },
                new { name = "example.txt", content = "Example" }
            }
        }));
        Assert.Contains("Use constructor injection.", await http.GetStringAsync(fileUrl + "SKILL.md", token));
        Assert.Contains("transactional boundaries", await http.GetStringAsync(fileUrl + "checklist.md", token));
        Assert.Equal("Example", await http.GetStringAsync(fileUrl + "example.txt", token));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "delete", new { scope = "workspace", workspace, id = skill, file = "example.txt" }));
        using var removed = await http.GetAsync(fileUrl + "example.txt", token);
        Assert.Equal(HttpStatusCode.NotFound, removed.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "delete", new { scope = "workspace", workspace, id = skill }));
        using var missing = await http.GetAsync(fileUrl + "SKILL.md", token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Theory]
    [InlineData("")]
    [InlineData("other/checklist.md")]
    public async Task InvalidOrDuplicateCompanionLeavesEntireUploadUntouched(string lastName)
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = SkillClient(dashboard);
        var path = Directory.CreateDirectory(Path.Combine(Workspaces.SkillsFolder(sample.Workspace), "audit")).FullName;
        File.WriteAllText(Path.Combine(path, "SKILL.md"), "Inspect changes");
        File.WriteAllText(Path.Combine(path, "checklist.md"), "Original");

        var status = await PostAsync(http, "upload", new
        {
            scope = "workspace", workspace = sample.Workspace.Id, skill = "audit",
            files = new[]
            {
                new { name = "checklist.md", content = "Unvalidated replacement" },
                new { name = "extra.md", content = "New" },
                new { name = lastName, content = "Invalid" }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("Original", File.ReadAllText(Path.Combine(path, "checklist.md")));
        Assert.False(File.Exists(Path.Combine(path, "extra.md")));
    }

    [Fact]
    public async Task DifferentNamesResolvingToOneSkillRejectTheBatch()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = SkillClient(dashboard);
        var status = await PostAsync(http, "upload", new
        {
            scope = "workspace", workspace = sample.Workspace.Id, folder = "team",
            files = new[]
            {
                new { name = "one.md", content = "---\nname: Code Check\n---\nFirst" },
                new { name = "two.md", content = "---\nname: code-check\n---\nSecond" }
            }
        });
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.False(File.Exists(Path.Combine(Workspaces.SkillsFolder(sample.Workspace), "team", "code-check", "SKILL.md")));
    }

    [Fact]
    public async Task UploadedSkillWithLongFolderAndNameCanBeEdited()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = SkillClient(dashboard);
        var workspace = sample.Workspace.Id;
        var folder = new string('a', 60);
        var name = new string('b', 60);
        var id = $"{folder}/{name}";
        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "upload", new
        {
            scope = "workspace", workspace, folder, files = new[] { new { name = name + ".md", content = "First" } }
        }));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "save",
            new { scope = "workspace", workspace, id, original = "First", content = "Updated" }));
        Assert.Equal("Updated", File.ReadAllText(Path.Combine(Workspaces.SkillsFolder(sample.Workspace), folder, name, "SKILL.md")));
    }

    [Fact]
    public async Task UploadRejectsIdsThatCannotBeReadBack()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = SkillClient(dashboard);
        var folder = new string('a', 100);
        var name = new string('b', 60);
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(http, "upload", new
        {
            scope = "workspace", workspace = sample.Workspace.Id, folder,
            files = new[] { new { name = name + ".md", content = "Invalid" } }
        }));
        Assert.False(File.Exists(Path.Combine(Workspaces.SkillsFolder(sample.Workspace), folder, name, "SKILL.md")));
    }

    [Fact]
    public async Task SkillsApi_PreventsCategoryAndFlatSkillFromHidingEachOther()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = SkillClient(dashboard);
        var workspace = sample.Workspace.Id;
        const string category = "java-stack";
        const string content = "---\nname: Java Stack\n---\nA flat skill.\n";
        var path = Path.Combine(Workspaces.SkillsFolder(sample.Workspace), category);
        var child = Directory.CreateDirectory(Path.Combine(path, "spring-boot")).FullName;
        File.WriteAllText(Path.Combine(child, "SKILL.md"), "Child");
        File.WriteAllText(Path.Combine(child, "checklist.md"), "Original");

        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(http, "delete", new { scope = "workspace", workspace, id = category }));
        Assert.Equal(HttpStatusCode.NotFound, await PostAsync(http, "delete",
            new { scope = "workspace", workspace, id = category, file = "spring-boot/checklist.md" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await PostAsync(http, "save", new { scope = "workspace", workspace, id = category, content }));
        Assert.Equal(HttpStatusCode.BadRequest, await PostAsync(http, "upload",
            new { scope = "workspace", workspace, files = new[] { new { name = "java-stack.md", content } } }));
        Assert.False(File.Exists(Path.Combine(path, "SKILL.md")));
        Assert.Equal("Original", File.ReadAllText(Path.Combine(child, "checklist.md")));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "save", new { scope = "workspace", workspace, id = "solitary", content }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await PostAsync(http, "save",
            new { scope = "workspace", workspace, id = "solitary/child", content }));
        Assert.Equal(HttpStatusCode.OK, await PostAsync(http, "delete", new { scope = "workspace", workspace, id = "solitary" }));
    }

    [Fact]
    public async Task CustomNonTemplateBoard_RunsWorkspaceSubagentSkillEndToEnd()
    {
        // Per kugg/AGENTS.md: verify a completely custom board (arbitrary step IDs and workspace skills).
        using var sample = await SampleRepository.CreateAsync(("triage", "audit"), ("audit", "done"));
        var wsSkillDir = Path.Combine(sample.Workspace.Folder, "skills", "custom", "security-subagent");
        Directory.CreateDirectory(wsSkillDir);
        File.WriteAllText(Path.Combine(wsSkillDir, "SKILL.md"), """
            ---
            name: Custom Security Subagent
            description: Audits custom board changes.
            model: sonnet
            effort: high
            tools: Read, Grep, Glob
            skills:
              - review/security-review
            ---

            # Audit
            Check authentication and secrets.
            """);

        var boardFolder = BoardFolders.DirectoryFor(sample.Repo, SampleRepository.Key);
        File.WriteAllText(Path.Combine(boardFolder, "steps", "audit.yaml"), """
            id: audit
            name: Security Audit
            agents:
              - id: auditor
                skill: custom/security-subagent
            routes:
              - outcome: CLEAN
                when: No issues found.
                to: done
              - outcome: FIX
                when: Issues found.
                to: triage
            """);

        var loaded = BoardDefinition.Load(boardFolder);
        var auditor = loaded.Steps["audit"].Agents.Single();
        Assert.Equal("Custom Security Subagent", auditor.Name);
        Assert.Equal(SkillProfile.ReadOnly, auditor.Access);
        Assert.Empty(auditor.Models);
        Assert.Equal(["Read", "Grep", "Glob"], auditor.AllowedTools);
        Assert.Contains("review/security-review", auditor.Skills);

        var prompt = StepPrompts.AgentInstructions(loaded, auditor);
        Assert.Contains("Check authentication and secrets.", prompt);
        Assert.Contains("review/security-review/SKILL.md", prompt);

        // Run a card all the way through the custom board using ScriptedAgent.
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo, runnerLease: TimeSpan.FromMinutes(1));
        using var http = new HttpClient();
        var token = TestContext.Current.CancellationToken;
        var created = await dashboard.Client.CallToolAsync("create_card",
            new Dictionary<string, object?> { ["board"] = sample.BoardId, ["request"] = "Audit login flow", ["repo"] = sample.Repo, ["cli"] = "claude" },
            cancellationToken: token);
        var cardId = JsonDocument.Parse(((ModelContextProtocol.Protocol.TextContentBlock)created.Content.Single()).Text)
            .RootElement.GetProperty("card").GetString()!;

        var agent = new LocalScriptedAgent(("Triage complete.", "completed"), ("No findings.", "CLEAN"));
        var runner = new RemoteRunner(http, dashboard.Server.Url, new ProcessRunner(), NullLogger.Instance)
        {
            Agents = _ => agent,
            Clis = ["claude"],
            PulseEvery = TimeSpan.FromMilliseconds(100),
        };

        Assert.True(await runner.RunOnceAsync(20, token));
        Assert.True(await runner.RunOnceAsync(20, token));

        var finished = await RunnerQueueTests.UntilAsync(sample, cardId, card => card.Ended != null, seconds: 15);
        Assert.Equal("done", finished.Stage);
        Assert.Equal(2, finished.Steps.Count);
        Assert.Equal(SkillProfile.ReadOnly, finished.Steps[1].Access);
        Assert.Equal(["Read", "Grep", "Glob"], agent.CapturedTools[1]);
        Assert.Equal("high", agent.CapturedEfforts[1]);
        Assert.Contains("Time budget for this step:", agent.CapturedPrompts[1]);
        Assert.Contains("## Harness issues", agent.CapturedPrompts[1]);
    }

    private sealed class LocalScriptedAgent(params (string Report, string Outcome)[] script) : IAgentRunner
    {
        private int _index;
        public List<IReadOnlyList<string>?> CapturedTools { get; } = [];
        public List<string?> CapturedEfforts { get; } = [];
        public List<string> CapturedPrompts { get; } = [];
        public string Tool => "claude";

        public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken cancellationToken)
        {
            var turn = Interlocked.Increment(ref _index) - 1;
            var entry = script[Math.Min(turn, script.Length - 1)];
            var promptText = await File.ReadAllTextAsync(options.PromptFile, cancellationToken);
            lock (CapturedTools)
            {
                CapturedTools.Add(options.AllowedTools);
                CapturedEfforts.Add(options.Effort);
                CapturedPrompts.Add(promptText);
            }
            var file = options.ReportFile ?? throw new InvalidOperationException("No report file.");
            await File.WriteAllTextAsync(file, entry.Report, cancellationToken);
            await File.WriteAllTextAsync(file + ".outcome", entry.Outcome, cancellationToken);
            return 0;
        }
    }
}
