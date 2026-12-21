using System.ComponentModel;
using Kugg.Dashboard.Features.Skills;
using Kugg.Dashboard.Infrastructure.Mcp;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Harnesses;
using Kugg.Infrastructure.Storage;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard.Features.Runners;

/// <summary>Live runner diagnostics over MCP: which runners are connected, which CLIs and
/// repositories they advertise, and which queued steps wait for a matching runner.</summary>
[McpServerToolType]
internal sealed class RunnerTools(RunnerQueue queue, BoardIndex index)
{
    [McpServerTool(Name = "runner_status", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Connected and recently seen runners (their CLIs, owners, team flag and advertised Git repositories), plus steps currently queued or leased in the runner queue with how many online runners match each waiting step.")]
    public RunnerQueueSnapshot RunnerStatus() => McpErrors.Explained(() => queue.Snapshot(index.VisibleWorkspaces));
}

internal sealed record RunnerQueueSnapshot(bool ExternalRunnersOnly, IReadOnlyList<RunnerInfo> Runners,
    IReadOnlyList<QueuedStepInfo> QueuedSteps, int PendingCleanups);

internal sealed record RunnerInfo(string Runner, bool Online, bool Polling, bool Team, bool CanPublish,
    IReadOnlyList<string> Clis, IReadOnlyList<string> Owners, IReadOnlyList<string> Repositories, DateTimeOffset LastSeen, bool RecoveryEnabled,
    int? Capacity = null, bool SkillOpt = false,
    IReadOnlyDictionary<string, MeasurementSupport>? Measurements = null,
    IReadOnlyDictionary<string, HarnessReport>? Harnesses = null);

internal sealed record QueuedStepInfo(string AssignmentId, string Board, string Card, string Step, string StepName,
    bool Leased, int Attempt, string WaitingFor, DateTimeOffset OfferedAt, DateTimeOffset? LeaseExpiresAt, int MatchingOnlineRunners);
