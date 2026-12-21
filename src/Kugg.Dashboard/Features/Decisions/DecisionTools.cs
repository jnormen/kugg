using System.ComponentModel;
using Kugg.Dashboard.Infrastructure.Mcp;
using Kugg.Features.Decisions;
using ModelContextProtocol.Server;

namespace Kugg.Dashboard.Features.Decisions;

[McpServerToolType]
internal sealed class DecisionTools(DecisionTool decisions)
{
    [McpServerTool(Name = DecisionTool.Name, ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Validate your selection against the supplied choices. Omit choice to request clarification. No model call or job change.")]
    public Task<DecisionResult> DecideAsync(
        [Description("The closed question to answer.")] string question,
        [Description("Original text to assess, verbatim.")] string input,
        [Description("Allowed options, each with a unique id and a description.")] DecisionOption[] choices,
        CancellationToken cancellationToken,
        [Description("Your selected ID, or null if the evidence is insufficient.")] string? choice = null) =>
        McpErrors.ExplainedAsync(() => decisions.DecideAsync(new(question, input, choices, choice), cancellationToken));
}
