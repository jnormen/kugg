using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;

namespace Kugg.Infrastructure.Processes;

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
    private readonly Func<string> _path = CurrentPath;

    public ProcessRunner() { }

    private ProcessRunner(string? searchFirst, string[] missing) => (_searchFirst, _missing) = (searchFirst, missing);

    private ProcessRunner(Func<string> path) => _path = path;

    /// <summary>A runner that reads PATH from <paramref name="path"/> each time it looks for a command.</summary>
    internal static ProcessRunner WithPath(Func<string> path) => new(path);

    /// <summary>This process's PATH, and on Windows also what installers added to it since the process started.</summary>
    /// <remarks>Windows gives a new PATH to new processes only, while a background runner can live for weeks.</remarks>
    internal static string CurrentPath()
    {
        var own = Environment.GetEnvironmentVariable("PATH");
        return !OperatingSystem.IsWindows() ? own ?? string.Empty : JoinPaths(own,
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.Machine),
            Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User));
    }

    /// <summary>The first path as it is, followed by the directories that only the later ones have.</summary>
    internal static string JoinPaths(string? first, params string?[] later)
    {
        static string Key(string directory) => directory.Trim().TrimEnd('/', '\\');
        var known = (first ?? "").Split(Path.PathSeparator).Select(Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = later.SelectMany(path => (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(directory => known.Add(Key(directory)));
        return string.Join(Path.PathSeparator, new[] { first ?? "" }.Concat(added).Where(part => part.Length > 0));
    }

    /// <summary>A runner that looks in <paramref name="directory"/> before PATH, and starts its
    /// children with it first on their PATH, without changing PATH for this whole process: tests put
    /// stand-in tools there and still run beside each other.</summary>
    internal static ProcessRunner WithFirstOnPath(string directory) => new(directory, []);

    /// <summary>A runner to which <paramref name="commands"/> look not installed: tests of the gate
    /// leave out an optional scanner that would take a second per run on a machine that has it.</summary>
    internal static ProcessRunner Without(params string[] commands) => new(null, commands);

    private string SearchPath => _searchFirst is null
        ? _path()
        : _searchFirst + Path.PathSeparator + _path();

    /// <summary>Run a command, delivering each output line (stdout+stderr) to <paramref name="onLine"/>
    /// as it arrives. Lets the caller tail the last N lines live and tee everything to a log. On
    /// cancellation the whole process tree is killed, so a timed-out child never outlives the caller.
    /// The first exception <paramref name="onLine"/> throws stops the child too and is rethrown here.
    /// <paramref name="unset"/> names inherited variables the child must not see.</summary>
    public async Task<int> RunTailedAsync(string command, string arguments, string? workingDirectory, Action<string> onLine, CancellationToken cancellationToken,
        IReadOnlyDictionary<string, string>? environment = null, IReadOnlyCollection<string>? unset = null, Encoding? outputEncoding = null,
        Action<ProcessUsage>? measured = null)
    {
        using var process = new Process { StartInfo = BuildStartInfo(command, arguments, workingDirectory, environment, unset, outputEncoding) };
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
        async Task ReadLinesAsync(StreamReader stream, CancellationToken token)
        {
            while (await stream.ReadLineAsync(token) is { } line)
            {
                token.ThrowIfCancellationRequested();
                Deliver(line);
            }
        }

        process.Start();
        using var sampling = measured == null ? null : new ProcessSampler(process, measured);
        process.StandardInput.Close();
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var output = Task.WhenAll(ReadLinesAsync(process.StandardOutput, drain.Token), ReadLinesAsync(process.StandardError, drain.Token));
        await WaitOrKillAsync(process, output, drain, cancellationToken);
        Volatile.Read(ref failure)?.Throw();
        return process.ExitCode;
    }

    /// <summary>As <see cref="RunTailedAsync"/>, for at most <paramref name="timeout"/>. Returns the
    /// exit code, or null when the command ran out of time and was stopped. Cancelling
    /// <paramref name="cancellationToken"/> still throws.</summary>
    public async Task<int?> RunTimedAsync(string command, string arguments, string? workingDirectory, Action<string> onLine, TimeSpan timeout,
        CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? environment = null, IReadOnlyCollection<string>? unset = null)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(timeout);
        try
        {
            return await RunTailedAsync(command, arguments, workingDirectory, onLine, timer.Token, environment, unset);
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
        IReadOnlyDictionary<string, string>? environment = null, int? maxCharsPerStream = null, Encoding? outputEncoding = null,
        IReadOnlyCollection<string>? unset = null, Action<ProcessUsage>? measured = null, string? inputLine = null)
    {
        if (maxCharsPerStream is { } limit) ArgumentOutOfRangeException.ThrowIfNegative(limit);
        using var process = new Process { StartInfo = BuildStartInfo(command, arguments, workingDirectory, environment, unset, outputEncoding) };
        // Keep stdout and stderr separate: many CLIs (az especially) write warnings to
        // stderr, so a value query's result must be stdout ONLY — otherwise a stderr
        // warning corrupts the captured token / connection string / version.
        process.Start();
        using var sampling = measured == null ? null : new ProcessSampler(process, measured);
        using var drain = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stdout = ReadOutputAsync(process.StandardOutput, maxCharsPerStream, drain.Token);
        var stderr = ReadOutputAsync(process.StandardError, maxCharsPerStream, drain.Token);
        try
        {
            if (inputLine != null)
                await process.StandardInput.WriteLineAsync(inputLine.AsMemory(), cancellationToken);
            process.StandardInput.Close();
        }
        catch
        {
            KillTree(process);
            throw;
        }
        await WaitOrKillAsync(process, Task.WhenAll(stdout, stderr), drain, cancellationToken);
        return new ProcessResult(process.ExitCode, await stdout, await stderr);
    }

    private static async Task WaitOrKillAsync(Process process, Task output, CancellationTokenSource drain, CancellationToken cancellationToken)
    {
        try
        {
            await process.WaitForExitAsync(cancellationToken);
            // A descendant can inherit the pipes and keep them open after the command exits.
            // Never claim success with a truncated result, or wait for an unrelated process to exit.
            drain.CancelAfter(TimeSpan.FromSeconds(3));
            await output.WaitAsync(drain.Token);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested && drain.IsCancellationRequested)
        {
            throw new IOException("The command exited but its output streams did not close.", error);
        }
        catch (OperationCanceledException)
        {
            KillTree(process);
            // Kill is asynchronous. Do not release the working directory while the command still owns it.
            await process.WaitForExitAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(5));
            throw;
        }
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
        string command, string arguments, string? workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null, IReadOnlyCollection<string>? unset = null, Encoding? outputEncoding = null)
    {
        var resolved = ResolveExecutable(command);
        var info = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = outputEncoding,
            StandardErrorEncoding = outputEncoding,
            // stdin goes with stdout/stderr: a redirected child has no console to draw a prompt on,
            // so an inherited stdin only lets it block forever on a question no one can see. Tools
            // decide interactivity from stdin being a terminal (pulumi does), so the callers close
            // the pipe right after Start and the child fails fast instead of hanging.
            RedirectStandardInput = true,
        };

        // A tool found through a newer PATH can need its neighbours there too, such as node for an npm launcher.
        if (SearchPath is { Length: > 0 } path && path != Environment.GetEnvironmentVariable("PATH"))
            info.Environment["PATH"] = path;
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

        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
            : [];

        // A Windows launcher such as az.cmd takes precedence over an extensionless shell shim.
        foreach (var directory in ExecutableDirectories())
        {
            foreach (var extension in extensions)
            {
                var candidate = Path.Combine(directory, command + extension);
                if (File.Exists(candidate)) return candidate;
            }
            var exact = Path.Combine(directory, command);
            if (File.Exists(exact)) return exact;
        }
        return command;
    }

    private IEnumerable<string> ExecutableDirectories()
    {
        foreach (var directory in SearchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            yield return directory;
        // The Claude Code installer can place its launcher outside PATH.
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".local", "bin");
        yield return Path.Combine(home, "bin");
    }
}
