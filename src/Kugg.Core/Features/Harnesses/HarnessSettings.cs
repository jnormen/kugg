using System.Text.Json;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Harnesses;

/// <summary>The agent CLIs the owner works with, for every workspace on this server.
/// Without a saved choice every CLI Kugg can drive counts as added.</summary>
public sealed class HarnessSettings
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record Document(List<string>? Added);

    private readonly List<string> added;

    private HarnessSettings(IEnumerable<string> added) => this.added = [.. AgentCli.Supported.Where(added.Contains)];

    public static string DefaultFile => Path.Combine(KuggHome.Directory, "harnesses.json");

    public IReadOnlyList<string> Added => added;

    public static HarnessSettings Load(string file)
    {
        if (!File.Exists(file)) return new(AgentCli.Supported);
        try
        {
            var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(file), Options)
                ?? throw new InvalidDataException("Harness settings are empty.");
            return new(document.Added ?? []);
        }
        catch (JsonException e) { throw new InvalidDataException("Harness settings are not valid JSON.", e); }
    }

    public void Save(string file) =>
        AtomicFile.Write(file, JsonSerializer.Serialize(new Document(added), Options));

    public HarnessSettings Add(string harness) => new([.. added, Known(harness)]);

    public HarnessSettings Remove(string harness) => new(added.Where(id => id != Known(harness)));

    /// <summary>Automatic first, then the models the adapter knows.</summary>
    public static IReadOnlyList<string> ModelsOf(string harness) =>
        [BoardDefinition.AutomaticModel, .. AgentCli.KnownModels(Known(harness))];

    private static string Known(string harness) => AgentCli.Supported.Contains(harness)
        ? harness
        : throw new InvalidDataException("Kugg cannot run that harness.");
}
