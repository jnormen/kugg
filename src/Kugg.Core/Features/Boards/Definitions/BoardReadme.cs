using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Kugg.Features.Actions;

namespace Kugg.Features.Boards.Definitions;

/// <summary>A board's README: how to explore it, its flow as a Mermaid chart, and each column with
/// its steps, agents and routes.</summary>
internal sealed partial class BoardReadme
{
    private readonly BoardDefinition _definition;
    private readonly BoardLayout _board;

    /// <summary>A Mermaid node ID per step, state and board a route leaves for: labels come from
    /// editable YAML and never become identifiers.</summary>
    private readonly Dictionary<string, string> _nodes;

    private readonly StringBuilder _doc = new();

    private BoardReadme(BoardDefinition definition)
    {
        _definition = definition;
        _board = definition.Board;
        _nodes = _board.Columns.SelectMany(c => c.Steps.Concat(c.States))
            .Concat(definition.Steps.Values.SelectMany(s => s.Routes).Select(r => r.To)
                .Where(to => RouteDefinition.Handoff(to) != null)).Distinct()
            .Select((id, index) => (id, node: $"n{index}")).ToDictionary(n => n.id, n => n.node);
    }

    public static string Render(BoardDefinition definition, string guideUrl)
    {
        var readme = new BoardReadme(definition);
        readme.Introduction(guideUrl);
        readme.FlowChart();
        foreach (var column in definition.Board.Columns) readme.Column(column);
        return readme._doc.ToString();
    }

    private void Introduction(string guideUrl)
    {
        _doc.AppendLine($"# {Text(_board.Name)}").AppendLine()
            .AppendLine($"[Explore the interactive flow map]({guideUrl}) with `kugg start` running.")
            .AppendLine().AppendLine("Choose **Test this board** to move a demo card through the configured outcomes and approvals. Select a step and switch **Configuration** to a job to inspect its saved instructions, referenced skills and recorded runs.")
            .AppendLine();
        foreach (var column in _board.Columns)
        {
            var sources = column.Triggers.Select(t => t.Source).Where(source => source != ColumnTrigger.Mcp);
            if (string.Join(", ", sources) is { Length: > 0 } names)
                _doc.AppendLine($"New cards from {Text(names)} enter **{Text(column.Name)}**.").AppendLine();
        }
        _doc.AppendLine($"MCP jobs start at **{Text(Name(_definition.McpEntryStep()))}** unless you specify another step.").AppendLine();
        _doc.AppendLine("For a handoff, select this board and the step that should receive the card.").AppendLine();
        if (_board.Instructions != null) _doc.AppendLine($"Every agent first reads what the board is for, in `{Text(_board.Instructions)}`.").AppendLine();
    }

    private void FlowChart()
    {
        _doc.AppendLine("```mermaid").AppendLine("flowchart LR");
        for (var index = 0; index < _board.Columns.Count; index++)
        {
            var column = _board.Columns[index];
            _doc.AppendLine($"  subgraph col{index}[\"{Label(column.Name)}\"]");
            foreach (var id in column.Steps.Concat(column.States))
                _doc.AppendLine($"    {_nodes[id]}[\"{Label(Name(id))}\"]");
            _doc.AppendLine("  end");
        }
        foreach (var (id, node) in _nodes.Where(n => RouteDefinition.Handoff(n.Key) != null))
            _doc.AppendLine($"  {node}[\"{Label(Name(id))}\"]");
        foreach (var step in _definition.Steps.Values)
            foreach (var route in step.Routes)
            {
                _doc.AppendLine($"  {_nodes[step.Id]} -->|{route.Outcome}| {_nodes[route.To]}");
                if (route.Approval?.OnRework is { } rework)
                    _doc.AppendLine($"  {_nodes[step.Id]} -.->|Rework| {_nodes[rework]}");
            }
        _doc.AppendLine("```");
    }

