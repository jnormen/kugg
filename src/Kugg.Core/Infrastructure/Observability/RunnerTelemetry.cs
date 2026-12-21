using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Kugg.Features.Runners;

namespace Kugg.Infrastructure.Observability;

/// <summary>What the runner says, and its own export of Kugg's spans, metrics and log. The agents
/// run here, so their time, tokens and cost are measured here: a server that hands its steps to
/// runners sees none of it unless the runner exports it too.</summary>
internal sealed class RunnerTelemetry : IDisposable
{
    private const string ServiceName = "kugg-runner";
    private readonly List<IDisposable> _exports = [];

    /// <summary>Says each entry on the writer the runner was started with, and exports it when the runner exports.</summary>
    public ILogger Logger { get; }

    private RunnerTelemetry(ILogger logger) => Logger = logger;

    /// <summary>Export over OTLP to where <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> says, until the result is
    /// disposed, which sends what is left. An environment that names no endpoint exports nothing.</summary>
    public static RunnerTelemetry Start(Func<string, string?> environment, TextWriter says, string role = "standalone")
    {
        if (!TelemetrySetup.Enabled(environment)) return new(new WriterLogger(says));
        void Describe(ResourceBuilder builder) => TelemetrySetup.Describe(builder, ServiceName, role, environment);
        var resource = ResourceBuilder.CreateDefault();
        Describe(resource);
        var logs = LoggerFactory.Create(logging =>
        {
            logging.AddProvider(new RunnerOutputProvider(says));
            TelemetrySetup.Logging(logging, export =>
            {
                export.SetResourceBuilder(resource);
                export.AddOtlpExporter();
            });
        });
        var sut = new RunnerTelemetry(logs.CreateLogger(RunnerOutputProvider.Category));
        sut._exports.Add(TelemetrySetup.Tracing(Sdk.CreateTracerProviderBuilder().ConfigureResource(Describe)).AddOtlpExporter().Build());
        sut._exports.Add(TelemetrySetup.Metrics(Sdk.CreateMeterProviderBuilder().ConfigureResource(Describe)).AddOtlpExporter().Build());
        sut._exports.Add(logs);
        return sut;
    }

    public void Dispose()
    {
        foreach (var export in _exports) export.Dispose();
    }
}
