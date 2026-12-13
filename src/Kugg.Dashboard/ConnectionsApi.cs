using System.Net;
using System.Text.Json;
using Kugg.Boards;
using Microsoft.AspNetCore.Http;
using YamlDotNet.Core;
using static Kugg.Dashboard.DashboardHttp;

namespace Kugg.Dashboard;

internal sealed class ConnectionsApi(DashboardContext context, bool local)
{
    private sealed record Request(string Workspace, string? Id = null, string? Revision = null, string? Yaml = null,
        ConnectionDefinition? Definition = null, string? Name = null, ColumnTrigger? Trigger = null, ConnectionRule? Rule = null,
        string? Method = null, string? ClientId = null, string? Secret = null, string? Site = null);

    private sealed record Usage(string Board, string Name, string Column, string Source, ConnectionRule? Rule, bool Draft = false, bool Removed = false);
    private sealed record Destination(string Board, string Name, string[] Columns);

    private static IEnumerable<Usage> Usages(WorkspaceInfo ws, List<Destination>? destinations = null)
    {
        foreach (var key in Workspaces.Boards(ws))
        {
            var board = BoardDefinition.Load(Workspaces.BoardFolder(ws, key)).Board;
            var draft = new BoardDraft(ws.Folder, key).PendingColumns();
            destinations?.Add(new(key, board.Name, (draft ?? board.Columns)
                .Where(c => c.Steps.Count > 0 && c.States.Count == 0 && !string.IsNullOrWhiteSpace(c.Name))
                .Select(c => c.Name).ToArray()));
            IEnumerable<Usage> Rows(IEnumerable<BoardColumn> columns) =>
                from column in columns from trigger in column.Triggers
                select new Usage(key, board.Name, column.Name, trigger.Source, ConnectionRule.Read(trigger));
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
        var canTest = local && request.HttpContext.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);
        if (action is "test" or "lookup" && !canTest) return Text(403, "Test access on a local Kugg server.");
        try
        {
            var input = await JsonSerializer.DeserializeAsync<Request>(request.Body, BoardJson.Options, token)
                ?? throw new InvalidDataException("Missing request.");
            if (action == "lookup")
            {
                if (!context.Index.Workspaces().Any(w => w.Id == input.Workspace)) return Text(404, "Workspace not found.");
                try { return Json(new { cloudId = await ConnectionPreview.Local.CloudIdAsync(input.Site ?? "", token) }); }
                catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or IOException or InvalidDataException)
                { return Text(400, "Could not look up this Jira Cloud site. Check the URL or enter the Cloud ID manually."); }
            }
            SavedConnection item;
            using (Workspaces.Exclusive())
            {
                var ws = context.Index.Workspaces().SingleOrDefault(w => w.Id == input.Workspace)
                    ?? throw new InvalidDataException("Workspace not found.");
                if (ws.RepositoryError != null) throw new InvalidDataException("The workspace checkout is unavailable.");
                var store = ConnectionStore.Read(ws);
                switch (action)
                {
                    case "list":
                        var destinations = new List<Destination>();
                        var triggers = Usages(ws, destinations).ToList();
                        return Json(new
                        {
                            workspace = ws.Name, canTest, destinations, triggers,
                            connections = store.Items.Select(i => new { i.Definition, i.Revision, i.Path }),
                            repositories = WorkspaceRepos.Of(ws).GroupBy(r => r.Name).Where(g => g.Count() == 1).Select(g => g.Key),
                        });
                    case "format":
                        var parsed = input.Yaml != null ? ConnectionDefinition.ParseDraft(input.Yaml) : input.Definition
                            ?? throw new InvalidDataException("Missing connection.");
                        return Json(new { definition = parsed, yaml = ConnectionDefinition.Writer.Serialize(parsed) });
                    case "save":
                        var definition = Definition(input);
                        if (input.Revision != null && definition.Id != input.Id) return Text(400, "The connection ID cannot change.");
                        store.Save(definition, input.Revision);
                        return Json(new { definition.Id });
                    case "decode":
                        return Json(new { rule = input.Trigger == null ? null : ConnectionRule.Read(input.Trigger) });
                }
                item = store.Get(input.Id ?? "", input.Revision);
                if (action == "disconnect")
                {
                    if (input.Name != item.Definition.Spec.Name) return Text(409, "Confirm the current connection name.");
                    if (Usages(ws).Any(u => u.Rule?.Connection == input.Id))
                        return Text(409, "Remove this connection’s triggers from published boards and drafts first.");
                    store.Disconnect(item);
                    return Json(new { disconnected = true });
                }
                if (action == "encode" && input.Rule != null)
                {
                    input.Rule.Validate(item.Definition);
                    if (input.Rule.Repository is { } identity && WorkspaceRepos.Of(ws).Count(r => r.Name == identity) != 1)
                        return Text(400, "Select a repository from this workspace.");
                    return Json(new ColumnTrigger { Source = item.Definition.Spec.Provider,
                        Settings = ConnectionDefinition.Writer.Serialize(input.Rule).TrimEnd() });
                }
                if (action != "test") return Text(400, "Unknown connection action.");
            }
            // Never hold the workspace lock during network I/O. There is no background client or token cache.
            try
            {
                var matches = await ConnectionPreview.Local.ReadAsync(item.Definition,
                    input.Rule ?? new(item.Definition.Id), input.Method ?? "", input.ClientId, input.Secret ?? "", token);
                return Json(new { matches });
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException
                or InvalidOperationException or FormatException or ArgumentException or IOException)
            { return Text(502, "Could not read the project. Check the connection, credential and network."); }
        }
        catch (InvalidDataException e) { return Text(400, e.Message); }
        catch (InvalidOperationException e) { return Text(409, e.Message); }
        catch (Exception e) when (e is JsonException or YamlException or UnauthorizedAccessException or IOException or ArgumentException)
        { return Text(400, "Check the connection fields and workspace files."); }
    }
}
