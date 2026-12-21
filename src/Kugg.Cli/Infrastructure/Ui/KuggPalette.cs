using Spectre.Console;
using Spectre.Console.Rendering;

namespace Kugg.Cli.Infrastructure.Ui;

public sealed record KuggPaletteResult(bool ShouldExit, string Line)
{
    public static KuggPaletteResult Command(string line) => new(false, line);
    public static KuggPaletteResult Exit() => new(true, "");
}

/// <summary>
/// Interactive boxed Kugg shell prompt with live autocomplete, <c>/</c> browse palette,
/// <c>↑↓</c> navigation and <c>Tab</c> completion.
/// </summary>
public static class KuggPalette
{
    private const string Cursor = "█";

    public static KuggPaletteResult Read(IAnsiConsole console, IReadOnlyList<KuggCommandEntry> commands)
    {
        KuggTheme.DrainInput();

        if (!console.Profile.Capabilities.Interactive || Console.IsInputRedirected)
        {
            var typed = console.Prompt(new TextPrompt<string>($"[{KuggTheme.VioletHex}]{KuggTheme.Arrow(console)}[/]").AllowEmpty());
            return string.IsNullOrWhiteSpace(typed) ? KuggPaletteResult.Exit() : KuggPaletteResult.Command(typed.Trim());
        }

        var state = new PaletteState();
        var result = KuggPaletteResult.Exit();

        var previousCtrlC = Console.TreatControlCAsInput;
        Console.TreatControlCAsInput = true;
        try
        {
            console.Live(Render(console, state.Buffer, state.Selected, [])).Start(ctx =>
            {
                result = ReadLoop(console, commands, state, ctx);
            });
        }
        finally
        {
            Console.TreatControlCAsInput = previousCtrlC;
        }

        return result;
    }

    private static KuggPaletteResult ReadLoop(
        IAnsiConsole console,
        IReadOnlyList<KuggCommandEntry> commands,
        PaletteState state,
        LiveDisplayContext ctx)
    {
        while (true)
        {
            var suggestions = ComputeSuggestions(commands, state);
            ctx.UpdateTarget(Render(console, state.Buffer, state.Selected, suggestions));
            ctx.Refresh();

            var handled = HandleKey(Console.ReadKey(intercept: true), state, suggestions);
            if (handled is not null)
                return handled;
        }
    }

    internal static string? ResolveEnterCommand(string buffer, int selected, IReadOnlyList<KuggCommandEntry> suggestions)
    {
        var term = StripLeadingSlash(buffer).Trim();
        if (term.Contains(' '))
            return term;
        if (suggestions.Count > 0 && selected >= 0 && selected < suggestions.Count)
            return suggestions[selected].Name;
        return term.Length > 0 ? term : null;
    }

