using System.Text.Json.Serialization;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Cli.Infrastructure.Client;

public sealed record BoardSnapshot(
    string Id,
    string RepositoryId,
    string Name,
    string WorkspaceId,
    string TeamId,
    string TeamName,
    string WorkspaceName,
    string? Color,
    string? Purpose,
    string? ConfigurationError,
    List<CardSnapshot>? Jobs)
{
    public IReadOnlyList<CardSnapshot> SafeJobs => Jobs ?? [];
    public List<BoardColumn>? Columns { get; init; }
    public List<RepositorySnapshot> Repositories { get; init; } = [];

    // Older servers omit columns. In that case the server validates the entry when the request arrives.
    [JsonIgnore]
    public bool AcceptsMcp => Columns == null || Columns.Any(c => c.Triggers.Any(t => t.Source == ColumnTrigger.Mcp));
}
