using Kugg.Cli.Infrastructure.Ui;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Kugg.Cli.Features.Mcp;

/// <summary>Lets the user pick which agent CLIs to connect, or connect again.</summary>
internal sealed class ClientMenu
{
    private readonly IReadOnlyList<ClientState> _states;
    private readonly HashSet<AgentClient> _selected;
    private int _cursor;

    internal ClientMenu(IReadOnlyList<ClientState> states)
    {
        _states = states;
        _selected = [.. states.Where(state => state is { Found: true, Connected: false }).Select(state => state.Client)];
    }

    internal bool Done { get; private set; }
    internal bool Cancelled { get; private set; }
    internal IReadOnlyList<AgentClient> Selected => [.. _states.Select(state => state.Client).Where(_selected.Contains)];

    internal static bool IsAvailable(IAnsiConsole console) =>
        console.Profile.Capabilities.Interactive && !Console.IsInputRedirected;

    /// <summary>Returns null when the user leaves without choosing.</summary>
    internal static IReadOnlyList<AgentClient>? Read(IAnsiConsole console, IReadOnlyList<ClientState> states)
    {
        KuggTheme.DrainInput();
        var menu = new ClientMenu(states);
        var previousCtrlC = Console.TreatControlCAsInput;
        Console.TreatControlCAsInput = true;
        try
        {
            menu.Show(console, () => Console.ReadKey(intercept: true));
        }
        finally
        {
            Console.TreatControlCAsInput = previousCtrlC;
        }
        return menu.Cancelled ? null : menu.Selected;
    }

    internal void Show(IAnsiConsole console, Func<ConsoleKeyInfo> readKey) =>
        console.Live(Render(console)).Start(context =>
        {
            // Spectre draws a live display on the first refresh, not when it starts.
            context.Refresh();
            while (!Done)
            {
                Handle(readKey());
                context.UpdateTarget(Render(console));
                context.Refresh();
            }
        });

    internal void Handle(ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.Escape || key.Key == ConsoleKey.C && key.Modifiers.HasFlag(ConsoleModifiers.Control))
            Done = Cancelled = true;
        else if (key.Key == ConsoleKey.Enter) Done = true;
        else if (key.Key == ConsoleKey.UpArrow) _cursor = Math.Max(0, _cursor - 1);
        else if (key.Key == ConsoleKey.DownArrow) _cursor = Math.Min(_states.Count - 1, _cursor + 1);
        else if (key.Key == ConsoleKey.A) ToggleFound();
        else if (key.Key == ConsoleKey.Spacebar && !_selected.Remove(_states[_cursor].Client))
            _selected.Add(_states[_cursor].Client);
    }

    private void ToggleFound()
    {
        var found = _states.Where(state => state.Found).Select(state => state.Client).ToArray();
        if (found.All(_selected.Contains)) _selected.ExceptWith(found);
        else _selected.UnionWith(found);
    }

    internal IRenderable Render(IAnsiConsole console)
    {
        var pad = _states.Max(state => state.Client.Name.Length);
        var rows = new List<IRenderable> { new Text("Connect Kugg MCP and /factory to:") };
        for (var i = 0; i < _states.Count; i++)
        {
            var (client, active) = (_states[i].Client, i == _cursor);
            var marker = active ? $"[{KuggTheme.CyanHex}]{KuggTheme.Arrow(console)}[/]" : " ";
            var box = Markup.Escape(_selected.Contains(client) ? "[x]" : "[ ]");
            var style = active ? $"bold {KuggTheme.CyanHex}" : KuggTheme.SkyHex;
            rows.Add(new Markup($"{marker} {box} [{style}]{client.Name.PadRight(pad)}[/]   [{KuggTheme.MutedHex}]{_states[i].Summary}[/]"));
        }
        rows.Add(new Text(""));
        rows.Add(new Markup($"[{KuggTheme.MutedHex}]Space: select · A: all · Enter: connect · Esc: skip[/]"));
        return new Rows(rows);
    }
}
