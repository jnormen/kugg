using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Kugg.Dashboard.Features.Access;
using Kugg.Dashboard.Features.Runners;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;
using Kugg.Infrastructure.Storage;

using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Jobs;

/// <summary>Starting a card and answering one from the page.</summary>
/// <param name="agents">What runs the cards' agents instead of an agent CLI on this machine: a test's own.</param>
/// <param name="steps">The steps that wait for a runner.</param>
/// <param name="externalRunnersOnly">True when this server runs no in-process runner (external runners hold the checkouts).</param>
internal sealed partial class CardsApi(DashboardContext context, CardRuns runs, IAgentRunner? agents, IStepExecutor steps, bool externalRunnersOnly = false)
{
    private const int MaxBodyBytes = 65536;

    private sealed record CardReply(string Workspace, string Job, int Visit, string Answer, bool Rework, bool Cancel = false,
        DateTimeOffset? InterruptedAt = null, string? Consult = null, bool Stop = false, bool Remember = false, bool DiscardUnfinishedWork = false, DateTimeOffset? ReleaseAt = null, string? Runner = null);
    private sealed record NewCard(string Workspace, string Request, bool Auto = false, string? Tool = null, string? Model = null, string? Reference = null, string? Repository = null, string[]? Attachments = null, string[]? OtherRepositories = null, string[]? Tags = null);
    private sealed record ValidatedCard(NewCard Input, string? Tool, string? Model, string? Owner);
    private sealed record DeleteCard(string Workspace, string Job, string Name, DateTimeOffset Updated);

    /// <param name="Runner">The computer with the old work.</param>
    private sealed record OldWorkReply(string Workspace, string Job, string Runner, bool ThrowAway);

    public async Task<(int, string, byte[])> SettleOldWorkAsync(HttpRequest request, McpCards? cards, CancellationToken token)
    {
        var (reply, error) = await TryReadBodyAsync<OldWorkReply>(request, "Invalid request size.", "Invalid request.", token);
        if (error is { } failed) return failed;
        if (string.IsNullOrEmpty(reply?.Job) || string.IsNullOrEmpty(reply.Runner)) return Text(400, "Choose a job and a computer.");
        if (cards == null || context.FindBoard(reply.Workspace) == null) return Text(404, "Board not found.");
        try { return Text(200, await cards.SettleOldWorkAsync(reply.Workspace, reply.Job, new(reply.Runner, reply.ThrowAway, SharedIdentity.Starter(request.HttpContext)))); }
        catch (Exception e) when (e is ModelContextProtocol.McpException or IOException or InvalidOperationException or InvalidDataException) { return Text(409, e.Message); }
    }

