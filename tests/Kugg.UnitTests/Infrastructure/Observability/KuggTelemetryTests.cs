using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kugg.Domain.Cards;
using Kugg.Features.CardExecution;
using Kugg.Features.Actions;
using Kugg.Features.Runners;
using Kugg.Infrastructure.Observability;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Logs;

namespace Kugg.UnitTests.Infrastructure.Observability;

public sealed class KuggTelemetryTests
{
    private sealed class CapturedLogs : BaseProcessor<LogRecord>
    {
        public readonly List<(string? Body, string? Message, Exception? Error, ActivityTraceId Trace, Dictionary<string, object?> Fields)> Entries = [];

        public override void OnEnd(LogRecord record) =>
            Entries.Add((record.Body, record.FormattedMessage, record.Exception, record.TraceId,
                (record.Attributes ?? []).ToDictionary(pair => pair.Key, pair => pair.Value)));
    }

    [Fact]
    public void ExportKeepsTraceAndErrorTypeWithoutTheCommandOrCardTitle()
    {
        using var activity = new Activity("run step work").Start();
        using var captured = new CapturedLogs();
        using var factory = LoggerFactory.Create(builder =>
            TelemetrySetup.Logging(builder, options => options.AddProcessor(captured)));
        var logger = factory.CreateLogger(RunnerOutputProvider.Category);
        const string privateText = "private-command-with-token";
        using var scope = logger.BeginScope(privateText);
        logger.StepFailed(privateText, "work", privateText, new IOException(privateText));
        factory.CreateLogger("Other").StepTaken(privateText, "work", 1);
        var entry = Assert.Single(captured.Entries);
        Assert.Equal("StepFailed", entry.Body);
        Assert.Equal(activity.TraceId, entry.Trace);
        Assert.Null(entry.Message);
        Assert.Null(entry.Error);
        Assert.Equal(3, entry.Fields.Count);
        Assert.Equal(KuggTelemetry.CardKey(privateText), entry.Fields["kugg.card"]);
        Assert.Equal("work", entry.Fields["kugg.step"]);
        Assert.Equal("System.IO.IOException", entry.Fields["error.type"]);
    }

    [Fact]
    public void ADeclaredErrorOutcomeIsIndependentOfFailureAndMissingCostIsNotFree()
    {
        using var listener = new MeterListener();
        var board = Guid.NewGuid().ToString();
        var attempts = new List<(string Result, bool Priced, string Model)>();
        listener.InstrumentPublished = (instrument, sink) =>
        {
            if (instrument.Meter.Name == KuggTelemetry.Name && instrument.Name == "kugg.agent.attempts")
                sink.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, _, tags, _) =>
        {
            var labels = tags.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value);
            if (!Equals(labels["kugg.board"], board)) return;
            attempts.Add(((string)labels["kugg.result"]!, (bool)labels["kugg.cost.known"]!, (string)labels["gen_ai.request.model"]!));
            Assert.DoesNotContain("kugg.card", labels.Keys);
        });
        listener.Start();
        var run = new StepRun { Step = "custom" };
        var result = new AgentRunResult(board, run.Step, "author", run, "error", "model-a", "one");
        KuggTelemetry.AttemptEnded(null, result);
        run.CostUsd = 0;
        KuggTelemetry.AttemptEnded(null, result, StepStatus.Timeout);
        Assert.Equal([("completed", false, "model-a"), ("timeout", true, "model-a")], attempts);
    }

    [Fact]
    public void StepEnded_NamesTheErrorsType_When_TheStepEndedWithAnError()
    {
        // Arrange
        using var sut = new Activity("step work").Start();

        // Act
        KuggTelemetry.StepEnded(sut, "sample", "work", TimeSpan.FromSeconds(1), null, new InvalidDataException("no such step"));

        // Assert
        Assert.Equal(ActivityStatusCode.Error, sut.Status);
        Assert.Null(sut.StatusDescription);
        Assert.Equal(("System.IO.InvalidDataException", "error"), (sut.GetTagItem("error.type"), sut.GetTagItem("kugg.outcome")));
    }

    [Fact]
    public void StepEnded_NamesNoError_When_TheStepDelivered()
    {
        // Arrange
        using var sut = new Activity("step work").Start();

        // Act
        KuggTelemetry.StepEnded(sut, "sample", "work", TimeSpan.FromSeconds(1), ["completed"], null);

        // Assert
        Assert.Equal(ActivityStatusCode.Unset, sut.Status);
        Assert.Equal((null, "completed"), (sut.GetTagItem("error.type"), sut.GetTagItem("kugg.outcome")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AgentUsageIncludesCacheAndCreditsWhenReported(bool reported)
    {
        using var span = new Activity("agent").Start();
        var run = new StepRun { Step = "custom", TokensReported = reported, InputTokens = 10, CacheReadTokens = 70, CacheWriteTokens = 20, Credits = 25 };
        using var metrics = new MeterListener();
        metrics.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == KuggTelemetry.Name && instrument.Name is "kugg.agent.cost" or "kugg.agent.tokens")
                listener.EnableMeasurementEvents(instrument);
        };
        var board = Guid.NewGuid().ToString();
        var counts = new Dictionary<string, long>();
        double? cost = null;
        metrics.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            var labels = tags.ToArray().ToDictionary(pair => pair.Key, pair => pair.Value);
            if (Equals(labels["kugg.board"], board)) counts.Add((string)labels["gen_ai.token.type"]!, value);
        });
        metrics.SetMeasurementEventCallback<double>((_, value, tags, _) =>
        {
            if (tags.ToArray().Any(pair => pair.Key == "kugg.board" && Equals(pair.Value, board))) cost = value;
        });
        metrics.Start();
        var result = new AgentRunResult(board, "custom", "member", run, "ok", null);
        KuggTelemetry.AttemptEnded(span, result);
        KuggTelemetry.AgentEnded(span, result);
        Assert.Equal(0.25, cost);
        if (reported) Assert.Equal((10L, 70L, 20L), (counts["input"], counts["cache_read"], counts["cache_write"]));
        else Assert.Empty(counts);
        Assert.Equal(reported ? 100L : (long?)null, span.GetTagItem("gen_ai.usage.input_tokens"));
        Assert.Equal(0.25, span.GetTagItem("kugg.cost_usd"));
    }

    [Fact]
    public void CardRunEnded_NamesTheErrorsType_When_TheRunEndedWithAnError()
    {
        // Arrange
        using var sut = new Activity("card run").Start();

        // Act
        KuggTelemetry.CardRunEnded(sut, "sample", new Card { Id = "one", Title = "Run", Branch = "", Base = "", Stage = Stage.Failed }, new IOException("the disk is full"));

        // Assert
        Assert.Equal(ActivityStatusCode.Error, sut.Status);
        Assert.Null(sut.StatusDescription);
        Assert.Equal(("System.IO.IOException", Stage.Failed), (sut.GetTagItem("error.type"), sut.GetTagItem("kugg.stage")));
    }
}
