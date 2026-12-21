using Kugg.Features.Boards.Definitions;

namespace Kugg.Features.Repositories;

/// <summary>
/// What the engine reads back from a workspace's <c>config.md</c>:
/// the bullet lists under some of its headings, and the <c>- name: value</c> items under
/// <c>## Settings</c>. Missing settings use their defaults. Invalid tool policies are rejected.
/// </summary>
public sealed record RepoConfig
{
    internal static string BoardDefaults => $"""
        # Board settings

        ## Settings
        - stallWarningSeconds: {DefaultStallWarningSeconds}
        - stallTimeoutMinutes: {DefaultStallTimeoutMinutes}
        - repeatLimit: {DefaultRepeatLimit}
        - agentTools: all
        - syncCheckoutOn: {DefaultSyncCheckoutOn}

        ## Out of scope
        List what this board must never build, one bullet each. Intake turns down a request that is on the list.

        """ + "\n";

    /// <summary>Minutes without anything from an agent before its step is stopped as hung. Longer
    /// than any single command an AI CLI lets run in the foreground, so a slow test run is safe.</summary>
    public const int DefaultStallTimeoutMinutes = 20;

    /// <summary>Seconds without any output from an agent before the dashboard warns it may be stuck.
    /// A warning only: a long <c>dotnet test</c> can be silent for minutes.</summary>
    public const int DefaultStallWarningSeconds = 300;

    /// <summary>Identical calls in a row before an agent is stopped as going in circles. High enough
    /// for an agent that polls a slow command; an agent that is stuck passes it within minutes.</summary>
    public const int DefaultRepeatLimit = 12;

    /// <summary>Terminal state that requests a personal checkout update. Use none to opt out.</summary>
    public static string DefaultSyncCheckoutOn => BoardCompatibility.Defaults.SyncCheckoutOn;
    public string? SyncCheckoutOn { get; init; } = DefaultSyncCheckoutOn;

    /// <summary>The items under <c>## Test commands</c>.</summary>
    public required IReadOnlyList<string> TestCommands { get; init; }

    /// <summary>The items under <c>## Protected paths</c>.</summary>
    public required IReadOnlyList<string> ProtectedPaths { get; init; }

    /// <summary>The items under <c>## Solutions</c>.</summary>
    public required IReadOnlyList<string> Solutions { get; init; }

    /// <summary><c>stallTimeoutMinutes</c>, or the default.</summary>
    public required TimeSpan StallTimeout { get; init; }

    /// <summary><c>stallWarningSeconds</c>, or the default.</summary>
    public required int StallWarningSeconds { get; init; }

    /// <summary><c>repeatLimit</c>, or the default. <c>0</c> turns the check off.</summary>
    public required int RepeatLimit { get; init; }

    /// <summary><c>agentTools</c>: <c>all</c> by default (every agent CLI keeps its own tools, MCP servers and skills);
    /// set <c>lean</c> to restrict Claude Code to built-in shell, file and web tools only.</summary>
    public required bool LeanAgents { get; init; }

    /// <summary>The config.md at <paramref name="path"/>. One that is not there reads as an empty file.</summary>
    public static RepoConfig Load(string path) => Parse(File.Exists(path) ? File.ReadAllText(path) : "");

    public static RepoConfig Parse(string markdown)
    {
        int? Number(string setting) => int.TryParse(ReadSetting(markdown, setting), out var value) ? value : null;
        return new()
        {
            TestCommands = ReadList(markdown, "Test commands"),
            ProtectedPaths = ReadList(markdown, "Protected paths"),
            Solutions = ReadList(markdown, "Solutions"),
            SyncCheckoutOn = ReadSetting(markdown, "syncCheckoutOn") switch
            {
                null => DefaultSyncCheckoutOn,
                "" or "none" => null,
                var state => state,
            },
            StallTimeout = TimeSpan.FromMinutes(Number("stallTimeoutMinutes") is int minutes and > 0 ? minutes : DefaultStallTimeoutMinutes),
            StallWarningSeconds = Number("stallWarningSeconds") is int seconds and > 0 ? seconds : DefaultStallWarningSeconds,
            RepeatLimit = Number("repeatLimit") is int limit and >= 0 ? limit : DefaultRepeatLimit,
            LeanAgents = ReadSetting(markdown, "agentTools")?.ToLowerInvariant() switch
            {
                null or "all" => false,
                "lean" => true,
                _ => throw new InvalidDataException("Invalid agentTools in config.md. Choose all or lean."),
            },
        };
    }

    /// <summary>A <c>- name: value</c> item under <c>## Settings</c>, or null.</summary>
    private static string? ReadSetting(string markdown, string name) =>
        ReadList(markdown, "Settings")
            .Select(item => item.Split(':', 2))
            .Where(parts => parts.Length == 2 && parts[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            .Select(parts => parts[1].Trim())
            .FirstOrDefault();

    /// <summary>The bullet items under a <c>## heading</c>, with their backticks stripped.</summary>
    private static List<string> ReadList(string markdown, string heading)
    {
        var items = new List<string>();
        var inSection = false;
        foreach (var raw in markdown.Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inSection = line[3..].Trim().Equals(heading, StringComparison.OrdinalIgnoreCase);
                continue;
            }
            if (inSection && line.StartsWith("- ", StringComparison.Ordinal))
                items.Add(line[2..].Trim().Trim('`'));
        }
        return items;
    }
}
