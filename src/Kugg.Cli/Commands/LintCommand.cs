using System.ComponentModel;
using Kugg.Boards;
using Kugg.Dashboard;
using Spectre.Console.Cli;
using YamlDotNet.Core;

namespace Kugg.Cli.Commands;

public sealed class LintSettings : CommandSettings
{
    [CommandArgument(0, "[PATH]")]
    [Description("Workspace directory (default: current directory) or path to a standalone agent.yaml.")]
    public string Path { get; init; } = ".";
}

public sealed class LintCommand : Command<LintSettings>
{
    public override int Execute(CommandContext context, LintSettings settings, CancellationToken cancellationToken) =>
        Check(settings.Path, Console.Out, Console.Error);

    internal static int Check(string path, TextWriter output, TextWriter error)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (Directory.Exists(full))
            {
                if (!WorkspaceResources.YamlFiles(full).Any())
                    throw new InvalidDataException("Choose the workspace folder containing the Workspace YAML document.");
                var name = Path.GetFileName(full);
                WorkspaceDocuments.Lint(new(name, name, full));
            }
            else if (Path.GetFileName(full) == "agent.yaml")
            {
                var yaml = BoardDefinition.ReadText(full);
                if (WorkspaceResources.Split(yaml).Length != 1) throw new InvalidDataException("Expected one Agent document.");
                var instructions = Path.Combine(Path.GetDirectoryName(full)!, "AGENT.md");
                new WorkspaceResources.Source("agent.yaml", 1, yaml).Read(text =>
                    AgentDocument.Read(text, File.Exists(instructions) ? BoardDefinition.ReadText(instructions) : ""));
            }
            else throw new InvalidDataException("Pass an existing workspace folder or a standalone agent.yaml file.");
            output.WriteLine($"YAML checks passed: {full}");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or YamlException)
        {
            error.WriteLine($"YAML check failed for {path}");
            error.WriteLine(ex.Message);
            return 1;
        }
    }
}