    private void Column(BoardColumn column)
    {
        _doc.AppendLine().AppendLine($"## {Text(column.Name)}").AppendLine();
        if (column.File is { } source) _doc.AppendLine($"Column YAML: {Text(source)}").AppendLine();
        if (column.Description != null) _doc.AppendLine(Text(column.Description)).AppendLine();
        if (column.Instructions is { } file) _doc.AppendLine($"Column instructions: {Text(file)}").AppendLine();
        foreach (var id in column.Steps) Step(_definition.Steps[id]);
        if (column.States.Count > 0) _doc.AppendLine("States: " + string.Join(", ", column.States.Select(Text)));
    }

    private void Step(StepDefinition step)
    {
        _doc.AppendLine($"### {Text(step.Name)}").AppendLine();
        if (step.Disabled) _doc.AppendLine($"Switched off: nothing runs here, and a card follows {Text(step.SkipOutcome)}.").AppendLine();
        if (!step.Disabled) _doc.AppendLine($"Repository · {step.Repository}").AppendLine();
        if (step.Instructions is { } shared) _doc.AppendLine($"Shared instructions: {Text(shared)}").AppendLine();
        if (step.Publication != null) _doc.AppendLine($"Branch publication · {step.Publication}").AppendLine();
        if (step.Inputs.Count > 0) _doc.AppendLine($"Inputs · {Text(string.Join(", ", step.Inputs))}").AppendLine();
        if (step.Agents.Count > 0) _doc.AppendLine(step.Agents[0].Action == null ? $"Agents ({step.Execution})" : "Runner action").AppendLine();
        foreach (var agent in step.Agents) _doc.AppendLine(AgentLine(step, agent));
        _doc.AppendLine().AppendLine("Routes").AppendLine();
        foreach (var route in step.Routes) _doc.AppendLine(RouteLine(route));
        _doc.AppendLine();
    }

    /// <summary>One agent: its ID, primary skill/instructions, models and supporting skills.</summary>
    private static string AgentLine(StepDefinition step, StepMember agent)
    {
        var output = agent.Output == null ? "" : $" · result {Text(agent.Output)} ({agent.Format ?? "text"})";
        if (agent.Action is { } action) return $"- {Text(agent.Id)} · {Text(action)}{output}";
        var who = string.Join(" · ", new[]
        {
            agent.Skill is { } skill ? $"skill {skill}{(agent.Access is { } access ? $" ({access})" : "")}" : null,
            agent.Instructions.Length > 0 ? agent.Instructions : null,
        }.OfType<string>().Select(Text));
        var models = agent.Models.Count > 0 ? agent.Models : step.Models;
        var model = $" · model: {(models.Count > 0 ? Text(string.Join(" → ", models)) : "inherited from the job")}";
        var skills = agent.SupportingSkills().ToList();
        return $"- {Text(agent.Id)}{(who.Length > 0 ? $" · {who}" : "")}{model}{output}" + (skills.Count > 0 ? $" · skills: {Text(string.Join(", ", skills))}" : "");
    }

    /// <summary>One route: its outcome and destination, its condition and its approval.</summary>
    private string RouteLine(RouteDefinition route)
    {
        var line = new StringBuilder($"- {Text(route.Outcome)} → {Text(Name(route.To))}");
        if (route.When != null) line.Append($" · {Text(route.When)}");
        if (route.Approval is { } approval)
        {
            line.Append($" · approval: {Text(approval.Mode)}");
            if (approval.Question != null) line.Append($" · {Text(approval.Question)}");
            if (approval.OnRework != null) line.Append($" · rework → {Text(Name(approval.OnRework))}");
        }
        return line.ToString();
    }

    private string Name(string id) => _definition.Steps.TryGetValue(id, out var step) ? step.Name : id;

    /// <summary>A Mermaid label: every character but letters, digits, space and '-' as an entity.</summary>
    private static string Label(string value) => LabelEscape().Replace(value, m => $"#{(int)m.Value[0]};");

    /// <summary>Markdown text: HTML-encoded, on one line, with Markdown's own characters escaped.</summary>
    private static string Text(string value) => MarkdownEscape().Replace(WebUtility.HtmlEncode(value).ReplaceLineEndings(" "), @"\$1");

    [GeneratedRegex(@"[^\p{L}\p{N} -]")]
    private static partial Regex LabelEscape();

    [GeneratedRegex(@"([\\`*_\[\]|])")]
    private static partial Regex MarkdownEscape();
}