    internal static IReadOnlyList<KuggCommandEntry> Match(IReadOnlyList<KuggCommandEntry> commands, string term)
    {
        var head = term.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)[0];
        return
        [
            .. commands
                .Where(c => c.Name.Contains(term, StringComparison.OrdinalIgnoreCase)
                    || c.Name.StartsWith(head, StringComparison.OrdinalIgnoreCase)
                    || c.Description.Contains(term, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(c => c.Name.StartsWith(term, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(c => c.Name.StartsWith(head, StringComparison.OrdinalIgnoreCase))
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Take(8),
        ];
    }

    private static IReadOnlyList<KuggCommandEntry> ComputeSuggestions(IReadOnlyList<KuggCommandEntry> commands, PaletteState state)
    {
        var term = StripLeadingSlash(state.Buffer).Trim();
        var browse = state.Buffer.StartsWith('/') || state.Forced;
        var hasArgs = term.Contains(' ');

        IReadOnlyList<KuggCommandEntry> suggestions;
        if (term.Length > 0)
            suggestions = Match(commands, term);
        else
            suggestions = browse ? commands : [];

        if (suggestions.Count == 0 || hasArgs)
        {
            state.Selected = -1;
            return hasArgs ? [] : suggestions;
        }

        if (browse && state.Selected < 0) state.Selected = 0;
        if (state.Selected >= suggestions.Count) state.Selected = suggestions.Count - 1;
        return suggestions;
    }

    private static KuggPaletteResult? HandleKey(ConsoleKeyInfo key, PaletteState state, IReadOnlyList<KuggCommandEntry> suggestions)
    {
        if (key.Modifiers.HasFlag(ConsoleModifiers.Control) && key.Key == ConsoleKey.C)
            return KuggPaletteResult.Exit();

        return key.Key switch
        {
            ConsoleKey.Enter => HandleEnter(state, suggestions),
            ConsoleKey.Tab => HandleTab(state, suggestions),
            ConsoleKey.DownArrow => HandleDown(state, suggestions),
            ConsoleKey.UpArrow => HandleUp(state, suggestions),
            ConsoleKey.Escape => HandleEscape(state),
            ConsoleKey.Backspace => HandleBackspace(state),
            _ => HandleCharacter(key, state),
        };
    }

    private static KuggPaletteResult? HandleEnter(PaletteState state, IReadOnlyList<KuggCommandEntry> suggestions)
    {
        var resolved = ResolveEnterCommand(state.Buffer, state.Selected, suggestions);
        if (resolved is not null)
            return KuggPaletteResult.Command(resolved);
        state.Forced = true;
        return null;
    }

    private static KuggPaletteResult? HandleTab(PaletteState state, IReadOnlyList<KuggCommandEntry> suggestions)
    {
        if (suggestions.Count > 0)
        {
            state.Buffer = suggestions[Math.Max(state.Selected, 0)].Name + " ";
            state.Selected = -1;
            state.Forced = false;
        }
        return null;
    }

    private static KuggPaletteResult? HandleDown(PaletteState state, IReadOnlyList<KuggCommandEntry> suggestions)
    {
        if (suggestions.Count > 0)
            state.Selected = Math.Min(state.Selected < 0 ? 0 : state.Selected + 1, suggestions.Count - 1);
        else if (state.Buffer.Length == 0)
            state.Forced = true;
        return null;
    }

    private static KuggPaletteResult? HandleUp(PaletteState state, IReadOnlyList<KuggCommandEntry> suggestions)
    {
        if (suggestions.Count > 0)
        {
            var minIndex = (state.Buffer.StartsWith('/') || state.Forced) ? 0 : -1;
            state.Selected = Math.Max(state.Selected - 1, minIndex);
        }
        return null;
    }

    private static KuggPaletteResult? HandleEscape(PaletteState state)
    {
        if (state.Buffer.Length == 0 && !state.Forced)
            return KuggPaletteResult.Exit();
        state.Buffer = string.Empty;
        state.Forced = false;
        state.Selected = -1;
        return null;
    }

    private static KuggPaletteResult? HandleBackspace(PaletteState state)
    {
        if (state.Buffer.Length > 0) state.Buffer = state.Buffer[..^1];
        if (state.Buffer.Length == 0) state.Forced = false;
        state.Selected = -1;
        return null;
    }

    private static KuggPaletteResult? HandleCharacter(ConsoleKeyInfo key, PaletteState state)
    {
        if (!char.IsControl(key.KeyChar))
        {
            state.Buffer += key.KeyChar;
            state.Selected = -1;
            state.Forced = false;
        }
        return null;
    }

    private static string StripLeadingSlash(string buffer) =>
        buffer.StartsWith('/') ? buffer[1..] : buffer;

    private sealed class PaletteState
    {
        public string Buffer { get; set; } = string.Empty;
        public int Selected { get; set; } = -1;
        public bool Forced { get; set; }
    }

    private static IRenderable Render(IAnsiConsole console, string buffer, int selected, IReadOnlyList<KuggCommandEntry> suggestions)
    {
        var width = Math.Clamp(console.Profile.Width - 2, 44, 92);
        var rule = new string(console.Profile.Capabilities.Unicode ? '─' : '-', width);
        var items = new List<IRenderable>
        {
            new Markup($"[{KuggTheme.MutedHex}]{Markup.Escape(PrettyCwd())}[/]"),
            new Markup($"[{KuggTheme.VioletHex}]{rule}[/]"),
        };

        var input = buffer.Length == 0
            ? $"[{KuggTheme.MutedHex}]Type a command or press / or ↓ to browse...[/]"
            : $"{Markup.Escape(buffer)}[{KuggTheme.CyanHex}]{Cursor}[/]";
        items.Add(new Markup($" [{KuggTheme.PurpleHex}]{KuggTheme.Arrow(console)}[/] {input}"));
        items.Add(new Markup($"[{KuggTheme.VioletHex}]{rule}[/]"));

        if (suggestions.Count > 0)
        {
            var pad = suggestions.Max(c => c.Name.Length);
            // Keep the highlighted row in view even when the terminal is shorter than the menu.
            var rows = Math.Clamp(console.Profile.Height - 7, 1, suggestions.Count);
            var first = Math.Clamp(selected - rows / 2, 0, suggestions.Count - rows);
            for (var i = first; i < first + rows; i++)
            {
                var entry = suggestions[i];
                var active = i == selected;
                var marker = active ? $"[{KuggTheme.CyanHex}]{KuggTheme.Arrow(console)}[/]" : " ";
                var nameStyle = active ? $"bold {KuggTheme.CyanHex}" : KuggTheme.SkyHex;
                var room = Math.Max(0, console.Profile.Width - pad - 6);
                var description = entry.Description.Length <= room ? entry.Description
                    : room > 1 ? entry.Description[..(room - 1)] + "…" : "";
                items.Add(new Markup($" {marker} [{nameStyle}]{Markup.Escape(entry.Name.PadRight(pad))}[/]  [{KuggTheme.MutedHex}]{Markup.Escape(description)}[/]"));
            }
        }

        items.Add(new Markup($"[{KuggTheme.MutedHex}]  ↑↓ move · Tab complete · Enter run · / menu · ? help · Esc exit[/]"));
        return new Rows(items);
    }

    private static string PrettyCwd()
    {
        var cwd = Environment.CurrentDirectory;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(home) && cwd.StartsWith(home, StringComparison.OrdinalIgnoreCase))
            cwd = "~" + cwd[home.Length..];
        return cwd.Replace('\\', '/');
    }
}
