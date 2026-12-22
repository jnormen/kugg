namespace Kugg.Cli.Features.Mcp;

/// <summary>Decides which agent CLIs setup may touch. A saved choice of null means the user was never asked.</summary>
internal static class ClientSelection
{
    public static IReadOnlyList<AgentClient> ForConnect(IEnumerable<string> values, IReadOnlyList<ClientState> states) =>
        Resolve(values, states, state => state.Found);

    public static IReadOnlyList<AgentClient> ForDisconnect(IEnumerable<string> values, IReadOnlyList<ClientState> states) =>
        Resolve(values, states, state => state.Connected);

    /// <summary>Without a terminal or a named CLI: the saved choice, otherwise everything installed.</summary>
    public static IReadOnlyList<AgentClient> Unattended(IReadOnlyList<string>? saved, IReadOnlyList<ClientState> states) =>
        [.. states.Where(state => state.Found && (saved?.Contains(state.Client.Id) ?? true)).Select(state => state.Client)];

    /// <summary>Ask once, and only when an installed CLI is not connected yet.</summary>
    public static bool ShouldAsk(IReadOnlyList<string>? saved, IReadOnlyList<ClientState> states) =>
        saved == null && states.Any(state => state is { Found: true, Connected: false });

    /// <summary>Clients the user wants that have lost their MCP entry or <c>/factory</c> copy.</summary>
    public static IReadOnlyList<AgentClient> NeedsRepair(
        IReadOnlyList<string>? saved, IReadOnlyList<ClientState> states, Func<AgentClient, bool> hasLauncher) =>
        [.. states.Where(state => state.Found && (saved?.Contains(state.Client.Id) ?? state.Connected)
            && !(state.Connected && hasLauncher(state.Client))).Select(state => state.Client)];

    public static IReadOnlyList<string> Add(
        IReadOnlyList<string>? saved, IReadOnlyList<ClientState> states, IReadOnlyList<AgentClient> chosen) =>
        [.. Wanted(saved, states).Union(chosen.Select(client => client.Id))];

    public static IReadOnlyList<string> Remove(
        IReadOnlyList<string>? saved, IReadOnlyList<ClientState> states, IReadOnlyList<AgentClient> removed) =>
        [.. Wanted(saved, states).Except(removed.Select(client => client.Id))];

    private static IEnumerable<string> Wanted(IReadOnlyList<string>? saved, IReadOnlyList<ClientState> states) =>
        saved ?? states.Where(state => state.Connected).Select(state => state.Client.Id);

    private static IReadOnlyList<AgentClient> Resolve(
        IEnumerable<string> values, IReadOnlyList<ClientState> states, Func<ClientState, bool> includedInAll)
    {
        var names = AgentClient.Names(values);
        return [.. states.Where(state => names.Contains(state.Client.Id)
            || names.Contains(AgentClient.AllOption) && includedInAll(state)).Select(state => state.Client)];
    }
}
