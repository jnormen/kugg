using System.Text.Json;
using System.Text.Json.Nodes;
using Kugg.Domain.Cards;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Repositories;
using Kugg.Infrastructure.Git;
using Kugg.Infrastructure.Processes;
using Kugg.Features.CardExecution;

namespace Kugg.Features.Actions;

/// <summary>Open an already published card branch. The board cannot supply a command, host or credentials.</summary>
internal static class GitHubChange
{
    internal sealed record Source(string Repository, string Branch, string Base, string Head, string Target)
    {
        /// <summary>The base branch already has everything the job published here, so nothing remains to open or merge.</summary>
        public bool Delivered { get; init; }
    }

    /// <summary>A runner's setting names one repository, or several with commas between.</summary>
    internal static bool Allows(string? setting, string? repository) => repository != null &&
        (setting ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Contains(repository, StringComparer.OrdinalIgnoreCase);

    /// <summary>One result for the changes of a job: the first as before, and any more in <c>others</c>.</summary>
    internal static string Combine(IReadOnlyList<string> receipts)
    {
        var first = JsonNode.Parse(receipts[0])!;
        if (receipts.Count > 1) first["others"] = new JsonArray([.. receipts.Skip(1).Select(receipt => JsonNode.Parse(receipt))]);
        return first.ToJsonString();
    }

    internal static IReadOnlyList<JsonElement> Receipts(JsonElement result) =>
        [result, .. result.TryGetProperty("others", out var others) ? others.EnumerateArray() : []];

    /// <summary>What is left to open. A repository delivered before another one failed has nothing more to review.</summary>
    internal static List<Source> Remaining(List<Source> sources) =>
        sources.Exists(source => !source.Delivered) ? sources.FindAll(source => !source.Delivered) : sources;

    /// <summary>The job as each repository it has published to sees it.</summary>
    internal static List<Card> Published(Card card) =>
        [.. (card.OtherRepositories ?? []).Select(other => other.View(card)).Prepend(card).Where(view => view.PublishedHead != null)];

    internal static Task<string> OpenAsync(Card card, ProcessRunner processes, Func<CancellationToken, Task>? authorize, CancellationToken token) =>
        RunAsync(card, processes, authorize, token, null);

    internal static Task<string> DeliverAsync(StepDelivery.MemberTask task, List<StepDelivery.Input> inputs,
        ProcessRunner processes, Func<CancellationToken, Task>? authorize, CancellationToken token)
    {
        if (!task.Step.ExclusiveTarget || inputs is not [var change, var decision, ..] || inputs.Count > 3 ||
            change.Name == null || decision.Name == null || decision.Visit <= change.Visit ||
            task.Definition.Steps[change.Step].Agents.Single().Action is not ("github-open-change" or "github-open-checked-change") ||
            (task.Definition.Steps[change.Step].Agents.Single().Action == "github-open-checked-change" && change.Report.Outcome != "PASSED") ||
            task.Definition.Steps[decision.Step] is not { Agents: [var reviewer] } ||
            reviewer.Action != null || !StepDelivery.IsReadOnly(reviewer) ||
            !task.Definition.Steps[decision.Step].Inputs.Contains("result:" + change.Name) ||
            decision.Report.Outcome != "PASS")
            throw new InvalidOperationException("Require exclusive target, the PR result and a later independent PASS on that result.");
        // The third input opts into evidence on both sides of the review. Older two-input boards keep their contract.
        if (inputs is [_, _, var build])
        {
            var ids = task.Job.CardFields?.SelectMany(f => f.Scenarios ?? []).Select(s => s.Id).ToArray() ?? [];
            if (build.Name == null || build.Report.Outcome != "PASS" || build.Visit >= change.Visit ||
                !task.Definition.Steps[decision.Step].Inputs.Contains("result:" + build.Name) ||
                EvidenceHeads(task.Job, change.Report.Text) is var heads &&
                (!heads.Exists(sha => Proves(build.Report.Text, "Build", sha, ids)) || !heads.Exists(sha => Proves(decision.Report.Text, "Review", sha, ids))))
                throw new InvalidOperationException("Require passing Build and Review evidence for every agreed criterion on the published revision.");
        }
        return RunAsync(task.Job, processes, authorize, token, (change.Report.Text, decision.Report.Text));
    }

    /// <summary>The optional outcome for a reviewed pair that can no longer be merged as it was reviewed.</summary>
    internal const string Stale = "STALE";

    /// <summary>A stale change is an outcome where the board says what follows. Elsewhere it fails the step, as any other refusal.</summary>
    internal static async Task<StepActions.Result> OutcomeAsync(StepDefinition step, Func<Task<string>> merge)
    {
        try { return new(BoardDefinition.Completed, await merge()); }
        catch (InvalidOperationException error) when (error.Data[Stale] is JsonObject report && step.Routes.Exists(route => route.Outcome == Stale))
        {
            return new(Stale, report.ToJsonString());
        }
    }

    // Never name the fields of a delivery here: insights read "merged" with "url" as proof of one.
    private static InvalidOperationException StaleChange(Source source, int number, string approved, string current, string reason)
    {
        var error = new InvalidOperationException(reason);
        error.Data[Stale] = new JsonObject
        {
            ["reason"] = reason, ["number"] = number, ["Repository"] = source.Repository, ["Branch"] = source.Branch, ["Head"] = source.Head,
            ["Base"] = source.Base, ["approved"] = approved, ["current"] = current,
        };
        return error;
    }

    /// <summary>The revisions an evidence heading may name: all the job published, or those in the pull request result
    /// when another repository is delivered. A change that is not delivered must be in the result to be merged.</summary>
    internal static List<string> EvidenceHeads(Card card, string receipt) =>
        [.. new[] { string.Join(' ', Published(card).Select(view => view.PublishedHead)),
            string.Join(' ', Receipts(JsonElement.Parse(receipt)).Select(item => item.GetProperty("Head").GetString())) }.Where(heads => heads.Length > 0).Distinct()];

    internal static bool Proves(string text, string role, string sha, string[] ids)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var reading = false;
        var seen = false;
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                if (line.StartsWith($"## {role} evidence ", StringComparison.Ordinal) && seen) return false;
                reading = line == $"## {role} evidence {sha}";
                seen |= reading;
            }
            if (!reading || !line.StartsWith('|')) continue;
            var cells = line.Trim('|').Split('|', 3, StringSplitOptions.TrimEntries);
            if (!cells[0].StartsWith("AC-", StringComparison.OrdinalIgnoreCase)) continue;
            if (cells.Length != 3 || !found.Add(cells[0]) || !cells[1].Equals("pass", StringComparison.OrdinalIgnoreCase)
                || !cells[2].Any(c => c != '|' && !char.IsWhiteSpace(c))) return false;
        }
        return ids.Length > 0 && found.SetEquals(ids);
    }

    private static async Task<string> RunAsync(Card card, ProcessRunner processes, Func<CancellationToken, Task>? authorize,
        CancellationToken token, (string Receipt, string Decision)? approval)
    {
        var setting = approval == null ? "KUGG_GITHUB_PR_REPOSITORY" : "KUGG_GITHUB_MERGE_REPOSITORY";
        var views = Published(card);
        if (authorize == null || card.Repo == null || views.FirstOrDefault(view => !Allows(Environment.GetEnvironmentVariable(setting), view.Repo)) is not null
            || views.Count == 0 && !Allows(Environment.GetEnvironmentVariable(setting), card.Repo))
            throw new InvalidOperationException($"Use a personal runner with {setting} set to the exact github.com/owner/repository. Separate several with commas.");
        if (views.Count == 0)
            throw new InvalidOperationException("Publish the card branch before opening a change.");
        var api = Client(processes, token);
        List<Source> sources = [];
        foreach (var view in views) sources.Add(await SourceAsync(view, processes, fresh: approval == null, several: views.Count > 1, token));
        if (approval is { } proof)
            return await MergeAllAsync(sources, proof.Receipt, proof.Decision, api, () => authorize(token));
        List<string> receipts = [];
        foreach (var source in Remaining(sources))
        {
            var result = JsonNode.Parse(await ReconcileAsync(source, api, () => authorize(token)))!;
            var evidence = await GitHubChecks.ObserveAsync(source.Repository["github.com/".Length..], source.Base, source.Head, api, token);
            result["ci"] = JsonSerializer.SerializeToNode(evidence, JsonSerializerOptions.Web);
            receipts.Add(result.ToJsonString());
        }
        return Combine(receipts);
    }

    private static async Task<Source> SourceAsync(Card card, ProcessRunner processes, bool fresh, bool several, CancellationToken token)
    {
        var directory = StepDelivery.Worktree(card);
        var git = new GitCli(processes);
        async Task<string> Read(string args)
        {
            var result = await git.RunAsync(directory, args, token);
            return result.Succeeded ? result.Output : throw new IOException("Cannot verify the checkout and published revisions.");
        }
        if (!SafeName(card.Base) || !SafeName(card.Branch) || card.Base == card.Branch ||
            !card.Branch.StartsWith("workspace/", StringComparison.Ordinal) ||
            RepoAddress.Normalize(await Read("remote get-url origin")) != card.Repo ||
            await git.CurrentBranchAsync(directory, token) != card.Branch ||
            await Read("rev-parse HEAD") != card.PublishedHead || await Read("status --porcelain") != "")
            throw new InvalidOperationException("Expected a clean checkout of this card's published branch and origin.");
        var target = await Read($"rev-parse refs/remotes/origin/{card.Base}");
        var delivered = (await git.RunAsync(directory, $"merge-base --is-ancestor {card.PublishedHead} {target}", token)).Succeeded;
        var source = new Source(card.Repo!, card.Branch, card.Base, card.PublishedHead!, target) { Delivered = delivered };
        if (!fresh || delivered && several) return source;
        var refs = (await Read($"ls-remote --refs origin refs/heads/{card.Branch} refs/heads/{card.Base}")).Split('\n', StringSplitOptions.TrimEntries);
        if (!refs.Contains($"{card.PublishedHead}\trefs/heads/{card.Branch}") || !refs.Contains($"{target}\trefs/heads/{card.Base}"))
            throw new InvalidOperationException("Source or target changed. Refresh the checkout and verify again.");
        return source;
    }

    // Repositories cannot be merged as one. Verify every change first, so a known problem in one leaves all of them open.
    internal static async Task<string> MergeAllAsync(IReadOnlyList<Source> sources, string receipt, string decision,
        Func<string, Task<string>> api, Func<Task> authorize)
    {
        var receipts = Receipts(JsonElement.Parse(receipt));
        // One delivered before another failed has no part in the new review. Its first receipt still proves it on a retry.
        if (sources.Count > 1)
            sources = [.. sources.Where(source => !source.Delivered || receipts.Any(item => item.GetProperty("Repository").GetString() == source.Repository))];
        var approvals = decision.Split('\n').Select(line => line.TrimEnd()).TakeWhile(line => line.StartsWith("Approved: ", StringComparison.Ordinal)).ToList();
        if (sources.Count > 1 && approvals.Count != sources.Count || receipts.Count != sources.Count)
            throw new InvalidOperationException("The decision must approve the exact published source and target in every repository of the job.");
        var changes = sources.Select(source => (Source: source,
            Receipt: receipts.FirstOrDefault(item => item.GetProperty("Repository").GetString() == source.Repository) is { ValueKind: JsonValueKind.Object } own ? own.GetRawText()
                : throw new InvalidOperationException($"The pull request result lacks {source.Repository}."),
            Approval: sources.Count == 1 ? decision : approvals.Find(line => line.StartsWith($"Approved: {source.Head} ", StringComparison.Ordinal)) ?? "")).ToList();
        if (changes.Count > 1)
            foreach (var change in changes) await MergeAsync(change.Source, change.Receipt, change.Approval, api, authorize, verifyOnly: true);
        List<string> merged = [];
        foreach (var change in changes)
            try { merged.Add(await MergeAsync(change.Source, change.Receipt, change.Approval, api, authorize)); }
            catch (InvalidOperationException error) when (error.Data[Stale] is JsonObject report && merged.Count > 0)
            {
                // The target moved after the first merge. Keep the proof of what is delivered.
                report["delivered"] = new JsonArray([.. merged.Select(item => JsonNode.Parse(item))]);
                throw;
            }
        return Combine(merged);
    }

    internal static Func<string, Task<string>> Client(ProcessRunner processes, CancellationToken token) =>
        Client((args, stop) => processes.CaptureAsync("gh", $"api --hostname github.com {args}", AppContext.BaseDirectory, stop,
            new Dictionary<string, string> { ["GH_PROMPT_DISABLED"] = "1" }, maxCharsPerStream: 1024 * 1024), TimeSpan.FromMinutes(1), token);

    internal static Func<string, Task<string>> Client(Func<string, CancellationToken, Task<ProcessResult>> gh, TimeSpan limit, CancellationToken token)
    {
        async Task<string> Api(string args)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(limit);
            ProcessResult response;
            try { response = await gh(args, timeout.Token); }
            // Our own limit is a failure. Only the owner, a lost lease or the runner stops the work.
            catch (OperationCanceledException error) when (!token.IsCancellationRequested)
            {
                throw new IOException("GitHub did not answer in time. Check the connection, then resume to check for an existing change.", error);
            }
            return response.Succeeded ? response.Output :
                throw new IOException("GitHub request failed. Check gh access and the branch, then resume to check for an existing change.");
        }
        return Api;
    }

    internal static async Task<string> MergeAsync(Source source, string receipt, string decision,
        Func<string, Task<string>> api, Func<Task> authorize, bool verifyOnly = false)
    {
        var opened = JsonElement.Parse(receipt);
        var number = opened.GetProperty("number").GetInt32();
        var target = opened.GetProperty("Target").GetString();
        if (source.Repository.Split('/') is not ["github.com", var owner, var repo] ||
            !SafeName(owner) || !SafeName(repo) || !SafeName(source.Base) || !SafeName(source.Branch) ||
            owner == "." || repo == "." || number <= 0 || target is not { Length: 40 } || !target.All(char.IsAsciiHexDigit) ||
            source.Head.Length != 40 || !source.Head.All(char.IsAsciiHexDigit) ||
            opened.GetProperty("Repository").GetString() != source.Repository || opened.GetProperty("Branch").GetString() != source.Branch ||
            opened.GetProperty("Base").GetString() != source.Base || opened.GetProperty("Head").GetString() != source.Head ||
            decision.Split('\n')[0].TrimEnd() != $"Approved: {source.Head} {target}")
            throw new InvalidOperationException("The decision must approve the exact published source and target.");

        var name = $"{owner}/{repo}";
        var endpoint = $"repos/{name}/pulls/{number}";
        async Task<JsonElement> ReadAsync()
        {
            var pr = JsonElement.Parse(await api(endpoint));
            if (pr.GetProperty("number").GetInt32() != number ||
                pr.GetProperty("html_url").GetString() != opened.GetProperty("url").GetString() ||
                !Matches(pr.GetProperty("head"), name, source.Branch, source.Head) ||
                !Matches(pr.GetProperty("base"), name, source.Base, null))
                throw new InvalidOperationException("The pull request identity or source revision changed.");
            return pr;
        }

        var current = await ReadAsync();
        if (!current.GetProperty("merged").GetBoolean())
        {
            var state = current.GetProperty("mergeable_state").GetString();
            var tip = current.GetProperty("base").GetProperty("sha").GetString();
            var moved = source.Target != target || tip != target;
            var refusal = moved ? $"The target revision differs from {target}. Refresh and verify the change again."
                : $"GitHub has not cleared this pull request for merge (mergeable_state={state ?? "unknown"}). Check conflicts, reviews and branch rules.";
            // Only new work on the branch helps against these. Every other state is for a person or for GitHub.
            if ((moved || state is "behind" or "dirty") && current.GetProperty("state").GetString() == "open")
                throw StaleChange(source, number, target, source.Target != target ? source.Target : tip ?? "", refusal);
            if (moved) throw new InvalidOperationException(refusal);
            if (current.GetProperty("state").GetString() != "open")
                throw new InvalidOperationException("The pull request is closed without a confirmed merge.");
            if (current.GetProperty("draft").GetBoolean())
                throw new InvalidOperationException("The pull request is still a draft.");
            if (current.GetProperty("mergeable").ValueKind != JsonValueKind.True || state != "clean")
                throw new InvalidOperationException(refusal);

            // GitHub conditions the write on the head only. Require the host to reject stale branches.
            var checks = JsonElement.Parse(await api(GitHubChecks.Protection(name, source.Base)));
            if (checks.GetProperty("strict").ValueKind != JsonValueKind.True)
                throw new InvalidOperationException("Require up-to-date branches before automatic merge.");
            var evidence = await GitHubChecks.ReadAsync(name, source.Head, checks, api);
            if (evidence.Outcome != "PASSED")
                throw new InvalidOperationException($"Required GitHub checks for {source.Head} are {evidence.Outcome}. " +
                    (evidence.Reason ?? string.Join(", ", evidence.Checks.Where(c => c.State != "success").Select(c => c.Name))));
            if (verifyOnly) return "";
            await authorize();
            try { await api($"{endpoint}/merge --method PUT -f sha={source.Head} -f merge_method=merge"); }
            catch (IOException error)
            {
                throw new IOException($"GitHub did not confirm the merge. {opened.GetProperty("url").GetString()} may be merged. Resume to check the same pull request before anything is sent again.", error);
            }
            current = await ReadAsync();
        }

        // A retry after a lost response must also prove the originally approved pair.
        var sha = current.GetProperty("merge_commit_sha").GetString();
        if (!current.GetProperty("merged").GetBoolean() || sha is not { Length: 40 } || !sha.All(char.IsAsciiHexDigit))
            throw new InvalidOperationException("GitHub did not confirm the merge.");
        var commit = JsonElement.Parse(await api($"repos/{name}/commits/{sha}"));
        var parents = commit.GetProperty("parents").EnumerateArray().Select(p => p.GetProperty("sha").GetString());
        if (commit.GetProperty("sha").GetString() != sha || !parents.SequenceEqual([target, source.Head]))
            throw new InvalidOperationException("The merge commit does not match the reviewed pair.");
        return JsonSerializer.Serialize(new { number, url = opened.GetProperty("url"), source.Repository, source.Base, merged = sha, previous = target });
    }

    private static bool Matches(JsonElement side, string name, string branch, string? sha) =>
        string.Equals(side.GetProperty("repo").GetProperty("full_name").GetString(), name, StringComparison.OrdinalIgnoreCase) &&
        side.GetProperty("ref").GetString() == branch && (sha == null || side.GetProperty("sha").GetString() == sha);

    internal static bool SafeName(string name) => name.Length > 0 && !name.StartsWith('-') &&
        !name.Contains("..", StringComparison.Ordinal) && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/');

    internal static async Task<string> ReconcileAsync(Source source, Func<string, Task<string>> api, Func<Task> authorize)
    {
        if (source.Repository.Split('/') is not ["github.com", var owner, var repo] ||
            !SafeName(owner) || !SafeName(repo) || owner == "." || repo == "." || !SafeName(source.Branch) || !SafeName(source.Base))
            throw new InvalidOperationException("Unsupported repository or branch name.");
        var name = $"{owner}/{repo}";
        var endpoint = $"repos/{name}/pulls";
        var matches = JsonSerializer.Deserialize<JsonElement[]>(await api(
            $"{endpoint} --method GET -f state=all -f head={owner}:{source.Branch} -F per_page=2"));
        JsonElement change;
        if (matches is [])
        {
            await authorize();
            change = JsonSerializer.Deserialize<JsonElement>(await api(
                $"{endpoint} --method POST -f head={source.Branch} -f base={source.Base} -f title=\"Kugg {source.Branch}\""));
        }
        else if (matches is [var existing]) change = existing;
        else throw new InvalidOperationException("Multiple changes found for this branch. Resolve them before resuming.");

        var number = change.GetProperty("number").GetInt32();
        var url = $"https://github.com/{name}/pull/{number}";
        if (number <= 0 || !url.Equals(change.GetProperty("html_url").GetString(), StringComparison.OrdinalIgnoreCase) ||
            change.GetProperty("state").GetString() != "open" ||
            !Matches(change.GetProperty("head"), name, source.Branch, source.Head) ||
            !Matches(change.GetProperty("base"), name, source.Base, source.Target))
            throw new InvalidOperationException("The change is closed or no longer matches the repository, branches and revisions. Verify again.");
        return JsonSerializer.Serialize(new { number, url, state = "open", source.Repository, source.Branch, source.Head, source.Base, source.Target });
    }
}
