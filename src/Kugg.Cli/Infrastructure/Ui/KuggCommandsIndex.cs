
namespace Kugg.Cli.Infrastructure.Ui;

public sealed record KuggCommandEntry(string Name, string Description, bool Builtin = false);

/// <summary>Single source of truth for the interactive Kugg shell command palette.</summary>
public static class KuggCommandsIndex
{
    public static readonly IReadOnlyList<KuggCommandEntry> Commands =
    [
        new("run", "Start a new card on a board and stream it live in this terminal (0 tokens)."),
        new("dashboard", "Open the dashboard on the selected server."),
        new("server", "Choose Local or Remote and manage your personal runner."),
        new("recovery", "Pair computers to recover unfinished code on this server."),
        new("cards", "List cards across boards with stage, tool, cost and quick watch."),
        new("answer", "Answer a card waiting in Needs you (use --rework to request changes)."),
        new("resume", "Resume a failed, stopped or interrupted card."),
        new("stop", "Pause a running card (or --cancel to cancel a waiting/failed card)."),
        new("watch", "Attach zero-token live streaming and inline Q&A to any active card."),
        new("status", "Show target server, health, MCP setup and active cards."),
        new("checkout", "Show the Git checkout for /factory or register it for the personal runner."),
        new("attach", "Upload images, PDFs or text files for /factory and print their IDs."),
        new("init", "Choose agent CLIs for MCP and /factory. Connect again or --remove."),
        new("lint", "Check YAML in a workspace, repository or standalone agent folder."),
        new("skillopt", "Check the optional optimizer. Use install or update to change it."),
        new("skillspector", "Check the optional skill scanner. Use install or remove to change it."),
        new("update", "Check for and install a newer version of the kugg CLI."),
        new("start", "Start the local server with Docker or Podman and a separate runner."),
        new("down", "Stop the local Kugg server. Boards and cards stay on disk."),
        new("serve", "Run Kugg server in the foreground."),
        new("runner", "Run a local Kugg worker against a shared remote Kugg server."),
        new("version", "Show the Kugg banner and version."),
        new("help", "List all commands (or ?).", Builtin: true),
        new("exit", "Leave the Kugg shell.", Builtin: true),
    ];
}
