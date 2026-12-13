using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using YamlDotNet.Core;

namespace Kugg.Boards;

internal sealed record SavedConnection(ConnectionDefinition Definition, string Path, string Revision);

// All callers that mutate a resource hold the workspace lock across reference and revision checks.
internal sealed class ConnectionStore(WorkspaceInfo workspace)
{
    private readonly Dictionary<string, SavedConnection> _items = new(StringComparer.OrdinalIgnoreCase);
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
            foreach (var document in WorkspaceResources.Split(text).Where(WorkspaceResources.IsConnection))
            {
                var definition = ConnectionDefinition.Parse(document);
                var hash = SHA256.HashData(Encoding.UTF8.GetBytes(file + "\n" + text));
                if (!store._items.TryAdd(definition.Id, new(definition, file, Convert.ToHexStringLower(hash))))
                    throw new InvalidDataException("Duplicate connection ID in this workspace.");
                store._files[file] = text;
            }
        }
        return store;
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
        var file = Path.Combine(workspace.Folder, $"connection-{definition.Id}.yaml");
        BoardFolders.CheckTarget(workspace.Folder, file);
        if (File.Exists(file) || Directory.Exists(file)) throw new InvalidOperationException("The destination already exists. Choose another ID.");
        var stage = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(stage, yaml);
            File.Move(stage, file);
        }
        finally { File.Delete(stage); }
    }

    internal void Disconnect(SavedConnection item) => Replace(item, null);

    private void Replace(SavedConnection item, string? yaml)
    {
        var path = item.Path;
        BoardFolders.CheckTarget(workspace.Folder, path);
        var before = _files[path];
        if (BoardDefinition.ReadText(path) != before) throw new InvalidOperationException("File changed. Reload before continuing.");
        // Preserve other documents, separators and comments in a shared file.
        var (start, doc) = WorkspaceResources.Documents(before).Where(d => WorkspaceResources.IsConnection(d.Text))
            .Single(d => ConnectionDefinition.Parse(d.Text).Id == item.Definition.Id);
        var replacement = yaml?.ReplaceLineEndings(before.Contains("\r\n") ? "\r\n" : "\n") ?? "";
        if (start > 0 && before[start - 1] != '\n') replacement = (before.Contains("\r\n") ? "\r\n" : "\n") + replacement;
        var text = before[..start] + replacement + before[(start + doc.Length)..];
        if (text.Length == 0 && Path.GetFileName(path) == $"connection-{item.Definition.Id}.yaml") File.Delete(path);
        else AtomicFile.Write(path, text);
    }
}

// These optional filters describe an on-demand preview. They never enable execution.
internal sealed record ConnectionRule(string Connection, string? Status = null, string? Label = null, string? Repository = null)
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
        foreach (var filter in new[] { Status, Label })
            if (filter != null && !Regex.IsMatch(filter, @"\A[\p{L}\p{N} _./-]{1,80}\z"))
                throw new InvalidDataException("Use letters, numbers, spaces, dots, slashes, dashes or underscores in filters.");
    }
}
