using System.Diagnostics;
using System.Diagnostics.Metrics;
using Kugg.Engine;

namespace Kugg.Tests;

public sealed class KuggTelemetryTests
{
    [Fact]
    public void StepEnded_NamesTheErrorsType_When_TheStepEndedWithAnError()
    {
        // Arrange
        using var sut = new Activity("step work").Start();

        // Act
        KuggTelemetry.StepEnded(sut, "sample", "work", TimeSpan.FromSeconds(1), null, new InvalidDataException("no such step"));

        // Assert
        Assert.Equal((ActivityStatusCode.Error, "no such step"), (sut.Status, sut.StatusDescription));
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
        Assert.Equal((ActivityStatusCode.Error, "the disk is full"), (sut.Status, sut.StatusDescription));
        Assert.Equal(("System.IO.IOException", Stage.Failed), (sut.GetTagItem("error.type"), sut.GetTagItem("kugg.stage")));
    }
}
