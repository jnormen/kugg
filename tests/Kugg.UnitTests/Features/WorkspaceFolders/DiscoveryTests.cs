using Kugg.Dashboard.Features.WorkspaceFolders;
using Kugg.Features.Agents;
using Kugg.Features.CardExecution;

namespace Kugg.UnitTests.Features.WorkspaceFolders;

public sealed class DiscoveryTests : IDisposable
{
    private readonly string _root = TestWorkspace.NewCheckout("factory-telemetry-");

    public void Dispose() => TestWorkspace.DeleteCheckout(_root);

    [Fact]
    public void DiscoveryNeedsCompleteEvidenceAndAnExplicitExclusion()
    {
        var start = DateTimeOffset.UtcNow;
        var trace = new ContextTrace(_root, null);
        trace.Record(start, "search");
        trace.Record(start.AddSeconds(1), "read", "a.cs");
        trace.Record(start.AddSeconds(2), "read", "a.cs");
        trace.ReportedTokens = 55;
        trace.Record(start.AddSeconds(3), "read", "b.cs");
        var key = new DiscoveryKey(["b.cs"], ["a.cs"], []);
        var run = new StepRun { Step = "custom", Started = start, Log = "logs/run.log" };
        Directory.CreateDirectory(Path.Combine(_root, "card", "logs"));
        run.Context = trace.Save(Path.Combine(_root, "card", "logs", "run"), start);
        var hit = Discovery.Measure(key, _root, "card", run, 1);
        Assert.Equal(2, hit.Rank);
        Assert.Equal(1, hit.Searches);
        Assert.Equal(2, hit.ExcludedReads);
        Assert.Equal(3000, hit.ElapsedMs);
        Assert.Equal(55, hit.ReportedTokens);
        Assert.Null(Discovery.Measure(key with { Excluded = [] }, _root, "card", run, 1).ExcludedReads);
        Assert.False(DiscoveryKey.TryCreate("../private", null, null, out _));
        run.Context = run.Context with { Truncated = true };
        Assert.Null(Discovery.Measure(key, _root, "card", run, 1).Rank);
    }
}
