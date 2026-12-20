using System.Text.Json;
using Kugg.Actions;
using Xunit;

namespace Kugg.Tests;

public sealed class GitHubChangeTests
{
    private static readonly string Head = new('a', 40);
    private static readonly string Target = new('b', 40);
    private static readonly GitHubChange.Source Source = new("github.com/acme/demo", "workspace/lab/job", "main", Head, Target);
    private static string Response(string? head = null, string? target = null, string status = "open", string repo = "acme/demo") =>
        JsonSerializer.Serialize(new
        {
            number = 4, html_url = "https://github.com/acme/demo/pull/4", state = status,
            head = new { @ref = Source.Branch, sha = head ?? Head, repo = new { full_name = repo } },
            @base = new { @ref = "main", sha = target ?? Target, repo = new { full_name = "acme/demo" } }
        });

    [Fact]
    public async Task MergeRequiresCurrentReviewAndReconcilesALostReply()
    {
        var opened = await GitHubChange.ReconcileAsync(Source, _ => Task.FromResult($"[{Response()}]"), () => Task.CompletedTask);
        var decision = $"Approved: {Head} {Target}";
        var merged = new string('c', 40);
        var state = "clean";
        var writes = 0;
        var leases = 0;
        var target = Target;
        var strict = false;
        var parent = Target;
        Task<string> Api(string args)
        {
            if (args.Contains("PUT"))
            {
                Assert.Contains("pulls/4/merge", args);
                Assert.Contains($"sha={Head}", args);
                writes++;
                throw new IOException("lost reply");
            }
            if (args.Contains("/protection/")) return Task.FromResult(JsonSerializer.Serialize(new { strict }));
            if (args.Contains("/commits/"))
                return Task.FromResult(JsonSerializer.Serialize(new { sha = merged, parents = new[] { new { sha = parent }, new { sha = Head } } }));
            var pr = Response(target: target, status: writes > 0 ? "closed" : "open");
            return Task.FromResult(pr[..^1] + ",\"merged\":" + (writes > 0 ? "true" : "false") +
                $",\"merge_commit_sha\":\"{merged}\",\"draft\":false,\"mergeable\":true,\"mergeable_state\":\"{state}\"}}");
        }
        Task Merge(string proof, string? checkout = null) => GitHubChange.MergeAsync(Source with { Target = checkout ?? Target }, opened, proof, Api, () => { leases++; return Task.CompletedTask; });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge("PASS"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge($"Approved: {Target} {Head}"));
        target = Head;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision));
        target = Target;
        state = "blocked";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision));
        state = "clean";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision));
        strict = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision, Head));
        Assert.Equal(0, leases);
        Assert.Equal(0, writes);
        await Assert.ThrowsAsync<IOException>(() => Merge(decision));
        parent = Head;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Merge(decision, merged));
        parent = Target;
        await Merge(decision, merged);
        Assert.Equal(1, writes);
        Assert.Equal(1, leases);
    }

    [Fact]
    public async Task Reconcile_AfterLostReplyReusesTheExactOpenChange()
    {
        var calls = new List<string>();
        var created = false;
        Task<string> Api(string args)
        {
            calls.Add(args);
            if (args.Contains("POST"))
            {
                created = true;
                throw new IOException("lost reply");
            }
            return Task.FromResult(created ? $"[{Response()}]" : "[]");
        }
        var leases = 0;
        Task Authorize() { leases++; return Task.CompletedTask; }
        await Assert.ThrowsAsync<IOException>(() => GitHubChange.ReconcileAsync(Source, Api, Authorize));
        var receipt = await GitHubChange.ReconcileAsync(Source, Api, Authorize);
        Assert.Equal(1, leases);
        Assert.Single(calls, c => c.Contains("POST"));
        Assert.All(calls, c => Assert.Contains("repos/acme/demo/pulls", c));
        Assert.Contains("state=all", calls[0]);
        Assert.Contains("head=acme:workspace/lab/job", calls[0]);
        Assert.Contains(Head, receipt);
        Assert.Contains(Target, receipt);
        Assert.Contains("https://github.com/acme/demo/pull/4", receipt);
        var input = JsonSerializer.Deserialize<JsonElement>(receipt);
        Assert.Equal("open", input.GetProperty("state").GetString());
        Assert.Equal("acme/demo", input.GetProperty("Repository").GetString()!.Split('/', 2)[1]);
        Assert.Equal(Source.Branch, input.GetProperty("Branch").GetString());
    }

    [Fact]
    public async Task Reconcile_RefusesStaleClosedAmbiguousOrForeignChangesAndLostLeases()
    {
        foreach (var existing in new[] { Response(head: Target), Response(target: Head), Response(status: "closed"),
                     Response(repo: "fork/demo"), Response() + "," + Response() })
            await Assert.ThrowsAsync<InvalidOperationException>(() => GitHubChange.ReconcileAsync(Source,
                _ => Task.FromResult($"[{existing}]"), () => throw new Exception("Unexpected write")));
        await Assert.ThrowsAsync<OperationCanceledException>(() => GitHubChange.ReconcileAsync(Source,
            args => { Assert.DoesNotContain("POST", args); return Task.FromResult("[]"); }, () => throw new OperationCanceledException()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => GitHubChange.ReconcileAsync(Source,
            args => Task.FromResult(args.Contains("POST") ? Response(head: Target) : "[]"), () => Task.CompletedTask));
    }
}
