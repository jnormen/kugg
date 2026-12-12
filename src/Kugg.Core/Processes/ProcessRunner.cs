using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Kugg.Processes;

public sealed record ProcessResult(int ExitCode, string Output, string Error)
{
    public bool Succeeded => ExitCode == 0;

    /// <summary>stdout and stderr together — for showing diagnostics on failure.</summary>
    public string Combined =>
        string.Join(Environment.NewLine, new[] { Output, Error }.Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>
/// Starts external processes (az, pulumi, dotnet, git, aspire). Resolves the executable
/// against PATH and, on Windows, runs .cmd/.bat shims through cmd.exe so tools like
/// <c>az</c> (a batch shim) start correctly.
/// </summary>
public sealed class ProcessRunner
{
    private readonly string? _searchFirst;
    private readonly string[] _missing = [];

    public ProcessRunner() { }

    private ProcessRunner(string? searchFirst, string[] missing) => (_searchFirst, _missing) = (searchFirst, missing);

    /// <summary>A runner that looks in <paramref name="directory"/> before PATH, and starts its
    /// children with it first on their PATH, without changing PATH for this whole process: tests put
    /// stand-in tools there and still run beside each other.</summary>
    internal static ProcessRunner WithFirstOnPath(string directory) => new(directory, []);

    /// <summary>A runner to which <paramref name="commands"/> look not installed: tests of the gate
    /// leave out an optional scanner that would take a second per run on a machine that has it.</summary>
    internal static ProcessRunner Without(params string[] commands) => new(null, commands);

    private string SearchPath => _searchFirst is null
        ? Environment.GetEnvironmentVariable("PATH") ?? string.Empty
        : _searchFirst + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");

    /// <summary>Run a command with its output streamed to the console. Returns the exit code.</summary>
    public async Task<int> RunAsync(
        string command, string arguments, string? workingDirectory = null, CancellationToken cancellationToken = default)
    {
        using var process = new Process { StartInfo = BuildStartInfo(command, arguments, workingDirectory, redirect: false) };
        process.Start();
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }

    /// <summary>Run a command, delivering each output line (stdout+stderr) to <paramref name="onLine"/>
    /// as it arrives. Lets the caller tail the last N lines live and tee everything to a log. On
    /// cancellation the whole process tree is killed, so a timed-out child never outlives the caller.
    /// The first exception <paramref name="onLine"/> throws stops the child too and is rethrown here.
    /// <paramref name="unset"/> names inherited variables the child must not see.</summary>
    public async Task<int> RunTailedAsync(string command, string arguments, string? workingDirectory, Action<string> onLine, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null, IReadOnlyCollection<string>? unset = null, Encoding? outputEncoding = null)
    {
        using var process = new Process { StartInfo = BuildStartInfo(command, arguments, workingDirectory, redirect: true, environment, unset, outputEncoding) };
        // Lines arrive on thread-pool threads: an exception that escapes there ends this whole
        // process. It is kept for the caller instead, and no more lines are delivered.
        ExceptionDispatchInfo? failure = null;
        void Deliver(string? line)
        {
            if (line is null || Volatile.Read(ref failure) is not null)
                return;
            try { onLine(line); }
            catch (Exception e)
            {
                if (Interlocked.CompareExchange(ref failure, ExceptionDispatchInfo.Capture(e), null) is null)
                    KillTree(process);
            }
        }
        process.OutputDataReceived += (_, e) => Deliver(e.Data);
        process.ErrorDataReceived += (_, e) => Deliver(e.Data);
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            throw;
        }
        Volatile.Read(ref failure)?.Throw();
        return process.ExitCode;
    }

    /// <summary>As <see cref="RunTailedAsync"/>, for at most <paramref name="timeout"/>. Returns the
    /// exit code, or null when the command ran out of time and was stopped. Cancelling
    /// <paramref name="cancellationToken"/> still throws.</summary>
    public async Task<int?> RunTimedAsync(string command, string arguments, string? workingDirectory, Action<string> onLine, TimeSpan timeout,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? environment = null)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(timeout);
        try
        {
            return await RunTailedAsync(command, arguments, workingDirectory, onLine, timer.Token, environment);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>Run a command line through the platform's shell (<c>cmd.exe</c>, <c>/bin/sh</c>) with
    /// the time limit of <see cref="RunTimedAsync"/>: null means it ran out of time.</summary>
    public Task<int?> RunShellAsync(string commandLine, string? workingDirectory, Action<string> onLine, TimeSpan timeout,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? environment = null)
    {
        var (shell, arguments) = OperatingSystem.IsWindows()
            ? ("cmd.exe", $"/d /s /c \"{commandLine}\"")
            : ("/bin/sh", $"-c \"{commandLine.Replace("\"", "\\\"")}\"");
        return RunTimedAsync(shell, arguments, workingDirectory, onLine, timeout, cancellationToken, environment);
    }

    /// <summary>Stop a child and everything it started. Never throws: it runs where an exception has
    /// no caller, and a child that is already gone needs no stopping.</summary>
    private static void KillTree(Process process)
    {
        try { process.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception or AggregateException) { }
    }

