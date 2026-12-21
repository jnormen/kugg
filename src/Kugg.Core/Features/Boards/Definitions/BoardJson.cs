using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kugg.Features.Boards.Definitions;

/// <summary>How Kugg writes and reads its JSON: board.json, the board editor's drafts and the
/// dashboard's API alike.</summary>
public static class BoardJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = null,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
}
