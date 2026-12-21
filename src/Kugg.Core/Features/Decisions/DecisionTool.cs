namespace Kugg.Features.Decisions;

internal sealed record DecisionOption(string Id, string Description);
internal sealed record DecisionRequest(string Question, string Input, IReadOnlyList<DecisionOption> Choices, string? Choice);
internal sealed record DecisionResult(string? Choice, IReadOnlyDictionary<string, double>? Probabilities = null)
{
    public bool NeedsClarification => Choice == null;
}

/// <summary>Validate both sides of a closed choice. Providers receive the original input and
/// the same options as the agent. Only a provider that measures probabilities may supply them.</summary>
internal sealed class DecisionTool(Func<DecisionRequest, CancellationToken, Task<DecisionResult>> provider)
{
    public const string Name = "kugg_decide";
    public static DecisionTool InRun { get; } = new((request, _) => Task.FromResult(new DecisionResult(request.Choice)));

    public async Task<DecisionResult> DecideAsync(DecisionRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Question) || string.IsNullOrWhiteSpace(request.Input)
            || request.Choices is not { Count: > 0 })
            throw new InvalidDataException("Supply a question, the original input and at least one choice.");

        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var option in request.Choices)
            if (option == null || string.IsNullOrWhiteSpace(option.Id) || option.Id.Trim() != option.Id
                || string.IsNullOrWhiteSpace(option.Description) || !ids.Add(option.Id))
                throw new InvalidDataException("Each choice needs a unique ID and a description.");

        Validate(request.Choice);
        var result = await provider(request, token);
        Validate(result.Choice);
        if (result.Probabilities is { } scores && (!ids.SetEquals(scores.Keys)
            || scores.Values.Any(p => !double.IsFinite(p) || p is < 0 or > 1)
            || Math.Abs(scores.Values.Sum() - 1) > 1e-6))
            throw new InvalidDataException("Expected a probability distribution over the offered choices.");
        return result;

        void Validate(string? choice)
        {
            if (choice != null && !ids.Contains(choice))
                throw new InvalidDataException("Choose one of the offered IDs or leave the choice unanswered.");
        }
    }
}