    /// <summary>Open a file/path with the OS default handler (e.g. a .slnx in the user's default
    /// IDE). UseShellExecute honours the file association; fire-and-forget.</summary>
    public void OpenInShell(string path)
        => _ = Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });

    /// <summary>Return the resolved path of <paramref name="command"/> on PATH, or null if it
    /// isn't installed. Used to detect optional tools (AI CLIs) without spawning a process.</summary>
    public string? Locate(string command)
    {
        if (_missing.Contains(command, StringComparer.OrdinalIgnoreCase))
            return null;
        var resolved = ResolveExecutable(command);
        return File.Exists(resolved) ? resolved : null;
    }

    /// <summary>Run a command quietly, capturing stdout+stderr. Use only for non-interactive commands.
    /// <paramref name="environment"/> adds or overrides variables for the child only — e.g. forcing
    /// <c>GIT_TERMINAL_PROMPT=0</c> so an unauthenticated git call fails fast instead of blocking on a
    /// credential prompt no one can answer. With <paramref name="maxCharsPerStream"/> set, each
    /// stream is returned as a raw prefix, preserving whitespace and line endings.</summary>
    public async Task<ProcessResult> CaptureAsync(
        string command, string arguments, string? workingDirectory = null, CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? environment = null, int? maxCharsPerStream = null, Encoding? outputEncoding = null)
    {
        if (maxCharsPerStream is { } limit) ArgumentOutOfRangeException.ThrowIfNegative(limit);
        using var process = new Process { StartInfo = BuildStartInfo(command, arguments, workingDirectory, redirect: true, environment, outputEncoding: outputEncoding) };
        // Keep stdout and stderr separate: many CLIs (az especially) write warnings to
        // stderr, so a value query's result must be stdout ONLY — otherwise a stderr
        // warning corrupts the captured token / connection string / version.
        process.Start();
        process.StandardInput.Close();
        var stdout = ReadOutputAsync(process.StandardOutput, maxCharsPerStream, cancellationToken);
        var stderr = ReadOutputAsync(process.StandardError, maxCharsPerStream, cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            throw;
        }
        return new ProcessResult(process.ExitCode, await stdout, await stderr);
    }

    private static async Task<string> ReadOutputAsync(StreamReader reader, int? maxChars, CancellationToken token)
    {
        var output = new StringBuilder();
        if (maxChars is not { } limit)
        {
            while (await reader.ReadLineAsync(token) is { } line)
                output.AppendLine(line);
            return output.ToString().TrimEnd();
        }

        // Drain even after the preview is full, so a child writing to either pipe can finish.
        var buffer = new char[8192];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token)) != 0)
            output.Append(buffer, 0, Math.Min(read, limit - output.Length));
        return output.ToString();
    }

    private ProcessStartInfo BuildStartInfo(
        string command, string arguments, string? workingDirectory, bool redirect,
        IReadOnlyDictionary<string, string>? environment = null, IReadOnlyCollection<string>? unset = null, Encoding? outputEncoding = null)
    {
        var resolved = ResolveExecutable(command);
        var info = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
            StandardOutputEncoding = outputEncoding,
            StandardErrorEncoding = outputEncoding,
            // stdin goes with stdout/stderr: a redirected child has no console to draw a prompt on,
            // so an inherited stdin only lets it block forever on a question no one can see. Tools
            // decide interactivity from stdin being a terminal (pulumi does), so the callers close
            // the pipe right after Start and the child fails fast instead of hanging.
            RedirectStandardInput = redirect,
        };

        if (_searchFirst is not null)
            info.Environment["PATH"] = SearchPath;
        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
            info.Environment[key] = value;
        foreach (var key in unset ?? [])
            info.Environment.Remove(key);

        var isShim = OperatingSystem.IsWindows()
            && (resolved.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase)
                || resolved.EndsWith(".bat", StringComparison.OrdinalIgnoreCase));
        if (isShim)
        {
            info.FileName = "cmd.exe";
            info.Arguments = $"/c \"\"{resolved}\" {arguments}\"";
        }
        else
        {
            info.FileName = resolved;
            info.Arguments = arguments;
        }
        return info;
    }

    private string ResolveExecutable(string command)
    {
        if (Path.IsPathRooted(command) && File.Exists(command)) return command;

        var pathDirs = SearchPath
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [string.Empty];

        // Try PATHEXT extensions first so on Windows `az` resolves to az.cmd (the real
        // launcher) rather than an extensionless bash shim sitting in the same folder.
        foreach (var dir in pathDirs)
        {
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir, command + ext);
                if (File.Exists(candidate)) return candidate;
            }
            var exact = Path.Combine(dir, command);
            if (File.Exists(exact)) return exact;
        }

        // Fallback: some tools install into a user-local bin dir that isn't always on PATH —
        // notably the Claude Code native installer, which drops claude.exe in ~/.local/bin.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] fallbackDirs = [Path.Combine(home, ".local", "bin"), Path.Combine(home, "bin")];
        foreach (var dir in fallbackDirs)
        {
            foreach (var ext in extensions)
            {
                var candidate = Path.Combine(dir, command + ext);
                if (File.Exists(candidate)) return candidate;
            }
            var exact = Path.Combine(dir, command);
            if (File.Exists(exact)) return exact;
        }
        return command;
    }
}
