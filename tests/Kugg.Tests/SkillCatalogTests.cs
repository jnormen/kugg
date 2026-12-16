using System.Net;
using System.Text;
using System.Text.Json;
using Kugg.Boards;
using Kugg.Engine;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kugg.Tests;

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
        Assert.Equal(["sonnet"], profile.Models);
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
        File.WriteAllText(Path.Combine(wsExpert, "SKILL.md"), "---\nname: Java Architect\ndescription: Advises on JVM services.\n---\nGive JVM advice.\n");
        File.WriteAllText(Path.Combine(wsOther, "SKILL.md"), "---\nname: Java Style\n---\nJava formatting.\n");

        var experts = SkillCatalog.ExpertsForBoard(boardFolder);

        Assert.NotEmpty(experts);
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
    public void BoardVersions_MaterializesReferencedWorkspaceAndGlobalSkillsIntoSnapshot()
    {
        var workspace = WorkspaceRepos.WorkspaceOf(_repo)!;
        BoardInstaller.Create(_repo, "frozen");
        var boardFolder = BoardFolders.DirectoryFor(_repo, "frozen");

        // Customize a workspace skill referenced by the board before freezing a version.
        var wsSkill = Path.Combine(workspace.Folder, "skills", "guidelines", "add-feature", "SKILL.md");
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

    [Fact]
    public async Task SkillsApi_SupportsCreateUploadCompanionReadDeleteAndRejectsTraversal()
    {
        using var sample = await SampleRepository.CreateAsync(("work", "done"));
        await using var dashboard = await McpDashboard.StartAsync(sample.Repo);
        using var http = new HttpClient();
        var token = TestContext.Current.CancellationToken;
        var origin = dashboard.Server.Url.TrimEnd('/');

        async Task<HttpResponseMessage> Post(string path, object body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, dashboard.Server.Url + path)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            req.Headers.Add("Origin", origin);
            req.Headers.Add("X-Kugg-Dashboard", "workspace");
            return await http.SendAsync(req, token);
        }

        // 1. List returns global and workspace groups with default folders.
        var listText = await http.GetStringAsync($"{dashboard.Server.Url}api/skills?workspace={Uri.EscapeDataString(sample.Workspace.Id)}&board={Uri.EscapeDataString(sample.BoardId)}", token);
        using var listDoc = JsonDocument.Parse(listText);
        Assert.True(listDoc.RootElement.GetProperty("global").GetArrayLength() > 0);
        Assert.Contains("experts", listDoc.RootElement.GetProperty("folders").EnumerateArray().Select(e => e.GetString()));

        using (var invalid = await Post("api/skills/scan", new { scope = "workspace", workspace = sample.Workspace.Id, id = "../other", run = true }))
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        using (var outside = await http.PostAsync(dashboard.Server.Url + "api/skills/scan", new StringContent("{}"), token))
            Assert.Equal(HttpStatusCode.Forbidden, outside.StatusCode);

        // 2. Create a workspace expert skill.
        using (var saved = await Post("api/skills/save", new
        {
            scope = "workspace",
            workspace = sample.Workspace.Id,
            id = "experts/db-expert",
            content = "---\nname: DB Expert\ndescription: PostgreSQL advisor.\nmodel: sonnet\ntools: Read, Grep\n---\nCheck indexes.\n"
        }))
        {
            Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        }

        // 3. Upload a markdown skill directly into a custom folder AND a companion file into the skill.
        using (var uploaded = await Post("api/skills/upload", new
        {
            scope = "workspace",
            workspace = sample.Workspace.Id,
            folder = "java-stack",
            files = new[]
            {
                new { name = "spring-boot.md", content = "---\nname: Spring Boot\n---\nUse constructor injection.\n" }
            }
        }))
        {
            Assert.Equal(HttpStatusCode.OK, uploaded.StatusCode);
        }

        using (var companion = await Post("api/skills/upload", new
        {
            scope = "workspace",
            workspace = sample.Workspace.Id,
            skill = "java-stack/spring-boot",
            files = new[]
            {
                new { name = "checklist.md", content = "- Check transactional boundaries.\n" }
            }
        }))
        {
            Assert.Equal(HttpStatusCode.OK, companion.StatusCode);
        }

        // A later validation error must not replace the first file of this batch.
        using (var invalid = await Post("api/skills/upload", new
        {
            scope = "workspace",
            workspace = sample.Workspace.Id,
            skill = "java-stack/spring-boot",
            files = new[]
            {
                new { name = "checklist.md", content = "Unvalidated replacement" },
                new { name = "", content = "Missing name" }
            }
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        // 4. Read back uploaded files.
        var skillBody = await http.GetStringAsync(
            $"{dashboard.Server.Url}api/skills/file?scope=workspace&workspace={Uri.EscapeDataString(sample.Workspace.Id)}&id=java-stack%2Fspring-boot&file=SKILL.md", token);
        Assert.Contains("Use constructor injection.", skillBody);
        var companionBody = await http.GetStringAsync(
            $"{dashboard.Server.Url}api/skills/file?scope=workspace&workspace={Uri.EscapeDataString(sample.Workspace.Id)}&id=java-stack%2Fspring-boot&file=checklist.md", token);
        Assert.Contains("transactional boundaries", companionBody);

        // A category is also a syntactically valid flat ID. None of the write paths may
        // erase its children, hide them behind a new SKILL.md, or edit them as companions.
        var workspace = sample.Workspace.Id;
        const string category = "java-stack";
        const string content = "---\nname: Java Stack\n---\nA flat skill.\n";
        using (var remove = await Post("api/skills/delete", new { scope = "workspace", workspace, id = category }))
            Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);
        using (var child = await Post("api/skills/delete", new
            { scope = "workspace", workspace, id = category, file = "spring-boot/checklist.md" }))
            Assert.Equal(HttpStatusCode.NotFound, child.StatusCode);
        using (var replace = await Post("api/skills/save", new { scope = "workspace", workspace, id = category, content }))
            Assert.Equal(HttpStatusCode.UnprocessableEntity, replace.StatusCode);
        using (var upload = await Post("api/skills/upload", new
            { scope = "workspace", workspace, files = new[] { new { name = "java-stack.md", content } } }))
            Assert.Equal(HttpStatusCode.BadRequest, upload.StatusCode);
        var path = Path.Combine(Workspaces.SkillsFolder(sample.Workspace), category);
        Assert.False(File.Exists(Path.Combine(path, "SKILL.md")));
        Assert.Equal(companionBody, File.ReadAllText(Path.Combine(path, "spring-boot", "checklist.md")));
        using (var flat = await Post("api/skills/save", new { scope = "workspace", workspace, id = "solitary", content }))
            Assert.Equal(HttpStatusCode.OK, flat.StatusCode);
        using (var nested = await Post("api/skills/save", new { scope = "workspace", workspace, id = "solitary/child", content }))
            Assert.Equal(HttpStatusCode.UnprocessableEntity, nested.StatusCode);
        using (var flat = await Post("api/skills/delete", new { scope = "workspace", workspace, id = "solitary" }))
            Assert.Equal(HttpStatusCode.OK, flat.StatusCode);

        // 5. Reject path traversal and reserved names.
        using (var badTraversal = await Post("api/skills/save", new
        {
            scope = "workspace",
            workspace = sample.Workspace.Id,
            id = "../escape",
            content = "nope"
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badTraversal.StatusCode);
        }

        using (var badReserved = await Post("api/skills/save", new
        {
            scope = "workspace",
            workspace = sample.Workspace.Id,
            id = "experts/CON",
            content = "nope"
        }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badReserved.StatusCode);
        }

        // 6. Delete the uploaded skill and verify it is gone.
        using (var deleted = await Post("api/skills/delete", new
        {
            scope = "workspace",
            workspace = sample.Workspace.Id,
            id = "java-stack/spring-boot"
        }))
        {
            Assert.Equal(HttpStatusCode.OK, deleted.StatusCode);
        }

        var missing = await http.GetAsync(
            $"{dashboard.Server.Url}api/skills/file?scope=workspace&workspace={Uri.EscapeDataString(sample.Workspace.Id)}&id=java-stack%2Fspring-boot&file=SKILL.md", token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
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
        Assert.Equal(["sonnet"], auditor.Models);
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
            var i = Interlocked.Increment(ref _index) - 1;
            var entry = script[Math.Min(i, script.Length - 1)];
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
