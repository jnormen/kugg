using System.Diagnostics;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Hosting;

namespace Kugg.Tests;

internal sealed class OtlpReceiver(WebApplication app) : IAsyncDisposable
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(string Signal, string Data)> _batches = new();
    public string Endpoint => app.Urls.Single();

    public Task StopAsync(CancellationToken token) => app.StopAsync(token);

    public bool Found(string signal, string text) =>
        _batches.Any(b => b.Signal == signal && b.Data.Contains(text, StringComparison.Ordinal));

    public static async Task<OtlpReceiver> StartAsync(CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var receiver = builder.Build();
        var sink = new OtlpReceiver(receiver);
        receiver.MapPost("/v1/{signal}", async (string signal, HttpRequest request) =>
        {
            using var buffer = new MemoryStream();
            await request.Body.CopyToAsync(buffer, request.HttpContext.RequestAborted);
            // OTLP protobuf carries strings as UTF-8. Inspect the complete uncompressed payload,
            // including resources, exceptions, events, scope attributes and metric exemplars.
            sink._batches.Enqueue((signal, Encoding.UTF8.GetString(buffer.ToArray())));
            return Results.Bytes([], "application/x-protobuf");
        });
        await receiver.StartAsync(token);
        return sink;
    }

    public static void Configure(ProcessStartInfo start, string? receiver)
    {
        foreach (var name in start.Environment.Keys.Where(k => k.StartsWith("OTEL_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(name);
        if (receiver != null)
        {
            start.Environment["K8S_CLUSTER_NAME"] = "sample-cluster";
            start.Environment["K8S_POD_NAME"] = "sample-pod";
            start.Environment["OTEL_EXPORTER_OTLP_ENDPOINT"] = receiver;
            start.Environment["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf";
            start.Environment["OTEL_BSP_SCHEDULE_DELAY"] = "100";
            start.Environment["OTEL_BLRP_SCHEDULE_DELAY"] = "100";
            start.Environment["OTEL_METRIC_EXPORT_INTERVAL"] = "300";
        }
    }

    public ValueTask DisposeAsync() => app.DisposeAsync();
}
