using System.Security.Claims;
using Microsoft.Extensions.Hosting;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Kugg.Dashboard.Features.Boards;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Features.Decisions;
using Kugg.Features.WorkspaceFolders;

namespace Kugg.Dashboard.Features.Access;

/// <summary>Only administrators may operate across workspaces. Runner grants always require explicit IDs.</summary>
internal sealed record SharedAccess(string Subject, IReadOnlySet<string>? Workspaces, bool ReadOnly)
{
    internal static SharedAccess? For(ClaimsPrincipal user, bool runner)
    {
        if (user.FindFirst("sub")?.Value is not { } subject || string.IsNullOrWhiteSpace(subject)) return null;
        if (!runner && user.HasClaim("roles", "Kugg.Admin")) return new(subject, null, false);
        var ids = user.FindAll("kugg_workspace").Select(c => c.Value)
            .Where(id => !string.IsNullOrWhiteSpace(id) && id != "*").ToHashSet(StringComparer.Ordinal);
        if (ids.Count == 0) return null;
        // A worker's repository and owner claims belong to exactly one workspace.
        if (runner)
            return ids.Count == 1 && (user.HasClaim("roles", "Kugg.Runner") || user.HasClaim("roles", "Kugg.TeamRunner"))
                ? new(subject, ids, false) : null;
        if (user.HasClaim("roles", "Kugg.Operator")) return new(subject, ids, false);
        return user.HasClaim("roles", "Kugg.Reader") ? new(subject, ids, true) : null;
    }

    internal bool Allows(HttpRequest request) =>
        !ReadOnly || HttpMethods.IsGet(request.Method) || request.Path.StartsWithSegments(BoardHub.Path)
        || request.Path.StartsWithSegments(DashboardServer.McpPath);

    // Explicitly classify server tools. A client-supplied hint must never turn a write into a read.
    internal bool AllowsTool(string name) => !ReadOnly || name is
        "list_workspaces" or "list_boards" or "list_cards" or "get_card" or "get_step" or "get_card_diff"
        or "read_card_file" or "wait_card" or "list_memory" or "get_insights" or "runner_status"
        or "list_skill_proposals" or "get_skill_optimization" or DecisionTool.Name;
}

/// <summary>One issuer per server. An operator can revoke a subject even while a socket or long poll is open.</summary>
internal sealed class RevokedSubjects(string? path) : BackgroundService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<CancellationTokenSource, string> _active = [];
    private HashSet<string>? _blocked = Read(path);

    private static HashSet<string>? Read(string? file)
    {
        if (file == null) return [];
        try
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var subjects = JsonSerializer.Deserialize<string[]>(input);
            return subjects == null || subjects.Any(string.IsNullOrWhiteSpace) ? null : subjects.ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    internal async Task ServeAsync(HttpContext context, SharedAccess access, DateTimeOffset? expires, RequestDelegate next)
    {
        var remaining = expires - DateTimeOffset.UtcNow;
        if (remaining <= TimeSpan.Zero)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        using var lifetime = new CancellationTokenSource();
        lock (_gate)
        {
            if (_blocked == null || _blocked.Contains(access.Subject))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (path != null) _active.Add(lifetime, access.Subject);
        }
        try
        {
            using var abort = lifetime.Token.Register(context.Abort);
            if (remaining is { } time && time.TotalMilliseconds < uint.MaxValue - 1) lifetime.CancelAfter(time);
            await next(context);
        }
        finally
        {
            if (path != null) lock (_gate) _active.Remove(lifetime);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (path == null) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var blocked = Read(path);
            List<Task> pending = [];
            lock (_gate)
            {
                _blocked = blocked;
                foreach (var (source, subject) in _active)
                    if (blocked == null || blocked.Contains(subject)) pending.Add(source.CancelAsync());
            }
            await Task.WhenAll(pending);
        }
    }
}
