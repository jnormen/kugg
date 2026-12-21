using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Kugg.Infrastructure.Observability;

namespace Kugg.Dashboard.Infrastructure.Mcp;

/// <summary>Enrich the SDK's server span. A tool can fail while HTTP and JSON-RPC both succeed.</summary>
internal static partial class McpTelemetry
{
    internal static McpRequestHandler<CallToolRequestParams, CallToolResult> Observe(
        McpRequestHandler<CallToolRequestParams, CallToolResult> next) => async (context, token) =>
    {
        var start = Stopwatch.GetTimestamp();
        var tool = (context.MatchedPrimitive as McpServerTool)?.ProtocolTool.Name ?? "unknown";
        var span = Activity.Current?.Source.Name == KuggTelemetry.McpSource ? Activity.Current : null;
        span?.SetCustomProperty("kugg.mcp.tool", tool);
        var result = "error";
        try
        {
            var response = await next(context, token);
            if (response.IsError != true) result = "completed";
            return response;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            result = "cancelled";
            throw;
        }
        finally
        {
            span?.SetTag("kugg.result", result);
            TagList tags = new() { { "gen_ai.tool.name", tool }, { "kugg.result", result } };
            KuggTelemetry.McpCalls.Add(1, tags);
            KuggTelemetry.McpDuration.Record(Stopwatch.GetElapsedTime(start).TotalSeconds, tags);
            if (result == "error")
            {
                span?.SetStatus(ActivityStatusCode.Error);
                span?.SetTag("error.type", "tool_error");
                context.Services?.GetService<ILoggerFactory>()?.CreateLogger("Kugg.Mcp").ToolFailed(tool);
            }
        }
    };

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "MCP tool {Tool} failed")]
    internal static partial void ToolFailed(this ILogger logger, string tool);
}
