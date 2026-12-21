using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using Kugg.Domain.Cards;

namespace Kugg.Features.Memory;

/// <summary>
/// One decision the owner wants every future card on a board to follow: a file in the workspace's
/// <c>memory/</c> folder. Its optional header says where the decision came from (the card, the step
/// that asked, the day), so the dashboard can show that. Only the text below the header reaches agents.
/// </summary>
internal sealed record MemoryNote(string Id, string? Card, string? Step, string? Date, string? Asked, string Title, string Body)
{
    private sealed class Header
    {
        public string? Card { get; set; }
        public string? Step { get; set; }
        public string? Date { get; set; }
        public string? Asked { get; set; }
    }

    private static readonly IDeserializer Yaml = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties().Build();

    /// <summary>The note as far as it can be read: one with a broken header is all text, so a slip in
    /// a hand-edited file never stops the agents of a whole board.</summary>
    public static MemoryNote Read(string id, string text)
    {
        try { return Parse(id, text); }
        catch (InvalidDataException) { return new(id, null, null, null, null, id, text.Trim()); }
    }

    public static MemoryNote Parse(string id, string text)
    {
        var (yaml, body) = FrontMatter.Split(text);
        var header = new Header();
        if (yaml != null)
        {
            try { header = Yaml.Deserialize<Header>(yaml) ?? header; }
            catch (YamlException e)
            {
                throw new InvalidDataException($"Invalid memory header, line {e.Start.Line + 1}: {e.InnerException?.Message ?? e.Message}", e);
            }
        }
        var heading = body.ReplaceLineEndings("\n").Split('\n').Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0) ?? id;
        return new(id, header.Card, header.Step, header.Date, header.Asked, heading.TrimStart('#', ' '), body.Trim());
    }

    /// <summary>The file for an answer the owner chose to keep. What was asked goes in the header,
    /// for the dashboard: an agent wrote it, so it must not reach other agents as the owner's word.</summary>
    public static string Compose(string card, string? step, DateTime day, string title, string? question, string answer)
    {
        const int MaxQuestion = 600;
        var asked = string.Join(' ', (question ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (asked.Length > MaxQuestion) asked = asked[..MaxQuestion] + "…";
        static string Quoted(string value) => System.Text.Json.JsonSerializer.Serialize(value);
        var origin = $"---\ncard: {Quoted(card)}\n" + (step == null ? "" : $"step: {Quoted(step)}\n") + $"date: {Quoted(day.ToString("yyyy-MM-dd"))}\n"
            + (asked.Length == 0 ? "" : $"asked: {Quoted(asked)}\n") + "---\n";
        return $"{origin}## {title}\n\n{answer.Trim()}\n";
    }
}

/// <summary>The optional YAML header between <c>---</c> lines at the top of a workspace Markdown file.</summary>
internal static class FrontMatter
{
    public static (string? Yaml, string Body) Split(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (lines[0].TrimEnd() != "---") return (null, text);
        var end = Array.FindIndex(lines, 1, line => line.TrimEnd() == "---");
        if (end < 0) throw new InvalidDataException("The header has no closing --- line.");
        return (string.Join('\n', lines[1..end]), string.Join('\n', lines[(end + 1)..]).TrimStart('\n'));
    }
}
