namespace Kugg.Boards;

/// <summary>
/// Makes a new board from the template in the workspace of a repository: ensures the global skills and
/// workspace guidelines are seeded, installs the board's YAML files, and adds the <c>/factory</c> chat
/// skill to the repository when it has none. The board is staged in a folder of its
/// own and loaded there first, so a template that does not load never reaches the workspace.
/// </summary>
internal static class BoardInstaller
{
    public static void Create(string repo, string key)
    {
        var workspace = WorkspaceRepos.Join(repo);
        RepositoryWorkspace.ValidateFiles(workspace);
        SkillCatalog.EnsureGlobalSkills();
        SkillCatalog.SeedWorkspaceSkills(workspace.Folder);
        var folder = BoardFolders.DirectoryFor(repo, key);
        if (Directory.Exists(folder)) throw new InvalidOperationException($"There is already a board named {key}.");
        BoardFolders.CheckTarget(workspace.Folder, folder);
        // In a workspace's own folder there is no repository: no chat skill, and the settings stay with the board.
        var withoutRepository = WorkspaceRepos.IsWorkspaceFolder(WorkspaceRepo.At(repo).Path) != null;
        var profile = RepoProfile.Inspect(repo);
        var staging = Path.Combine(Path.GetDirectoryName(folder)!, $".creating-{Guid.NewGuid():N}");
        Directory.CreateDirectory(staging);
        try
        {
            StageTemplate(staging, key);
            if (profile.HasFrontend) AddFrontendReviewers(staging);
            File.WriteAllText(Path.Combine(staging, "config.md"), RepoConfig.BoardDefaults);
            var board = BoardDefinition.Load(staging);
            File.WriteAllText(Path.Combine(staging, "README.md"), BoardReadme.Render(board, FlowMap(repo, key)));
            if (!withoutRepository)
            {
                PrepareCheckout(repo);
            }
            BoardFolders.MoveDirectory(staging, folder);
            Workspaces.AddBoard(workspace, key);
        }
        finally
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
        }
    }

    internal static void PrepareCheckout(string repo)
    {
        var launcher = KuggSkills.FilesFor("factory").Single(f => f.RelativePath == "factory/SKILL.md");
        foreach (var target in KuggSkills.ProjectTargets(repo, launcher)) AddToRepository(repo, target, launcher.Content);
    }

    private static void StageTemplate(string staging, string key)
    {
        foreach (var (target, text) in BoardTemplate.Files())
        {
            var path = Path.Combine(staging, target);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var body = target == "board.yaml" && key != "dark-factory"
                ? text.Replace("id: dark-factory", $"id: {key}").Replace("name: Dark Factory", $"name: '{key}'") : text;
            File.WriteAllText(path, body);
        }
    }

    private static void AddFrontendReviewers(string staging)
    {
        var review = Path.Combine(staging, "steps", "review.yaml");
        var step = BoardDefinition.Parse<StepDefinition>(staging, "./steps/review.yaml", File.ReadAllText(review));
        foreach (var skill in BoardRoles.FrontendReviewers)
        {
            if (step.Agents.Any(m => string.Equals(m.Skill, skill, StringComparison.Ordinal))) continue;
            step.Agents.Add(new StepMember { Skill = skill, Access = SkillProfile.ReadOnly });
        }
        File.WriteAllText(review, BoardYamlWriter.Step(step));
    }

    /// <summary>Write a file the repository does not have yet. One it has is the owner's and is kept.</summary>
    private static void AddToRepository(string repo, string target, byte[] content)
    {
        BoardFolders.CheckTarget(repo, target);
        if (File.Exists(target)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllBytes(target, content);
    }

    private static string FlowMap(string repo, string key) =>
        $"http://localhost:{DashboardAddress.DefaultPort}/guide?workspace={Uri.EscapeDataString(key)}&repo={Uri.EscapeDataString(new DirectoryInfo(repo).Name)}#flow-map";
}
