using System.Text.Json;

namespace Kugg.Features.Boards.Definitions;

/// <summary>Stable defaults for boards and saved versions predating explicit settings.
/// Independent of the installed templates, which users can replace.</summary>
internal sealed record BoardCompatibility(string[] SuccessfulStates, string SyncCheckoutOn,
    Dictionary<string, string[]> CardTypeAliases)
{
    internal static BoardCompatibility Defaults { get; } = Load();

    private static BoardCompatibility Load()
    {
        using var source = typeof(BoardCompatibility).Assembly.GetManifestResourceStream("BoardCompatibility.json")
            ?? throw new InvalidDataException("Missing board compatibility defaults.");
        return JsonSerializer.Deserialize<BoardCompatibility>(source, BoardJson.Options)
            ?? throw new InvalidDataException("Empty board compatibility defaults.");
    }
}
