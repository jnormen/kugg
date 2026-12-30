using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Cronos;
using Kugg.Dashboard.Features.Improvements;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Features.Runners;
using Kugg.Features.Skills;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Kugg.Dashboard.Features.Agents;

internal sealed record AgentSchedule(string Cron, string TimeZone, bool Enabled = false)
{
    public AgentSchedule() : this("", "") { }
    public DateTimeOffset Next(DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(Cron) || Cron.Length > 120 || Cron.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length != 5 ||
            string.IsNullOrWhiteSpace(TimeZone))
            throw new InvalidDataException("Enter a five-field cron expression and time zone.");
        try
        {
            var zone = TimeZoneInfo.FindSystemTimeZoneById(TimeZone);
            return CronExpression.Parse(Cron).GetNextOccurrence(now, zone)?.ToUniversalTime()
                ?? throw new InvalidDataException("This schedule has no future runs.");
        }
        catch (Exception ex) when (ex is CronFormatException or TimeZoneNotFoundException or InvalidTimeZoneException or ArgumentException)
        { throw new InvalidDataException("Invalid cron expression or time zone. " + ex.Message); }
    }
}

internal sealed record AgentSpec(string Name, string Execution, string Cli, string Model,
    string Task = "prompt", AgentSchedule? Schedule = null, string? Repository = null, string? Skill = null,
    string? Source = null, string? Instructions = null, string? Input = null, string? Runner = null)
{
    public AgentSpec() : this("", "", "", "") { }

    internal RunnerOptimization? Optimization()
    {
        if (Task != "skillopt") return null;
        if (Execution == "remote" || Instructions != null || !RunnerOptimization.SupportsSource(Source))
            throw new InvalidDataException("SkillOpt needs a transcript source, repository and skill. Use personal, team or local execution.");
        if (string.IsNullOrWhiteSpace(Repository) || Skill == null || !SkillCatalog.IsSkillId(Skill))
            throw new InvalidDataException("SkillOpt needs a repository and skill.");
        return new(Repository, Source, Skill);
    }
}

internal sealed record AgentDefinition(string Kind, string Id, AgentSpec Spec)
{
    public AgentDefinition() : this("", "", null!) { }

    internal static void CheckId(string id)
    {
        if (id == null || !Regex.IsMatch(id, @"\A[a-z][a-z0-9_-]{0,62}\z") ||
            Regex.IsMatch(id, @"^(con|prn|aux|nul|com\d|lpt\d)$"))
            throw new InvalidDataException("Use a lowercase agent ID starting with a letter, up to 63 letters, digits, - or _.");
    }

    internal void Validate()
    {
        CheckId(Id);
        if (Kind != "Agent" || Spec == null) throw new InvalidDataException("Expected kind Agent with a spec.");
        if (string.IsNullOrWhiteSpace(Spec.Name) || Spec.Name.Length > 100 || Spec.Name.Any(char.IsControl))
            throw new InvalidDataException("Enter a short agent name.");
        // "remote" is the original team-only format. Keep existing documents usable.
        if (Spec.Execution is not ("local" or "personal" or "team" or "remote") ||
            !AgentCli.IsToolId(Spec.Cli) || Spec.Execution == "local" && !AgentCli.Supported.Contains(Spec.Cli))
            throw new InvalidDataException("Select personal, team or local execution and a supported CLI.");
        if (Spec.Runner is { } runner && (Spec.Execution != "personal" || !ValidRunnerId(runner)))
            throw new InvalidDataException("Choose a personal runner from the list.");
        if (!BoardDefinition.ModelId(Spec.Model) || Spec.Model.Length > 128)
            throw new InvalidDataException("Enter a valid model ID or automatic.");
        if (Spec.Input != null && Spec.Task != ImprovementEvidence.Task && (Spec.Task != "prompt" || Spec.Input != "card-metrics"))
            throw new InvalidDataException("Only prompt agents can use card-metrics input.");
        if (Spec.Task == "prompt")
        {
            if (Spec is not { Instructions: "./AGENT.md", Skill: null, Source: null, Repository: null })
                throw new InvalidDataException("Prompt agents use instructions from ./AGENT.md.");
        }
        else if (Spec.Task == ImprovementEvidence.Task)
        {
            if (Spec is not { Skill: null, Repository: null, Instructions: null, Source: null } || Spec.Execution == "remote" || ImprovementEvidence.Days(Spec.Input) == null)
                throw new InvalidDataException("This agent looks for improvements in the whole workspace. Choose a period of 7, 14 or 30 days, or leave it out.");
        }
        else if (Spec.Task == "optimize")
        {
            if (Spec.Skill == null || !SkillCatalog.IsSkillId(Spec.Skill) || Spec.Repository != null ||
                Spec.Instructions != null || Spec.Source != null || Spec.Execution == "remote")
                throw new InvalidDataException("Choose a skill for Kugg optimization. Session settings belong to SkillOpt.");
        }
        else if (Spec.Optimization() == null) throw new InvalidDataException("Unknown agent task.");
        Spec.Schedule?.Next(DateTimeOffset.UtcNow);
    }

    private static bool ValidRunnerId(string id) => id.Length == 64 && id.All(char.IsAsciiHexDigit);

    internal string Yaml() => new SerializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build().Serialize(this);

    internal static AgentDefinition Parse(string yaml)
    {
        if (string.IsNullOrWhiteSpace(yaml) || yaml.Length > 16384) throw new InvalidDataException("Invalid agent YAML size.");
        var doc = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance)
            .WithDuplicateKeyChecking().WithEnforceNullability().Build().Deserialize<AgentDefinition>(yaml)
            ?? throw new InvalidDataException("Missing Agent document.");
        doc.Validate();
        return doc;
    }
}

internal sealed record AgentDocument(AgentDefinition Definition, string Yaml, string Markdown)
{
    public string Revision => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Yaml + "\0" + Markdown)));

    public static AgentDocument Read(string yaml, string markdown)
    {
        var doc = AgentDefinition.Parse(yaml);
        if (doc.Spec.Task == "prompt" && (string.IsNullOrWhiteSpace(markdown) || markdown.Length > 65536))
            throw new InvalidDataException("AGENT.md must contain between 1 and 65536 characters.");
        return new(doc, yaml, doc.Spec.Task == "prompt" ? markdown : "");
    }
}
