using System.ComponentModel;
using Kugg.Cli.Infrastructure.Ui;
using Kugg.Dashboard.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Spectre.Console;
using Spectre.Console.Cli;
using YamlDotNet.Core;

namespace Kugg.Cli.Features.Lint;

public sealed class LintSettings : CommandSettings
{
    [CommandArgument(0, "[PATH]")]
    [Description("Workspace folder, workspace.yaml, repository root or standalone agent.yaml. Defaults to the current folder.")]
    public string? Path { get; init; }
}

public sealed class LintCommand : Command<LintSettings>
{
    public override int Execute(CommandContext context, LintSettings settings, CancellationToken cancellationToken)
    {
        var path = settings.Path;
        if (path == null && KuggTheme.InShell && !Console.IsInputRedirected)
            path = AnsiConsole.Prompt(new TextPrompt<string>("Workspace, repository or agent.yaml (Enter for current folder):")
                .AllowEmpty()).Trim().Trim('"');
        return Check(string.IsNullOrWhiteSpace(path) ? "." : path, Console.Out, Console.Error);
    }

    internal static int Check(string path, TextWriter output, TextWriter error)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            foreach (var target in Targets(full))
            {
                path = target;
                if (File.Exists(target)) CheckAgent(target);
                else
                {
                    var name = Path.GetFileName(target);
                    WorkspaceDocuments.Lint(new(name, name, target));
                }
                output.WriteLine($"YAML checks passed: {target}");
            }
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or YamlException or ArgumentException)
        {
            error.WriteLine($"YAML check failed for {path}");
            error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static string[] Targets(string path)
    {
        if (File.Exists(path))
        {
            if (Path.GetFileName(path) == "agent.yaml") return [path];
            if (Path.GetFileName(path) == HomeLayout.WorkspaceFile && Path.GetDirectoryName(path) is { } folder)
                return [folder];
        }
        if (!Directory.Exists(path)) throw new InvalidDataException("Pass an existing workspace folder, workspace.yaml or agent.yaml.");

        var agent = Path.Combine(path, "agent.yaml");
        if (File.Exists(agent) && !WorkspaceResources.YamlFiles(path).Skip(1).Any()) return [agent];
        if (File.Exists(Path.Combine(path, HomeLayout.WorkspaceFile))) return [path];

        var workspaces = RepositoryWorkspaces(path);
        if (workspaces.Length > 0) return workspaces;
        if (WorkspaceResources.YamlFiles(path).Any()) return [path];
        throw new InvalidDataException($"No Kugg YAML found at {path}. Run 'kugg lint <workspace-folder>' or 'kugg lint <agent.yaml>'. " +
            "For /factory and MCP setup use 'kugg init'.");
    }

    private static string[] RepositoryWorkspaces(string root)
    {
        var workspaces = RepositoryWorkspace.WorkspacesFolder(root);
        if (!Directory.Exists(workspaces)) return [];
        BoardFolders.CheckTarget(root, workspaces);
        var folders = Directory.GetDirectories(workspaces)
            .Where(dir => !Path.GetFileName(dir).StartsWith('.')).Order().ToArray();
        foreach (var dir in folders)
        {
            BoardFolders.CheckTarget(root, dir);
            foreach (var yaml in WorkspaceResources.YamlFiles(dir)) BoardFolders.CheckTarget(root, yaml);
        }
        return folders;
    }

    private static void CheckAgent(string path)
    {
        var yaml = BoardDefinition.ReadText(path);
        if (WorkspaceResources.Split(yaml).Length != 1) throw new InvalidDataException("Expected one Agent document.");
        var instructions = Path.Combine(Path.GetDirectoryName(path) ?? ".", "AGENT.md");
        new WorkspaceResources.Source("agent.yaml", 1, yaml).Read(text =>
            AgentDocument.Read(text, File.Exists(instructions) ? BoardDefinition.ReadText(instructions) : ""));
    }
}
