using System.Text.Json;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.CardExecution;

/// <summary>The models a CLI said it does not have, for a day, in the user's factory folder. A CLI
/// such as Copilot cannot list its models: the only way to learn that one is missing is to start
/// it, which costs seconds. Every agent of every card runs on such a list, so the answer is kept
/// across steps, cards and processes, and each CLI turns a model down once a day at most.</summary>
/// <param name="store">The file it is kept in; <see cref="Default"/> keeps it with Kugg's other state.</param>
internal sealed class MissingModels(string store)
{
    private static readonly TimeSpan Forget = TimeSpan.FromDays(1);

    /// <summary>One lock for every store: writers in this process take turns.</summary>
    private static readonly Lock Gate = new();

    /// <summary>The store every runner uses unless it is given another.</summary>
    public static MissingModels Default { get; } = new(Path.Combine(KuggHome.Directory, "missing-models.json"));

    internal string Store => store;

    public void Remember(string tool, string? model, DateTimeOffset? now = null)
    {
        if (model is not { Length: > 0 }) return;
        var at = now ?? DateTimeOffset.UtcNow;
        lock (Gate)
        {
            var missing = Read().Where(entry => at - entry.Value < Forget).ToDictionary();
            missing[Key(tool, model)] = at;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(store)!);
                File.WriteAllText(store, JsonSerializer.Serialize(missing));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not remembered: the next run tries the model again and finds out the same way.
            }
        }
    }

    /// <summary>The index of the first model in <paramref name="models"/> not known to be missing.
    /// The last one is always tried, so a list never runs out on what it remembers.</summary>
    public int FirstToTry(string tool, IReadOnlyList<string?> models, DateTimeOffset? now = null)
    {
        if (models.Count < 2) return 0;
        var at = now ?? DateTimeOffset.UtcNow;
        var missing = Read();
        for (var i = 0; i < models.Count - 1; i++)
            if (models[i] is not { Length: > 0 } model || !missing.TryGetValue(Key(tool, model), out var seen) || at - seen >= Forget)
                return i;
        return models.Count - 1;
    }

    private static string Key(string tool, string model) => $"{tool}|{model}";

    private Dictionary<string, DateTimeOffset> Read()
    {
        try
        {
            return File.Exists(store) ? JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(store)) ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
