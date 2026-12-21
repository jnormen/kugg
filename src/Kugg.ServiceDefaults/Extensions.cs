using Kugg.Domain.Cards;
using Kugg.Infrastructure.Observability;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Microsoft.Extensions.Hosting;

/// <summary>Aspire's service defaults, as Kugg uses them: OpenTelemetry exported over OTLP when
/// Aspire (or anything else) sets <c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, health endpoints, and resilient
/// HTTP clients.</summary>
public static class Extensions
{
    private const string HealthEndpointPath = "/health";
    private const string AlivenessEndpointPath = "/alive";
    private const string ServiceName = "kugg-server";

    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        // The SDK prints the raw, client-supplied tool name and exception. McpTelemetry
        // records the matched name and failure even when telemetry export is disabled.
        builder.Logging.AddFilter<ConsoleLoggerProvider>("ModelContextProtocol", LogLevel.None);
        builder.ConfigureOpenTelemetry();
        builder.Services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Healthy(), ["live"]);
        builder.Services.AddServiceDiscovery();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();
            http.AddServiceDiscovery();
        });
        return builder;
    }

    public static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder) where TBuilder : IHostApplicationBuilder
    {
        string? Read(string key) => builder.Configuration[key];
        if (string.Equals(Read("OTEL_SDK_DISABLED"), "true", StringComparison.OrdinalIgnoreCase)) return builder;
        TelemetrySetup.Logging(builder.Logging);

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => TelemetrySetup.Describe(resource, ServiceName, "server", Read))
            .WithMetrics(metrics => TelemetrySetup.Metrics(metrics)
                // MCP SDK exemplars can still carry discarded dimensions such as an untrusted
                // tool name. Measure the registered tool at the handler boundary instead.
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation())
            .WithTracing(tracing => TelemetrySetup.Tracing(tracing)
                .AddSource(KuggTelemetry.McpSource)
                .AddAspNetCoreInstrumentation(options =>
                    // The page polls every couple of seconds and Aspire asks for health: neither is a trace worth keeping.
                    options.Filter = context =>
                        !context.Request.Path.StartsWithSegments(HealthEndpointPath)
                        && !context.Request.Path.StartsWithSegments(AlivenessEndpointPath)
                        && !context.Request.Path.StartsWithSegments("/api/boards")
                        && !context.Request.Path.StartsWithSegments("/api/runner/take")
                        && !context.Request.Path.StartsWithSegments("/api/runner/pulse")
                        && !context.Request.Path.StartsWithSegments("/api/tab"))
                .AddHttpClientInstrumentation(options => options.FilterHttpRequestMessage = request =>
                    request.RequestUri?.AbsolutePath is not ("/api/runner/take" or "/api/runner/pulse")));

        if (TelemetrySetup.Enabled(Read))
            builder.Services.AddOpenTelemetry().UseOtlpExporter();

        return builder;
    }

    /// <summary><c>/health</c> (everything ready) and <c>/alive</c> (the process answers), for Aspire.</summary>
    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        app.MapHealthChecks(HealthEndpointPath);
        app.MapHealthChecks(AlivenessEndpointPath, new HealthCheckOptions { Predicate = r => r.Tags.Contains("live") });
        return app;
    }
}
