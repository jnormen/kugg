using System.Text.RegularExpressions;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Features.Agents;

internal sealed record AutomaticModel(string Id, string Reason, bool InheritEffort = false)
{
    internal static bool Broad(int repositories, int inputs, string? access) =>
        repositories > 1 && (inputs > 1 || access == "write");

    internal static AutomaticModel Select(string tool, IReadOnlyList<string> offered, string? effort, bool broad)
    {
        if (tool == "copilot" && string.IsNullOrWhiteSpace(effort))
            return new(BoardDefinition.AutomaticModel, "native Auto");

        var strong = broad || effort is "high" or "max";
        var reason = effort is "high" or "max" ? "requested " + effort :
            broad ? "multiple repositories with writes or multiple inputs" : "standard workload";
        const string astra = @"^gpt-(\d+)(?:\.(\d+))?-astra$";
        const string sol = @"^gpt-(\d+)(?:\.(\d+))?-sol$";
        const string opus = @"^claude-opus-(\d+)(?:[-.](\d+))?$";
        const string sonnet = @"^claude-sonnet-(\d+)(?:[-.](\d+))?$";
        var id = tool switch
        {
            "codex" => Latest(offered, strong ? astra : sol),
            "claude" => Latest(offered, strong ? opus : sonnet),
            "copilot" => Latest(offered, strong ? astra : sol) ?? Latest(offered, strong ? opus : sonnet)
                ?? offered.FirstOrDefault(),
            _ => null
        };
        if (id != null) return new(id, reason);
        if (tool == "copilot" && effort == "high")
            return new(BoardDefinition.AutomaticModel,
                "Copilot could not confirm any available model with High reasoning. Using native Auto with inherited reasoning. High was not sent.",
                InheritEffort: true);
        if (tool == "copilot")
            throw new InvalidOperationException($"Copilot Auto cannot accept explicit reasoning. No available model confirmed {effort}.");
        return new(BoardDefinition.AutomaticModel, "no matching family in the catalog, using CLI default");
    }

    private static string? Latest(IReadOnlyList<string> offered, string pattern) => offered
        .Select(id => Regex.Match(id, pattern, RegexOptions.CultureInvariant))
        .Where(m => m.Success)
        .OrderByDescending(m => Version.TryParse(m.Groups[1].Value + "." +
            (m.Groups[2].Success ? m.Groups[2].Value : "0"), out var version) ? version : null)
        .Select(m => m.Value).FirstOrDefault();
}
