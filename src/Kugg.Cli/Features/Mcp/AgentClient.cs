namespace Kugg.Cli.Features.Mcp;

/// <summary>An agent CLI that Kugg can connect to MCP and <c>/factory</c>.</summary>
internal sealed record AgentClient(string Id, string Name)
{
    public const string AllOption = "all";

    public static readonly AgentClient Claude = new("claude", "Claude Code");
    public static readonly AgentClient Codex = new("codex", "Codex");
    public static readonly AgentClient Copilot = new("copilot", "Copilot CLI");
    public static readonly IReadOnlyList<AgentClient> All = [Claude, Codex, Copilot];

    /// <summary>Split repeated and comma-separated option values into distinct lower-case names.</summary>
    public static IReadOnlyList<string> Names(IEnumerable<string> values) =>
        [.. values.SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(name => name.ToLowerInvariant()).Distinct()];

    public static string? FindUnknown(IEnumerable<string> values) =>
        Names(values).FirstOrDefault(name => name != AllOption && All.All(client => client.Id != name));
}

/// <summary>What this computer has for one agent CLI: the command on PATH, and Kugg in its MCP settings.</summary>
internal sealed record ClientState(AgentClient Client, bool Found, bool Connected)
{
    public string Summary => this switch
    {
        { Found: false, Connected: false } => "not found",
        { Found: false } => "not found · connected",
        { Connected: false } => "found · not connected",
        _ => "found · connected"
    };
}
