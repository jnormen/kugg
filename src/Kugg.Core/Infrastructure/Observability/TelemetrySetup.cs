using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Kugg.Features.Runners;

namespace Kugg.Infrastructure.Observability;

/// <summary>One resource and one export policy for the server and every runner host.</summary>
internal static class TelemetrySetup
{
    private static readonly string Instance = Guid.NewGuid().ToString("N");

    internal static bool Enabled(Func<string, string?> read) =>
        !string.Equals(read("OTEL_SDK_DISABLED"), "true", StringComparison.OrdinalIgnoreCase)
        && Uri.TryCreate(read("OTEL_EXPORTER_OTLP_ENDPOINT"), UriKind.Absolute, out var endpoint)
        && endpoint.Scheme is "http" or "https" && endpoint.UserInfo.Length == 0;

    internal static void Describe(ResourceBuilder builder, string service, string role, Func<string, string?> read)
    {
        var attributes = new Dictionary<string, object> { ["kugg.role"] = role };
        void Set(string key, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value)) attributes[key] = value;
        }
        Set("deployment.environment.name", read("OTEL_DEPLOYMENT_ENVIRONMENT") ?? read("DOTNET_ENVIRONMENT") ?? read("ASPNETCORE_ENVIRONMENT"));
        Set("k8s.cluster.name", read("K8S_CLUSTER_NAME"));
        Set("k8s.namespace.name", read("K8S_NAMESPACE_NAME"));
        Set("k8s.pod.name", read("K8S_POD_NAME"));
        Set("k8s.pod.uid", read("K8S_POD_UID"));
        Set("k8s.node.name", read("K8S_NODE_NAME"));
        Set("k8s.deployment.name", read("K8S_DEPLOYMENT_NAME"));
        Set("k8s.container.name", read("K8S_CONTAINER_NAME"));
        // Explicit OTEL_RESOURCE_ATTRIBUTES and Aspire's service identity have the last word.
        builder.AddService(read("OTEL_SERVICE_NAME") ?? service,
                serviceVersion: Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3), serviceInstanceId: Instance)
            .AddAttributes(attributes).AddEnvironmentVariableDetector();
    }

    internal static MeterProviderBuilder Metrics(MeterProviderBuilder metrics) =>
        metrics.SetExemplarFilter(ExemplarFilterType.TraceBased).AddMeter(KuggTelemetry.Name);

    internal static TracerProviderBuilder Tracing(TracerProviderBuilder tracing) =>
        tracing.AddSource(KuggTelemetry.Name).AddProcessor(new ExportTraceProcessor());

    internal static void Logging(ILoggingBuilder logging, Action<OpenTelemetryLoggerOptions>? configure = null)
    {
        // Other providers still handle diagnostics locally. Never ship framework bodies or scopes.
        logging.AddFilter<OpenTelemetryLoggerProvider>((category, _) =>
            category is RunnerOutputProvider.Category or "Kugg.Dashboard" or "Kugg.Mcp");
        logging.AddOpenTelemetry(options =>
        {
            options.IncludeScopes = false;
            options.IncludeFormattedMessage = false;
            options.AddProcessor(new ExportLogProcessor());
            configure?.Invoke(options);
        });
    }
}

/// <summary>Only project typed event names and approved fields to OTLP. A command failure can
/// contain the complete command, output, credentials and paths in several representations.</summary>
internal sealed class ExportLogProcessor : BaseProcessor<LogRecord>
{
    public override void OnEnd(LogRecord record)
    {
        var fields = new List<KeyValuePair<string, object?>>();
        foreach (var pair in record.Attributes ?? [])
        {
            if (pair is { Key: "Card", Value: string id }) fields.Add(new("kugg.card", KuggTelemetry.CardKey(id)));
            if (pair is { Key: "Step", Value: string step }) fields.Add(new("kugg.step", KuggTelemetry.Label(step)));
            if (pair is { Key: "Attempt" or "Attempts", Value: int attempt }) fields.Add(new("kugg.attempt", attempt));
            if (pair is { Key: "Tool", Value: string tool }) fields.Add(new("gen_ai.tool.name", KuggTelemetry.Label(tool)));
        }
        if (record.Exception is { } error) fields.Add(new("error.type", error.GetType().FullName));
        record.Exception = null;
        record.Body = record.EventId.Name ?? "Kugg event";
        record.FormattedMessage = null;
        record.Attributes = fields;
    }
}

internal sealed class ExportTraceProcessor : BaseProcessor<Activity>
{
    public override void OnEnd(Activity span)
    {
        if (span.Status == ActivityStatusCode.Error) span.SetStatus(ActivityStatusCode.Error);
        if (span.Source.Name == KuggTelemetry.Name) return;
        if (span.Source.Name == KuggTelemetry.McpSource)
        {
            // The SDK includes client-supplied names even for unsupported requests.
            var method = span.GetTagItem("mcp.method.name") as string;
            if (method is not ("initialize" or "ping" or "tools/list" or "tools/call"
                or "prompts/list" or "prompts/get" or "resources/list" or "resources/read"
                or "resources/templates/list" or "logging/setLevel" or "completion/complete"
                or "notifications/initialized" or "notifications/cancelled" or "notifications/progress"))
                method = "unknown";
            var tool = method == "tools/call" ? span.GetCustomProperty("kugg.mcp.tool") as string ?? "unknown" : null;
            span.DisplayName = tool == null ? method : $"{method} {tool}";
            span.SetTag("mcp.method.name", method);
            span.SetTag("gen_ai.tool.name", tool);
        }
        // HTTP paths can carry board and card ids. Route templates are sufficient.
        foreach (var tag in span.TagObjects.ToArray())
            if (tag.Key is not ("http.request.method" or "http.response.status_code" or "http.route"
                or "network.protocol.version" or "url.scheme" or "error.type" or "mcp.method.name"
                or "mcp.protocol.version" or "gen_ai.operation.name" or "gen_ai.tool.name" or "kugg.result"))
                span.SetTag(tag.Key, null);
    }
}
