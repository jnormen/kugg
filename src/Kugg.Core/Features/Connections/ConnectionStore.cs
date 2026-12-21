using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Boards.Drafts;
using Kugg.Features.Repositories;
using Kugg.Features.WorkspaceFolders;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Connections;

internal sealed record SavedTrigger(TriggerDefinition Definition, string Path, string Revision);
internal sealed record SavedConnection(ConnectionDefinition Definition, string Path, string Revision);

// All callers that mutate a resource hold the workspace lock across reference and revision checks.
internal sealed class ConnectionStore(WorkspaceInfo workspace)
{
    private readonly Dictionary<string, SavedConnection> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, SavedTrigger> _triggers = new(StringComparer.Ordinal);
    public IEnumerable<SavedTrigger> Triggers => _triggers.Values;
    private readonly Dictionary<string, string> _files = [];
    public IEnumerable<SavedConnection> Items => _items.Values;

    internal static ConnectionStore Read(WorkspaceInfo ws)
    {
        RepositoryWorkspace.ValidateFiles(ws);
        BoardFolders.CheckTarget(ws.RepositoryRoot ?? Workspaces.Root, ws.Folder);
        var store = new ConnectionStore(ws);
        foreach (var file in WorkspaceResources.YamlFiles(ws.Folder))
        {
            BoardFolders.CheckTarget(ws.Folder, file);
            var text = BoardDefinition.ReadText(file);
            foreach (var document in WorkspaceResources.Split(text))
            {
                var trigger = WorkspaceResources.IsTrigger(document);
                if (!trigger && !WorkspaceResources.IsConnection(document)) continue;
                var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(file + "\n" + text)));
                if (trigger)
                {
                    var rule = TriggerDefinition.Parse(document);
                    if (!store._triggers.TryAdd(rule.Id, new(rule, file, hash)))
                        throw new InvalidDataException("Duplicate trigger ID in this workspace.");
                }
                else
                {
                    var definition = ConnectionDefinition.Parse(document);
                    if (!store._items.TryAdd(definition.Id, new(definition, file, hash)))
                        throw new InvalidDataException("Duplicate connection ID in this workspace.");
                }
                store._files[file] = text;
            }
        }
        foreach (var item in store.Triggers) item.Definition.Validate(store.Items.Select(i => i.Definition));
        return store;
    }

    internal void ValidateBindings(string board, IEnumerable<BoardColumn> columns)
    {
        var assigned = Workspaces.Boards(workspace).Where(key => key != board)
            .SelectMany(key => TriggerDefinition.References(BoardDefinition.Load(Workspaces.BoardFolder(workspace, key)).Board.Columns))
            .ToHashSet(StringComparer.Ordinal);
        TriggerDefinition.ValidateBindings(columns, _triggers.Keys.ToHashSet(StringComparer.Ordinal), assigned);
    }

    internal SavedTrigger GetTrigger(string id, string? revision)
    {
        if (!_triggers.TryGetValue(id, out var saved) || saved.Revision != revision)
            throw new InvalidOperationException("Trigger changed. Reload before continuing.");
        return saved;
    }

    internal void SaveTrigger(TriggerDefinition definition, string? revision)
    {
        definition.Validate(Items.Select(i => i.Definition));
        if (definition.Spec.Repository != null)
            throw new InvalidDataException("Choose the repository on the job, outside the trigger.");
        if (revision != null)
        {
            var saved = GetTrigger(definition.Id, revision);
            var spec = definition.Spec with { Repository = saved.Definition.Spec.Repository };
            ReplaceTrigger(saved, ConnectionDefinition.Writer.Serialize(definition with { Spec = spec }));
            return;
        }
        if (_triggers.ContainsKey(definition.Id)) throw new InvalidOperationException("Trigger ID already in use.");
        Create($"trigger-{definition.Id}.yaml", ConnectionDefinition.Writer.Serialize(definition));
    }

    internal void DeleteTrigger(SavedTrigger item)
    {
        foreach (var key in Workspaces.Boards(workspace))
        {
            var board = BoardDefinition.Load(Workspaces.BoardFolder(workspace, key)).Board;
            var draft = new BoardDraft(workspace.Folder, key).PendingColumns();
            if (TriggerDefinition.References(board.Columns).Concat(TriggerDefinition.References(draft ?? [])).Contains(item.Definition.Id))
                throw new InvalidOperationException($"Remove the trigger from {board.Name} and its draft before deleting it.");
        }
        ReplaceTrigger(item, null);
    }

    internal SavedConnection Get(string id, string? revision)
    {
        if (!_items.TryGetValue(id, out var saved) || saved.Revision != revision)
            throw new InvalidOperationException("Connection changed. Reload before continuing.");
        return saved;
    }

    internal void Save(ConnectionDefinition definition, string? revision)
    {
        definition.Validate();
        var yaml = ConnectionDefinition.Writer.Serialize(definition);
        if (revision != null)
        {
            var saved = Get(definition.Id, revision);
            if (saved.Definition.Spec.Provider != definition.Spec.Provider)
                throw new InvalidDataException("Create a new connection to change provider.");
            Replace(saved, yaml);
            return;
        }
        if (_items.ContainsKey(definition.Id)) throw new InvalidOperationException("Connection ID already in use.");
        Create($"connection-{definition.Id}.yaml", yaml);
    }

    private void Create(string name, string yaml)
    {
        var file = Path.Combine(workspace.Folder, name);
        BoardFolders.CheckTarget(workspace.Folder, file);
        if (File.Exists(file) || Directory.Exists(file)) throw new InvalidOperationException("The destination already exists. Choose another ID.");
        AtomicFile.Write(file, yaml, overwrite: false);
    }

    internal void Disconnect(SavedConnection item)
    {
        if (Triggers.Any(t => t.Definition.Spec.Connection == item.Definition.Id))
            throw new InvalidOperationException("Change or delete the triggers using this connection first.");
        Replace(item, null);
    }

    private void ReplaceTrigger(SavedTrigger item, string? yaml) =>
        ReplaceDocument(item.Path, $"trigger-{item.Definition.Id}.yaml", yaml,
            doc => WorkspaceResources.IsTrigger(doc) && TriggerDefinition.Parse(doc).Id == item.Definition.Id);

    private void Replace(SavedConnection item, string? yaml) =>
        ReplaceDocument(item.Path, $"connection-{item.Definition.Id}.yaml", yaml,
            doc => WorkspaceResources.IsConnection(doc) && ConnectionDefinition.Parse(doc).Id == item.Definition.Id);

    private void ReplaceDocument(string path, string ownedName, string? yaml, Func<string, bool> matches)
    {
        BoardFolders.CheckTarget(workspace.Folder, path);
        var before = _files[path];
        if (BoardDefinition.ReadText(path) != before) throw new InvalidOperationException("File changed. Reload before continuing.");
        // Preserve other documents, separators and comments in a shared file.
        var (start, doc) = WorkspaceResources.Documents(before).Single(d => matches(d.Text));
        var replacement = yaml?.ReplaceLineEndings(before.Contains("\r\n") ? "\r\n" : "\n") ?? "";
        if (start > 0 && before[start - 1] != '\n') replacement = (before.Contains("\r\n") ? "\r\n" : "\n") + replacement;
        var text = before[..start] + replacement + before[(start + doc.Length)..];
        if (text.Length == 0 && Path.GetFileName(path) == ownedName) File.Delete(path);
        else AtomicFile.Write(path, text);
    }
}

