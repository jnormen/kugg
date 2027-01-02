using System.Net;
using System.Text.Json;
using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Dashboard.Infrastructure.Hosting;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Connections;
using Kugg.Features.WorkspaceFolders;
using Microsoft.AspNetCore.Http;
using YamlDotNet.Core;
using static Kugg.Dashboard.Infrastructure.Hosting.DashboardHttp;

namespace Kugg.Dashboard.Features.Connections;

/// <param name="local">A server on this computer, reached only from it.</param>
/// <param name="locked">A server on this computer that accepts only pages opened with its key, as the container of <c>kugg dashboard</c>.</param>
internal sealed class ConnectionsApi(DashboardContext context, bool local, CredentialStore credentials, TriggerPolling? polling = null,
    bool locked = false, ConnectionPreview? preview = null)
{
    private readonly ConnectionPreview _reader = preview ?? ConnectionPreview.Local;

    private sealed record Request(string Workspace, string? Id = null, string? Revision = null, string? Yaml = null,
        ConnectionDefinition? Definition = null, string? Name = null, ColumnTrigger? Trigger = null, ConnectionRule? Rule = null,
        string? Method = null, string? ClientId = null, string? Secret = null, string? Site = null, TriggerDefinition? Resource = null);

    private sealed record Usage(string Board, string Name, string Column, string Source, ConnectionRule? Rule, string? TriggerId, bool Draft = false, bool Removed = false);
    private static IEnumerable<Usage> Usages(WorkspaceInfo ws)
    {
        foreach (var key in Workspaces.Boards(ws))
        {
            var board = BoardDefinition.Load(Workspaces.BoardFolder(ws, key)).Board;
            var draft = new BoardDraft(ws.Folder, key).PendingColumns();
            IEnumerable<Usage> Rows(IEnumerable<BoardColumn> columns) =>
                from column in columns from trigger in column.Triggers
                select new Usage(key, board.Name, column.Name, trigger.Source, ConnectionRule.Read(trigger),
                    trigger.Source == ColumnTrigger.Reference ? trigger.Settings : null);
            var live = Rows(board.Columns).ToList();
            var pending = draft == null ? live : Rows(draft).ToList();
            foreach (var row in live)
                yield return pending.Contains(row) ? row : row with { Removed = true };
            foreach (var row in pending.Except(live))
                yield return row with { Draft = true };
        }
    }

    private static ConnectionDefinition Definition(Request input)
    {
        var definition = input.Yaml != null ? ConnectionDefinition.Parse(input.Yaml) : input.Definition
            ?? throw new InvalidDataException("Missing connection.");
        definition.Validate();
        return definition;
    }

    internal async Task<(int, string, byte[])> ActionAsync(HttpRequest request, string action, CancellationToken token)
    {
        if (!context.FromThisPage(request, "workspace")) return Text(403, "Same-origin workspace request required.");
        if (BodyLength(request) is < 1 or > 65536) return Text(413, "Invalid connection request size.");
        // A container sees its own gateway as the caller. There the key has already proved who opened the page.
        var canTest = locked || local && request.HttpContext.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);
        if (action is "test" or "lookup" or "sign-in" or "sign-out" && !canTest) return Text(403, "Test access on a local Kugg server.");
        try
        {
            var input = await JsonSerializer.DeserializeAsync<Request>(request.Body, BoardJson.Options, token)
                ?? throw new InvalidDataException("Missing request.");
            if (action == "lookup") return await LookupAsync(input, token);
            if (action is not ("test" or "sign-in"))
                return await Workspaces.ExclusiveAsync(() => Edit(Workspace(input), action, input, canTest), token);
            var item = await Workspaces.ExclusiveAsync(
                () => ConnectionStore.Read(Workspace(input)).Get(input.Id ?? "", input.Revision), token);
            return action == "test" ? await TestAsync(item, input, token) : await SignInAsync(item, input, token);
        }
        catch (InvalidDataException e) { return Text(400, e.Message); }
        catch (InvalidOperationException e) { return Text(409, e.Message); }
        catch (Exception e) when (e is JsonException or YamlException or UnauthorizedAccessException or IOException or ArgumentException)
        { return Text(400, "Check the connection fields and workspace files."); }
    }

    private WorkspaceInfo Workspace(Request input)
    {
        var ws = context.Index.Workspaces().SingleOrDefault(w => w.Id == input.Workspace)
            ?? throw new InvalidDataException("Workspace not found.");
        if (ws.RepositoryError != null) throw new InvalidDataException("The workspace checkout is unavailable.");
        return ws;
    }

    private async Task<(int, string, byte[])> LookupAsync(Request input, CancellationToken token)
    {
        if (!context.Index.Workspaces().Any(w => w.Id == input.Workspace)) return Text(404, "Workspace not found.");
        try { return Json(new { cloudId = await _reader.CloudIdAsync(input.Site ?? "", token) }); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or IOException or InvalidDataException)
        { return Text(400, "Could not look up this Jira Cloud site. Check the URL or enter the Cloud ID manually."); }
    }

    /// <summary>Keep a sign-in only after the project has been read with it.</summary>
    private async Task<(int, string, byte[])> SignInAsync(SavedConnection item, Request input, CancellationToken token)
    {
        if (string.IsNullOrEmpty(input.Secret)) return Text(400, "Enter a credential.");
        var (status, type, body) = await TestAsync(item, input with { Rule = null }, token);
        if (status != 200) return (status, type, body);
        return await Workspaces.ExclusiveAsync(() =>
        {
            var ws = Workspace(input);
            // The connection may have been changed or removed while the provider answered.
            var current = ConnectionStore.Read(ws).Get(item.Definition.Id, item.Revision);
            credentials.Save(ws.Id, current.Definition, new(input.Method!, input.ClientId, input.Secret));
            WorkspaceActivity.Record(ws, "Connection signed in", current.Definition.Id);
            return Json(new { signedIn = true });
        }, token);
    }

    private async Task<(int, string, byte[])> TestAsync(SavedConnection item, Request input, CancellationToken token)
    {
        // Never hold the workspace lock during network I/O.
        try
        {
            var signIn = string.IsNullOrEmpty(input.Secret) ? credentials.Read(input.Workspace, item.Definition)
                : new SignIn(input.Method ?? "", input.ClientId, input.Secret);
            var matches = await _reader.ReadAsync(item.Definition,
                input.Rule ?? new(item.Definition.Id), signIn?.Method ?? "", signIn?.ClientId, signIn?.Secret ?? "", token);
            return Json(new { matches = matches.Select(m => m.Reference), tags = matches.Where(m => m.Tags.Count > 0).ToDictionary(m => m.Reference, m => m.Tags) });
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException
            or InvalidOperationException or FormatException or ArgumentException or IOException)
        { return Text(502, "Could not read the project. Check the connection, credential and network."); }
    }

    private object Shown(WorkspaceInfo ws, SavedConnection item)
    {
        var saved = credentials.Read(ws.Id, item.Definition);
        return new
        {
            item.Definition, item.Revision, item.Path, signedIn = saved != null, account = saved?.ClientId,
            methods = ConnectionProviders.Get(item.Definition.Spec.Provider).SignInMethods
        };
    }

    private (int, string, byte[]) Edit(WorkspaceInfo ws, string action, Request input, bool canTest)
    {
        var store = ConnectionStore.Read(ws);
        switch (action)
        {
            case "list":
                return Json(new
                {
                    workspace = ws.Name, canTest, usages = Usages(ws).ToList(),
                    triggers = store.Triggers,
                    connections = store.Items.Select(i => Shown(ws, i)),
                    checks = store.Triggers.Select(t => new { t.Definition.Id, check = polling?.Last(ws.Id, t.Definition.Id) })
                        .Where(t => t.check != null).ToDictionary(t => t.Id, t => t.check),
                });
            case "trigger-format":
            case "trigger-check":
            case "trigger-save":
                return EditTrigger(ws, store, input, action);
            case "trigger-delete":
                var trigger = store.GetTrigger(input.Id ?? "", input.Revision);
                if (input.Name != trigger.Definition.Spec.Name) return Text(409, "Confirm the current trigger name.");
                store.DeleteTrigger(trigger);
                WorkspaceActivity.Record(ws, "Trigger removed", trigger.Definition.Id);
                return Json(new { deleted = true });
            case "format":
                var parsed = input.Yaml != null ? ConnectionDefinition.ParseDraft(input.Yaml) : input.Definition
                    ?? throw new InvalidDataException("Missing connection.");
                return Json(new { definition = parsed, yaml = ConnectionDefinition.Writer.Serialize(parsed) });
            case "save":
                var definition = Definition(input);
                if (input.Revision != null && definition.Id != input.Id) return Text(400, "The connection ID cannot change.");
                store.Save(definition, input.Revision);
                WorkspaceActivity.Record(ws, "Connection saved", definition.Id);
                return Json(new { definition.Id });
            case "decode":
                return Json(new { rule = input.Trigger == null ? null : ConnectionRule.Read(input.Trigger) });
        }
        return EditSaved(ws, store, input, action);
    }

    private static (int, string, byte[]) EditTrigger(WorkspaceInfo ws, ConnectionStore store, Request input, string action)
    {
        var resource = input.Yaml != null ? TriggerDefinition.Parse(input.Yaml, action == "trigger-format")
            : input.Resource?.Current() ?? throw new InvalidDataException("Missing trigger.");
        if (resource.Spec == null) return Text(400, "Missing trigger spec.");
        if (resource.Spec.Repository != null)
            return Text(400, "Choose the repository on the job, outside the trigger.");
        if (action == "trigger-format")
            return Json(new { definition = resource, yaml = ConnectionDefinition.Writer.Serialize(resource) });
        if (input.Revision != null && resource.Id != input.Id) return Text(400, "The trigger ID cannot change.");
        if (action == "trigger-check")
        {
            resource.Validate(store.Items.Select(i => i.Definition));
            return Json(new { rule = resource.Spec.PreviewRule() });
        }
        store.SaveTrigger(resource, input.Revision);
        WorkspaceActivity.Record(ws, "Trigger saved", resource.Id);
        return Json(new { resource.Id });
    }

    private (int, string, byte[]) EditSaved(WorkspaceInfo ws, ConnectionStore store, Request input, string action)
    {
        var item = store.Get(input.Id ?? "", input.Revision);
        if (action == "sign-out")
        {
            credentials.Delete(ws.Id, item.Definition.Id);
            WorkspaceActivity.Record(ws, "Connection signed out", item.Definition.Id);
            return Json(new { signedIn = false });
        }
        if (action == "disconnect")
        {
            if (input.Name != item.Definition.Spec.Name) return Text(409, "Confirm the current connection name.");
            if (Usages(ws).Any(u => u.Rule?.Connection == input.Id))
                return Text(409, "Remove this connection’s triggers from published boards and drafts first.");
            store.Disconnect(item);
            credentials.Delete(ws.Id, item.Definition.Id);
            WorkspaceActivity.Record(ws, "Connection disconnected", item.Definition.Id);
            return Json(new { disconnected = true });
        }
        if (action == "encode" && input.Rule != null)
        {
            input.Rule.Validate(item.Definition);
            // Preserve old inline settings when the user edits filters. The form cannot assign a repository.
            var previous = input.Trigger == null ? null : ConnectionRule.Read(input.Trigger);
            var updated = input.Rule with { Repository = previous?.Repository };
            return Json(new ColumnTrigger { Source = item.Definition.Spec.Provider,
                Settings = ConnectionDefinition.Writer.Serialize(updated).TrimEnd() });
        }
        return Text(400, "Unknown connection action.");
    }
}