    public async Task<(int, string, byte[])> DeleteAsync(HttpRequest request, CancellationToken token)
    {
        var (edit, error) = await TryReadBodyAsync<DeleteCard>(request, "Invalid request size.", "Invalid request.", token);
        if (error is { } failed) return failed;
        if (edit == null || string.IsNullOrEmpty(edit.Job) || edit.Job != edit.Name) return Text(400, "Confirm the card ID.");
        try { return await Cards.EditMembershipAsync(() => Delete(edit), token); }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException or UnauthorizedAccessException or JsonException)
        { return Text(409, e.Message); }
    }

    private (int, string, byte[]) Delete(DeleteCard edit)
    {
        if (context.FindBoard(edit.Workspace) is not { } target) return Text(404, "Board not found.");
        // A transferred card is displayed as id~origin. Always change its original store.
        var parts = edit.Job.Split('~');
        var home = parts.Length == 1 ? target.BoardKey : parts[1];
        if (parts.Length > 2 || !Workspaces.Boards(target.Workspace).Contains(home))
            return Text(404, "Card not found.");
        var source = CardStore.Runtime(target.Repo.Path, home);
        CardArchive.Add(source, parts[0], "Archived by the owner.", card =>
        {
            if (card.Updated != edit.Updated || (card.Workflow?.CurrentWorkspace ?? home) != target.BoardKey)
                throw new InvalidOperationException("The card changed or moved. Refresh and try again.");
        });
        return Text(200, "Job archived.");
    }

    public async Task<(int, string, byte[])> AnswerAsync(HttpRequest request, CancellationToken token)
    {
        var (reply, error) = await TryReadBodyAsync<CardReply>(request, "Invalid response size.", "Invalid response.", token);
        if (error is { } failed) return failed;
        if (reply is null) return Text(StatusCodes.Status400BadRequest, "Invalid response.");
        if (reply.Consult != null && context.Index.VisibilityConfigured)
            return Text(403, "Local consultations are unavailable on a shared server.");
        var board = context.FindBoard(reply.Workspace);
        var withoutText = IsTextlessReply(reply);
        if (board is null || !IsValidReply(reply, withoutText))
            return Text(StatusCodes.Status400BadRequest, "Select a workspace and enter an answer.");
        var executor = steps;
        if (reply.Runner != null)
        {
            if (reply.InterruptedAt == null || reply.Stop || reply.Cancel || reply.Consult != null ||
                reply.DiscardUnfinishedWork || reply.ReleaseAt != null || !externalRunnersOnly || steps is not RunnerQueue queue)
                return Text(400, "Choose a runner only when resuming an interrupted step.");
            var target = queue.ResumeTargets(board, reply.Job).FirstOrDefault(candidate => candidate.Id == reply.Runner);
            if (target == null) return Text(409, "That runner is unavailable or no longer matches this card. Refresh and choose again.");
            executor = queue.ResumeOn(target);
        }
        var actor = SharedIdentity.Starter(request.HttpContext);
        var refused = await runs.LaunchAsync(accepted => Cards.ExecuteAsync(
            BuildReplyRequest(board, reply, withoutText, accepted) with
            {
                Steps = executor, AnsweredBy = actor, AdmissionToken = request.HttpContext.RequestAborted,
            }, runs.Output, runs.ReportFailure, runs.Token));
        return AnswerResponse(refused, reply.Consult);
    }

    internal (int, string, byte[]) Runners(string? boardId, string? job, string? workspace = null)
    {
        if (steps is not RunnerQueue queue) return Text(404, "Runner queue unavailable.");
        if (workspace != null && !context.Index.Workspaces().Any(ws => ws.Id == workspace)) return Text(404, "Workspace not found.");
        if (boardId == null && job == null) return Json(queue.DashboardStatus(context.Index.VisibleWorkspaces, workspace));
        if (!externalRunnersOnly) return Text(404, "External runner mode required.");
        if (context.FindBoard(boardId) is not { } board || string.IsNullOrWhiteSpace(job)) return Text(404, "Card not found.");
        return Json(new { Targets = queue.ResumeTargets(board, job) });
    }

    public async Task<(int, string, byte[])> StartCardAsync(HttpRequest request, CancellationToken token)
    {
        var (card, error) = await TryReadBodyAsync<NewCard>(request, "Keep the request under 64 KiB.", "Invalid request.", token);
        if (error is { } failed) return failed;
        if (card is null) return Text(StatusCodes.Status400BadRequest, "Invalid request.");
        var board = context.FindBoard(card.Workspace);
        if (string.IsNullOrWhiteSpace(card.Request) || board == null)
            return Text(StatusCodes.Status400BadRequest, "Select a board and describe the work.");
        if (ValidateToolAndModel(card, out var tool, out var model) is { } validationError)
            return validationError;
        var runnerRepo = externalRunnersOnly && card.Repository is { Length: > 0 } identity
            && WorkspaceRepos.Of(board.Workspace).Any(r => r.RunnerOnly && r.Identity == identity);
        var root = ResolveCardRoot(board, runnerRepo ? null : card.Repository);
        if (root == null) return Text(StatusCodes.Status409Conflict, $"{card.Repository} is not checked out on this machine.");
        var owner = SharedIdentity.Starter(request.HttpContext);
        var (id, createError) = await CreateCardAsync(root, board.BoardKey, new(card, tool, model, owner), runnerRepo ? new("", owner, card.Repository!) : null, token);
        if (createError is { } failedCreate) return failedCreate;
        if (id is null) return Text(StatusCodes.Status409Conflict, "Could not create card.");
        // A card without a CLI waits to be taken over from a CLI; one without its repository waits for the answer.
        if (tool == null || CardStore.Runtime(root, board.BoardKey).Board.Find(id)?.AwaitingRepositoryAt != null)
            return Text(StatusCodes.Status202Accepted, id);
        var refused = await runs.LaunchAsync(accepted => Cards.ExecuteAsync(
            new(root, board.BoardKey, id) { Accepted = accepted, Agents = agents, Steps = steps }, runs.Output, runs.ReportFailure, runs.Token));
        return refused == null
            ? Text(StatusCodes.Status202Accepted, id)
            : Text(StatusCodes.Status409Conflict, $"Card {id} was created but could not start: {refused}");
    }

    private async Task<(T? Value, (int, string, byte[])? Error)> TryReadBodyAsync<T>(
        HttpRequest request, string sizeError, string parseError, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace"))
            return (default, Text(StatusCodes.Status403Forbidden, "Same-origin workspace request required."));
        if (BodyLength(request) is < 1 or > MaxBodyBytes)
            return (default, Text(StatusCodes.Status400BadRequest, sizeError));
        try
        {
            var body = await JsonSerializer.DeserializeAsync<T>(request.Body, BoardJson.Options, token);
            return body == null ? (default, Text(StatusCodes.Status400BadRequest, parseError)) : (body, null);
        }
        catch (JsonException) { return (default, Text(StatusCodes.Status400BadRequest, parseError)); }
    }

    private static bool IsTextlessReply(CardReply reply) =>
        reply.Cancel || reply.Stop || reply.InterruptedAt != null || reply.Consult != null;

    private static bool IsValidReply(CardReply reply, bool withoutText)
    {
        if (string.IsNullOrWhiteSpace(reply.Job)) return false;
        if (!withoutText && string.IsNullOrWhiteSpace(reply.Answer)) return false;
        return !(withoutText && reply.Rework);
    }

    private CardRequest BuildReplyRequest(BoardSource board, CardReply reply, bool withoutText, Action accepted)
    {
        var resumingInterrupted = !reply.Cancel && !reply.Stop && reply.InterruptedAt != null;
        return new(board.Repo.Path, board.BoardKey, reply.Job)
        {
            Cancel = reply.Cancel, Stop = reply.Stop, ReleaseAt = reply.ReleaseAt, Consult = reply.Consult, Remember = reply.Remember && !withoutText,
            Instructions = !reply.Cancel && reply.InterruptedAt != null && !string.IsNullOrWhiteSpace(reply.Answer) ? reply.Answer : null,
            DiscardUnfinishedWork = reply.DiscardUnfinishedWork && resumingInterrupted,
            Answer = withoutText ? null : reply.Answer, Rework = reply.Rework,
            Guard = new(reply.Visit, reply.InterruptedAt), Accepted = accepted, Agents = agents, Steps = steps,
        };
    }

    private static (int, string, byte[]) AnswerResponse(string? refused, string? consult)
    {
        if (refused != null) return Text(StatusCodes.Status409Conflict, refused);
        return Text(StatusCodes.Status202Accepted, consult == null ? "Answer saved." : "Asked.");
    }

    private static (int, string, byte[])? ValidateToolAndModel(NewCard card, out string? tool, out string? model)
    {
        tool = string.IsNullOrWhiteSpace(card.Tool) ? null : card.Tool.Trim();
        model = string.IsNullOrWhiteSpace(card.Model) ? null : card.Model.Trim();
        if (tool != null && !AgentCli.IsToolId(tool))
            return Text(StatusCodes.Status400BadRequest, "Choose a valid runner tool identifier.");
        if (tool == null && model != null)
            return Text(StatusCodes.Status400BadRequest, "Choose an agent CLI before naming a starting model.");
        if (model != null && !BoardDefinition.ModelId(model))
            return Text(StatusCodes.Status400BadRequest, "Choose a valid starting model.");
        return null;
    }

    private static string? ResolveCardRoot(BoardSource board, string? repository)
    {
        return repository is { Length: > 0 } chosen
            ? CardRepository.CheckoutOf(chosen, board.Repo.Path)
            : board.Workspace.RepositoryRoot ?? board.Workspace.Folder;
    }

    private async Task<(string? Id, (int, string, byte[])? Error)> CreateCardAsync(
        string root, string boardKey, ValidatedCard card, CardRepository.Origin? origin, CancellationToken token)
    {
        try
        {
            // Without an explicit CLI the card waits in its trigger column until claimed from a CLI.
            var id = await Cards.CreateAsync(new(root, boardKey, card.Input.Request.Trim())
            {
                Model = card.Model, Auto = card.Input.Auto, Tool = card.Tool, Reference = card.Input.Reference, Tags = card.Input.Tags ?? [],
                VerifiedStarter = card.Owner, Origin = origin, Attachments = card.Input.Attachments ?? [], OtherRepositories = card.Input.OtherRepositories ?? [],
                Source = ColumnTrigger.Dashboard, Runners = externalRunnersOnly, AwaitingTakeover = card.Tool == null,
            }, token);
            return (id, null);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or InvalidDataException)
        { return (null, Text(StatusCodes.Status409Conflict, e.Message)); }
    }
}