// These optional filters describe an on-demand preview. They never enable execution.
internal sealed record ConnectionRule(string Connection, string? Status = null, string? Label = null, string? Repository = null, string? IssueType = null)
{
    public ConnectionRule() : this("") { }

    internal static ConnectionRule? Read(ColumnTrigger trigger)
    {
        if (trigger.Source is not ("jira" or "azure-devops") || trigger.Settings == null) return null;
        try
        {
            var rule = ConnectionDefinition.Reader.Deserialize<ConnectionRule>(trigger.Settings);
            return string.IsNullOrEmpty(rule?.Connection) ? null : rule;
        }
        catch (YamlException) { return null; } // Preserve reserved, user-defined YAML settings as-is.
    }

    internal static void ValidateReferences(IEnumerable<BoardColumn> columns, Func<IEnumerable<ConnectionDefinition>> read)
    {
        Dictionary<string, ConnectionDefinition>? connections = null;
        foreach (var trigger in columns.SelectMany(c => c.Triggers))
        {
            if (Read(trigger) is not { } rule) continue;
            connections ??= read().ToDictionary(c => c.Id);
            if (!connections.TryGetValue(rule.Connection, out var saved) || saved.Spec.Provider != trigger.Source)
                throw new InvalidDataException("Choose an existing connection for the trigger.");
            rule.Validate(saved);
        }
    }

    internal void Validate(ConnectionDefinition definition)
    {
        if (Connection != definition.Id) throw new InvalidDataException("Choose a connection in this workspace.");
        foreach (var filter in new[] { Status, Label, IssueType })
            if (filter != null && !Regex.IsMatch(filter, @"\A[\p{L}\p{N} _./-]{1,80}\z"))
                throw new InvalidDataException("Use letters, numbers, spaces, dots, slashes, dashes or underscores in filters.");
    }
}
