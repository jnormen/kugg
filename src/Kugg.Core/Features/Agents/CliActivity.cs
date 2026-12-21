using Kugg.Features.CardExecution;

namespace Kugg.Features.Agents;

// CLI-specific names and conservative shell hints stop at this boundary.
internal static class CliActivity
{
    public static void Observe(this ContextTrace trace, StepRun run, string tool, string? path, string? id = null, string? command = null, bool mcp = false)
    {
        var op = tool.ToLowerInvariant() switch
        {
            "read" or "view" or "read_file" => "read",
            "edit" or "write" or "multiedit" or "create" or "file change" or "write_file" => "write",
            "grep" or "glob" or "search" => "search",
            "bash" or "shell" or "powershell" => "shell",
            "web search" or "websearch" or "web_search" => "web",
            _ => "other"
        };
        var inferred = false;
        if (op == "shell")
        {
            (op, path) = ShellHint(command);
            inferred = op != "shell";
            // One shell result says nothing about which conditional branches ran.
            if (!inferred && command is { Length: > 0 and <= 2048 } &&
                command.Split([';', '|', '&', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .Any(part => ShellHint(part).Item1 == "script"))
                trace.PossibleScripts++;
        }
        trace.Record(run.LastEventAt ?? DateTimeOffset.Now, op, path, id, inferred,
            mcp || tool.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase),
            tool.ToLowerInvariant() is "bash" or "shell" or "powershell", invocation: command);
    }

    // Only literal, single-file commands. Never execute, expand variables or store the shell input.
    private static (string, string?) ShellHint(string? command)
    {
        if (command is not { Length: > 0 and <= 2048 }) return ("shell", null);
        var text = UnwrapShell(command.Trim());
        // A single literal stdout destination still leaves one command and one exit status.
        var redirect = text.LastIndexOf(" > ", StringComparison.Ordinal);
        if (redirect > 0 && text.Length > redirect + 3 && text[(redirect + 3)..].All(Literal))
            text = text[..redirect];
        if (text.IndexOfAny([';', '|', '&', '>', '<', '\n', '\r', '`', '$']) >= 0) return ("shell", null);
        var parts = text.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 && parts[0] is "python" or "python3" or "node" or "bash" or "sh" or "pwsh")
        {
            var args = parts[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var first = parts[0] is "python" or "python3"
                ? args.FirstOrDefault(a => a is not ("-I" or "-B" or "-u")) : args.FirstOrDefault();
            var script = Unquote(first ?? "");
            if (!script.StartsWith('-') && script.All(Literal) &&
                Path.GetExtension(script) is ".py" or ".js" or ".mjs" or ".ps1" or ".sh")
                return ("script", script);
        }
        if (parts.Length != 2 || redirect > 0) return ("shell", null);
        if (parts[0] is "rg" or "grep" or "git-grep") return ("search", null);
        if (parts[0].ToLowerInvariant() is not ("cat" or "get-content")) return ("shell", null);

        var argument = parts[1];
        foreach (var prefix in new[] { "-LiteralPath ", "-Path " })
            if (argument.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) argument = argument[prefix.Length..];
        var file = Unquote(argument);
        if (file.Length == 0 || file.StartsWith('-') || (file == argument && file.Contains(' '))) return ("shell", null);
        return file.All(c => char.IsLetterOrDigit(c) || "._-/:\\ ".Contains(c)) ? ("read", file) : ("shell", null);
    }

    private static bool Literal(char c) => char.IsLetterOrDigit(c) || "._-/".Contains(c);

    private static string UnwrapShell(string text)
    {
        foreach (var prefix in new[] { "/bin/bash -lc ", "/bin/zsh -lc ", "bash -lc ", "sh -c " })
            if (text.StartsWith(prefix, StringComparison.Ordinal)) text = Unquote(text[prefix.Length..]);
        const string flag = " -Command ";
        var index = text.IndexOf(flag, StringComparison.OrdinalIgnoreCase);
        if (index <= 0) return text;
        var executable = text[..index].Trim('"').Replace('\\', '/').Split('/')[^1];
        return executable.ToLowerInvariant() is "pwsh.exe" or "powershell.exe" or "pwsh" or "powershell"
            ? Unquote(text[(index + flag.Length)..]) : text;
    }

    private static string Unquote(string text) =>
        text.Length > 1 && text[0] is '\'' or '"' && text[^1] == text[0] ? text[1..^1] : text;
}
