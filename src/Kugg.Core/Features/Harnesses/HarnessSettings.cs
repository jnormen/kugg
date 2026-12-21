using System.Text.Json;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Harnesses;

/// <summary>The agent CLIs the owner works with and the models they added to each, for every workspace
/// on this server. Without a saved choice every CLI Kugg can drive counts as added.</summary>
public sealed class HarnessSettings
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record Document(List<string>? Added, Dictionary<string, List<string>>? Models);

    private readonly List<string> added;
    private readonly Dictionary<string, List<string>> models;

    private HarnessSettings(IEnumerable<string> added, Dictionary<string, List<string>> models)
    {
        this.added = [.. AgentCli.Supported.Where(added.Contains)];
        this.models = models;
    }

    public static string DefaultFile => Path.Combine(KuggHome.Directory, "harnesses.json");

    public IReadOnlyList<string> Added => added;

    public static HarnessSettings Load(string file)
    {
        if (!File.Exists(file)) return new(AgentCli.Supported, []);
        try
        {
            var document = JsonSerializer.Deserialize<Document>(File.ReadAllText(file), Options)
                ?? throw new InvalidDataException("Harness settings are empty.");
            var models = (document.Models ?? []).Where(m => AgentCli.Supported.Contains(m.Key))
                .ToDictionary(m => m.Key, m => m.Value.Where(BoardDefinition.ModelId).Distinct().ToList());
            return new(document.Added ?? [], models);
        }
        catch (JsonException e) { throw new InvalidDataException("Harness settings are not valid JSON.", e); }
    }

    public void Save(string file) =>
        AtomicFile.Write(file, JsonSerializer.Serialize(new Document(added, models), Options));

    public HarnessSettings Add(string harness) => new([.. added, Known(harness)], models);

    public HarnessSettings Remove(string harness) => new(added.Where(id => id != Known(harness)), models);

    /// <summary>Automatic first, then the models the adapter knows, then the ones the owner added.</summary>
    public IReadOnlyList<string> ModelsOf(string harness) =>
        [BoardDefinition.AutomaticModel, .. AgentCli.KnownModels(Known(harness)), .. OwnModels(harness)];

    public IReadOnlyList<string> OwnModels(string harness) => models.GetValueOrDefault(Known(harness)) ?? [];

    public HarnessSettings AddModel(string harness, string model)
    {
        if (!BoardDefinition.ModelId(model)) throw new InvalidDataException("Use a model name without spaces, for example gpt-5.5.");
        var own = OwnModels(harness);
        if (own.Contains(model)) return this;
        if (ModelsOf(harness).Contains(model, StringComparer.OrdinalIgnoreCase) || BoardDefinition.IsAutomaticModel(model))
            throw new InvalidDataException($"{AgentCli.Label(harness)} already offers {model}.");
        return With(harness, [.. own, model]);
    }

    public HarnessSettings RemoveModel(string harness, string model) => With(harness, [.. OwnModels(harness).Where(m => m != model)]);

    private HarnessSettings With(string harness, List<string> own) =>
        new(added, new Dictionary<string, List<string>>(models) { [harness] = own });

    private static string Known(string harness) => AgentCli.Supported.Contains(harness)
        ? harness
        : throw new InvalidDataException("Kugg cannot run that harness.");
}
