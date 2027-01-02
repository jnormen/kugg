using System.Collections.Concurrent;
using System.Text.Json;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Connections;
using Kugg.Features.Incoming;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using YamlDotNet.Core;

namespace Kugg.Dashboard.Features.Connections;

/// <summary>How the last check of a trigger went, for the Triggers page.</summary>
internal sealed record TriggerCheck(DateTimeOffset At, int Matches, string? Error);

/// <summary>
/// Asks each system for matching tickets at the trigger's own interval, while the server runs. Only a published trigger
/// whose connection is signed in is asked for. New tickets become cards that wait for a person to start them.
/// A ticket that still matches is read again each time and leads to the card it already has.
/// </summary>
internal sealed class TriggerPolling(ConnectionPreview reader, CredentialStore credentials,
    Func<IReadOnlyList<WorkspaceInfo>> workspaces, TimeProvider clock, ILogger? logger = null) : BackgroundService
{
    private static readonly TimeSpan Pulse = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LongestWait = TimeSpan.FromHours(1);

    private sealed record State(string Stamp, DateTimeOffset Next, int Failures, TriggerCheck Check);
    private readonly ConcurrentDictionary<(string Workspace, string Trigger), State> _states = new();

    internal TriggerCheck? Last(string workspace, string trigger) => _states.GetValueOrDefault((workspace, trigger))?.Check;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Pulse, clock);
        do
        {
            try { await CheckAsync(stoppingToken); }
            catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException) { Log(e); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Asks for every trigger that is due.</summary>
    internal async Task CheckAsync(CancellationToken token)
    {
        foreach (var workspace in workspaces())
        {
            if (!credentials.Any(workspace.Id)) continue;
            ConnectionStore store;
            try { store = ConnectionStore.Read(workspace); }
            catch (Exception e) when (Expected(e)) { Log(e); continue; }
            foreach (var trigger in store.Triggers)
            {
                token.ThrowIfCancellationRequested();
                await CheckAsync(workspace, store, trigger, token);
            }
        }
    }

    private async Task CheckAsync(WorkspaceInfo workspace, ConnectionStore store, SavedTrigger trigger, CancellationToken token)
    {
        var key = (workspace.Id, trigger.Definition.Id);
        var connection = store.Items.SingleOrDefault(c => c.Definition.Id == trigger.Definition.Spec.Connection);
        if (connection == null || credentials.Stamp(workspace.Id, connection.Definition) is not { } signedIn)
        {
            _states.TryRemove(key, out _);
            return;
        }
        // A changed trigger, connection or sign-in is tried at once.
        var stamp = string.Join('|', trigger.Revision, connection.Revision, signedIn);
        var state = _states.GetValueOrDefault(key);
        var now = clock.GetUtcNow();
        if (state?.Stamp == stamp && now < state.Next) return;
        var failures = state?.Stamp == stamp ? state.Failures : 0;
        var interval = trigger.Definition.Spec.Every;
        try
        {
            if (IncomingWork.Receiver(workspace, trigger.Definition.Id) is not { } board)
            {
                _states.TryRemove(key, out _);
                return;
            }
            var signIn = credentials.Read(workspace.Id, connection.Definition)
                ?? throw new InvalidDataException("Sign in to the connection again.");
            var (matches, error) = await ReceiveAsync(workspace, board, trigger, connection, signIn, token);
            _states[key] = new(stamp, now + interval, 0, new(now, matches, error));
        }
        catch (Exception e) when (Expected(e) && !token.IsCancellationRequested)
        {
            Log(e);
            var wait = TimeSpan.FromTicks(Math.Min(LongestWait.Ticks, interval.Ticks * (1L << Math.Min(failures, 10))));
            if (wait < interval) wait = interval;
            if (e.Data[ProviderHttp.RetryAfter] is TimeSpan asked && asked > wait) wait = asked;
            _states[key] = new(stamp, now + wait, failures + 1, new(now, 0, e is InvalidDataException ? e.Message : "Could not reach the provider or read its answer. Kugg tries again."));
        }
    }

    private async Task<(int, string?)> ReceiveAsync(WorkspaceInfo workspace, string board, SavedTrigger trigger, SavedConnection connection,
        SignIn signIn, CancellationToken token)
    {
        var work = IncomingWork.Open(workspace.Id, board, trigger.Definition.Id);
        var issues = await reader.AllAsync(connection.Definition, trigger.Definition.Spec.PreviewRule(), signIn, token);
        // The trigger or the board may have changed while the provider answered.
        work.Recheck();
        var scope = ConnectionPreview.ProviderOf(connection.Definition.Spec).Scope(connection.Definition.Spec);
        var failed = new List<string>();
        foreach (var issue in issues.DistinctBy(i => i.Reference, StringComparer.Ordinal))
        {
            // One ticket that cannot become a card must not hold up the others.
            try { await work.AcceptAsync(scope, issue.Reference, issue.Tags, IncomingWork.TicketRequest(issue.Reference), token); }
            catch (Exception e) when (Expected(e) && !token.IsCancellationRequested)
            {
                Log(e);
                failed.Add(issue.Reference);
            }
        }
        return (issues.Length, failed.Count > 0 ? "Could not create a job for " + string.Join(", ", failed.Take(5)) + "." :
            issues.Length == ConnectionPreview.Most ? $"Only the {ConnectionPreview.Most} latest matches were read. Use a narrower filter." : null);
    }

    private static bool Expected(Exception e) => e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException
        or InvalidOperationException or JsonException or KeyNotFoundException or FormatException or ArgumentException
        or UnauthorizedAccessException or YamlException;

    private void Log(Exception e)
    {
        if (logger?.IsEnabled(LogLevel.Warning) == true) logger.TriggerCheckFailed(e);
    }
}

internal static partial class TriggerPollingLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "A check for matching tickets failed.")]
    internal static partial void TriggerCheckFailed(this ILogger logger, Exception error);
}
