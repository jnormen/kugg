using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Kugg.Processes;

// Invoked through codex, gitleaks and trivy shims on the isolated checkout's PATH.
switch (args[0])
{
    case "gitleaks": File.WriteAllText(Argument("--report-path"), "[]"); return 0;
    case "trivy": File.WriteAllText(Argument("--output"), """{"Results":[]}"""); return 0;
    case "codex":
        if (Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_HEADERS") == "x-test=runner-only")
            throw new InvalidOperationException("The agent inherited the runner's OTLP credentials.");
        if (Environment.GetEnvironmentVariable("KUGG_TOKEN_FILE")?.EndsWith("runner-only.token", StringComparison.Ordinal) == true ||
            Environment.GetEnvironmentVariable("IDENTITY__CLIENTSECRET") == "test-runner-only")
            throw new InvalidOperationException("The agent inherited Kugg authentication settings.");
        break;
    default: throw new ArgumentException($"Unknown fixture tool {args[0]}");
}

string Argument(string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 ? args[index + 1] : throw new ArgumentException($"Missing {name}");
}

var promptFile = Regex.Match(string.Join(" ", args), @"Read the file '(.+?)' and follow").Groups[1].Value;
var visit = Path.GetDirectoryName(promptFile)!;
var job = Directory.GetParent(visit)!.FullName;
var role = Path.GetFileName(promptFile)[..^".prompt.txt".Length];
var output = Path.Combine(visit, role + ".md");
var prompt = File.ReadAllText(promptFile);
if (role.StartsWith("consult-", StringComparison.Ordinal))
{
    File.WriteAllText("consult-stray.txt", "stray");
    await WaitUntilAsync(() => !File.Exists(Path.Combine(visit, "hold-consult")), 60);
    if (!role.EndsWith("-reader", StringComparison.Ordinal))
        File.WriteAllText(output, "## Recommendation\nContinue.\n\n## Draft answer\nGo ahead.\n");
    return 0;
}

var title = File.ReadAllText(Path.Combine(job, "feature.md"));
var stagedReview = title == "Direct greeting with review";
var enterprise = title.Contains("enterprise greeting", StringComparison.Ordinal);
var retry = prompt.Contains("Your delivery is incomplete");
bool OwnerSays(string text) => Directory.GetFiles(job, "response-*.md").Any(path =>
    prompt.Contains(Path.GetFileName(path)) && File.ReadAllText(path).Contains(text));
void Outcome(string value) => File.WriteAllText(output + ".outcome", value);
const string criteria = "## Acceptance criteria\n- AC-1 **Given** a fresh checkout\n  **When** I read greeting.txt\n  **Then** I see Hello.\n  Verify: inspection — greeting.txt\n";
string report;
switch (role)
{
    case "intake" when enterprise:
        Require(prompt.Contains("## Card type:") && !prompt.Contains("DIRECT_BUILD:"), "Missing intake types or unexpected shortcut");
        if (prompt.Contains("Choose the card type"))
            File.WriteAllText(output + ".type", title.StartsWith("Fast REST", StringComparison.Ordinal) ? "task" : title.StartsWith("Fast", StringComparison.Ordinal) || title.StartsWith("Docs only", StringComparison.Ordinal) ? "story" : title.StartsWith("Text", StringComparison.Ordinal) ? "task" : "bug");
        Outcome(title.StartsWith("Reject", StringComparison.Ordinal) ? "REJECT" : "ACCEPT");
        report = $"## Title\n{title}\n";
        break;
    case "dispatcher":
        var type = Regex.Match(prompt, @"## Card type: \w+ \((\w+)\)").Groups[1].Value;
        Require(type.Length > 0 && PreviousOutcome("intake") == "ACCEPT", "Triage lacks the intake decision or card type");
        Require(prompt.Contains("TEXT_EDIT"), "Triage is not offered the text edit route");
        if (title.StartsWith("Fast UX", StringComparison.Ordinal))
        {
            Require(prompt.Contains("UX:"), "Missing interface route");
            Outcome(OwnerSays("Add a greeting screen.") ? "UX" : "ASK");
            report = OwnerSays("Add a greeting screen.") ? "## Classification\nA story with a visible screen."
                : "Does the greeting need a visible screen or only a service?";
            break;
        }
        Outcome(title.StartsWith("Text", StringComparison.Ordinal) ? "TEXT_EDIT" : type.ToUpperInvariant());
        report = $"## Classification\n{type} based on the request.\n";
        break;
    case "editor":
        Require(!File.Exists(Path.Combine(job, "spec.md")) && prompt.Contains("NEEDS_SPEC"), "The text edit expects no specification and a way back to one");
        if (title.StartsWith("Text and code", StringComparison.Ordinal))
        {
            Outcome("NEEDS_SPEC");
            report = "The greeting itself changes too.";
            break;
        }
        Directory.CreateDirectory("docs");
        File.WriteAllText("docs/greeting.md", "# Greeting\n\nUpdated wording.\n");
        await CommitChangesAsync(job);
        Outcome("DONE");
        report = "## Summary\n- The greeting page reads better.\n";
        break;
    case "investigator":
        if (title.StartsWith("Unclear", StringComparison.Ordinal) && !prompt.Contains("The owner has answered."))
        {
            Outcome("ASK");
            report = "Which greeting is expected?";
            break;
        }
        var problem = prompt.Contains("## Card type: Issue") ? "Problem and impact" : "Reproduction and expected behaviour";
        Require((title == "Standalone enterprise greeting" ? PreviousOutcome("intake") == "ACCEPT" : PreviousOutcome("dispatcher") != null)
            && prompt.Contains("## " + problem), "Missing issue or bug fields");
        report = $"## {problem}\nNo greeting on a new checkout.\n\n" + criteria;
        File.WriteAllText(Path.Combine(job, "spec.md"), report);
        Outcome("CONFIRMED");
        break;
    case "fixer":
        Require(File.Exists(Path.Combine(job, "spec.md")), "Fixer lacks baseline");
        File.WriteAllText("greeting.txt", PreviousOutcome("verifier") == "CHANGES" ? "Hello.\n" : "Hello\n");
        await CommitChangesAsync(job);
        report = "Added greeting.";
        break;
    case "verifier":
        var verified = File.ReadAllText("greeting.txt").Trim() == "Hello.";
        Require(prompt.Contains("replay the original trigger") && PreviousOutcome("checks") == "PASS", "Missing independent verification");
        Outcome(verified ? "PASS" : "CHANGES");
        report = "Checked punctuation.";
        break;
    case "intake":
        if (title.StartsWith("Direct greeting", StringComparison.Ordinal))
        {
            Require(prompt.Contains("DIRECT_BUILD") && prompt.Contains("spec.md"), "Intake lacks direct-build handoff instructions");
            File.WriteAllText(Path.Combine(job, "spec.md"), criteria);
            Outcome("DIRECT_BUILD");
        }
        else Outcome(title.StartsWith("Reject", StringComparison.Ordinal) ? "REJECT" : "accept");
        File.WriteAllText(output + ".title", $"Card: {title}\n");
        if (title != "Risky greeting" || retry) File.WriteAllText(output + ".type", "task\n");
        report = "Already up to date.";
        break;
    case "spec-writer":
        ReadEvent(0);
        var heading = Regex.Match(prompt, @"^- ## (.+?) \(markdown\)", RegexOptions.Multiline);
        Require(heading.Success && prompt.Contains("stable AC-1"), "Specification prompt lacks a field or stable AC-1");
        var spec = $"## {heading.Groups[1].Value}\nWrite a greeting.\n\n" + (title != "Risky greeting" || retry ? criteria : "");
        if (title == "Fast UX enterprise greeting")
        {
            var proposal = File.ReadAllText(Path.Combine(job, "ux-proposal.md"));
            Require(proposal.StartsWith("Hello.") && proposal.Contains("revised.png")
                && File.Exists(Path.Combine(job, "previews", "revised.png"))
                && File.Exists(Path.Combine(job, "ux-brief.md")), "Missing approved design after handoff");
            spec = spec.Replace("Write a greeting.", "Use the approved mockup revised.png.");
        }
        if (title == "Fast enterprise greeting" && PreviousOutcome("critic") == "CHANGES")
            spec = spec.Replace("I see Hello.", "I see Hello and the final character must be a period.");
        File.WriteAllText(Path.Combine(job, "spec.md"), spec);
        Outcome(title.StartsWith("Fast", StringComparison.Ordinal) || title.StartsWith("Docs only", StringComparison.Ordinal) ? "READY_TO_BUILD" : "OWNER_APPROVAL_REQUIRED");
        report = "The specification is ready.\n\n" + spec;
        break;
    case "critic":
        Require(File.ReadAllText(Path.Combine(job, "spec.md")).Contains("AC-1"), "Missing specification");
        Outcome(title == "Fast enterprise greeting" && PreviousOutcome("critic") == null ? "CHANGES" : "PASS");
        report = "Check that the greeting ends with a period.";
        break;
    case "researcher":
        report = "The greeting screen should use the existing typography.";
        File.WriteAllText(Path.Combine(job, "ux-brief.md"), report);
        break;
    case "designer":
        Require(File.Exists(Path.Combine(job, "ux-brief.md")), "Missing design brief");
        var revised = PreviousOutcome("presenter") == "READY";
        if (revised) Require(OwnerSays("Use a full stop."), "Lost preview feedback");
        var previews = Path.Combine(job, "previews");
        Directory.CreateDirectory(previews);
        var mockup = revised ? "revised" : "after";
        foreach (var name in revised ? new[] { mockup } : new[] { "before", mockup })
            File.WriteAllBytes(Path.Combine(previews, name + ".png"), Convert.FromBase64String(
                "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
        report = (revised ? "Hello." : "Hello") + $"\n![Before](previews/before.png)\n![Proposal](previews/{mockup}.png)";
        File.WriteAllText(Path.Combine(job, "ux-proposal.md"), report);
        break;
    case "visual":
    case "journey":
        Require(File.Exists(Path.Combine(job, "ux-proposal.md")), "Missing proposal");
        Outcome("PASS");
        report = "Checked the greeting mockup.";
        break;
    case "presenter":
        File.WriteAllText(Path.Combine(job, "previews", "invalid.png"), "<html>Invalid picture</html>");
        Outcome("READY");
        report = File.ReadAllText(Path.Combine(job, "ux-proposal.md"));
        break;
    case "builder":
        if (title == "Fast enterprise greeting") RequireCorrectedSpec();
        Require(File.ReadAllText(Path.Combine(job, "spec.md")).Contains("Verify: inspection"), "Builder lacks the acceptance criterion");
        if (title == "Fast UX enterprise greeting")
        {
            Require(File.ReadAllText(Path.Combine(job, "spec.md")).Contains("revised.png"), "Lost approved mockup");
            File.WriteAllText("greeting.txt", "Hello.\n");
        }
        else if (title == "Fast enterprise greeting" && PreviousOutcome("acceptance") == "CHANGES")
            File.WriteAllText("greeting.txt", "Hello.\n");
        else if (stagedReview && PreviousOutcome("approver") == "CHANGES")
            File.WriteAllText("greeting.txt", "Hello revised greeting.\n");
        else if (stagedReview && PreviousOutcome("health") == "CHANGES")
            File.WriteAllText("greeting.txt", "Hello reviewed greeting.\n");
        else if (enterprise && PreviousOutcome("code") == "CHANGES")
        {
            Require(prompt.Contains("original baseline and regression test"), "Rework lost the original acceptance rules");
            File.WriteAllText("docs/review.md", "Keep the original greeting test.\n");
        }
        else File.WriteAllText("greeting.txt", $"Hello {title}\n");
        await CommitChangesAsync(job);
        report = "Implemented AC-1.";
        break;
    case "commit":
        await CommitChangesAsync(job);
        report = "Committed changes.";
        break;
    case "checks":
        if (title == "Fast enterprise greeting") RequireCorrectedSpec();
        Outcome(title.StartsWith("Docs only", StringComparison.Ordinal) && prompt.Contains("DOCS_ONLY") ? "DOCS_ONLY" : "PASS");
        report = "GATE: PASS\n\nAll checks passed.";
        if (title == "Risky greeting")
        {
            var revision = await new ProcessRunner().CaptureAsync("git", "rev-parse HEAD", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
            Require(revision.Succeeded, revision.Combined);
            report += $"\nComparison: {new string('a', 40)} {revision.Output.Trim()} lines=1/2 cycles=?/?";
        }
        break;
    case "pr-create":
        report = stagedReview ? "PR #42.\nMilestone: pr.created https://example.invalid/team/project/pull/42 2026-01-15T10:00:00Z"
            : "Pull request ready.";
        break;
    case "merge":
        {
            var runner = new ProcessRunner();
            var common = await runner.CaptureAsync("git", "rev-parse --git-common-dir", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
            Require(common.Succeeded, common.Combined);
            var repoDir = Path.GetDirectoryName(Path.GetFullPath(common.Output.Trim(), Environment.CurrentDirectory))!;
            var branch = await runner.CaptureAsync("git", "rev-parse --abbrev-ref HEAD", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
            Require(branch.Succeeded, branch.Combined);
            var merged = await runner.CaptureAsync("git", $"merge --no-ff {branch.Output.Trim()} -m \"Merge {branch.Output.Trim()}\"", repoDir, cancellationToken: CancellationToken.None);
            Require(merged.Succeeded, merged.Combined);
            Outcome("MERGED");
            report = stagedReview ? "Merged.\nMilestone: pr.merged https://example.invalid/team/project/pull/42 2026-01-15T11:00:00Z"
                : "Merged.";
            break;
        }
    case "acceptance":
        if (title == "Fast enterprise greeting")
        {
            RequireCorrectedSpec();
            if (File.ReadAllText("greeting.txt") != "Hello.\n")
            {
                Outcome("CHANGES");
                report = "AC-1 failed. The greeting must read Hello. including the final period.";
                break;
            }
        }
        Outcome("PASS");
        report = "| AC | Result | Evidence |\n| --- | --- | --- |\n| AC-1 | verified | greeting.txt contains Hello. |\n";
        break;
    case "health" when enterprise && (title.StartsWith("Text", StringComparison.Ordinal) || title.StartsWith("Docs only", StringComparison.Ordinal)):
        Require(prompt.Contains("CHANGES:") && prompt.Contains("PASS:"), "Missing health decision");
        Outcome("PASS");
        report = "## Summary\\nScripted whole-repository check.";
        break;
    case "docs":
        // Real CLIs emit UTF-8 bytes even when their Windows parent has a legacy console code page.
        Console.OpenStandardOutput().Write("""{"type":"item.completed","item":{"type":"agent_message","text":"Läser sökvägen 東京 🚀"}}"""u8);
        Console.OpenStandardOutput().Write("\n"u8);
        Console.OpenStandardError().Write("Kontrollerar ändringen 🧪\n"u8);
        Directory.CreateDirectory("docs");
        File.WriteAllText("docs/greeting.md", "# Greeting\n\nWhat greeting.txt says and when it changes.\n");
        var updated = await CommitChangesAsync(job);
        // A custom board can give the same member a single automatic exit.
        if (prompt.Contains("\nUPDATED: ") && prompt.Contains("\nUNCHANGED: "))
            Outcome(updated ? "UPDATED" : "UNCHANGED");
        report = "## Summary\n- The greeting is documented.\n";
        break;
    case "approver":
        if (stagedReview && File.ReadAllText("greeting.txt").Trim() != "Hello revised greeting.")
        {
            Outcome("CHANGES");
            report = "PR #42 needs a revised greeting.\nMilestone: pr.human https://example.invalid/team/project/pull/42 ?\nMilestone: pr.changes https://example.invalid/team/project/pull/42 ?";
            break;
        }
        Outcome("APPROVED");
        report = "Approved." + (prompt.Contains("Record the approval decision.") ? "\n\n## Approval summary\nReady to merge." : "");
        break;
    case "reader":
        File.WriteAllText("stray.txt", "stray");
        if (prompt.Contains("did not deliver")) Outcome("go\n");
        report = "Read.";
        break;
    case "maker":
        File.WriteAllText("made.txt", "made\n");
        report = "Made.";
        break;
    case "probe":
        {
            var runner = new ProcessRunner();
            var branch = await runner.CaptureAsync("git", "rev-parse --abbrev-ref HEAD", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
            var verify = await runner.CaptureAsync("git", $"rev-parse --verify {branch.Output.Trim()}", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
            Outcome(verify.Succeeded ? "GREEN" : "RED");
            var reference = Environment.GetEnvironmentVariable("KUGG_REF") ?? "";
            report = $"exited with {(verify.Succeeded ? 0 : 1)}\ncame-from {reference}";
            break;
        }
    case "broken":
        {
            var runner = new ProcessRunner();
            var verify = await runner.CaptureAsync("git", "rev-parse --verify refs/heads/no-such-branch", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
            Outcome(verify.Succeeded ? "GREEN" : "RED");
            report = $"exited with {(verify.Succeeded ? 0 : 1)}";
            break;
        }
    case "looper":
        report = "Again.";
        break;
    case "circler":
        for (var i = 0; i < 40; i++)
            Console.WriteLine("""{"type":"item.started","item":{"id":"i","type":"command_execution","command":"dotnet test"}}""");
        goto case "slow";
    case "slow":
        await Task.Delay(TimeSpan.FromMinutes(2));
        report = "Finished too late.";
        break;
    case "asker":
        if (prompt.Contains("The owner has answered"))
            report = $"Painted it {File.ReadAllText(Directory.GetFiles(job, "response-*.md").Single())}.";
        else
        {
            Outcome("ask");
            report = "Which colour should it be?";
        }
        break;
    case "signal-reader":
        var hold = Path.Combine(Environment.GetEnvironmentVariable("KUGG_FACTORY_HOME")!, "hold-signals");
        // The workflow test deletes the marker in finally, after inspecting all three live cards.
        for (var i = 0; File.Exists(hold); i++)
        {
            ReadEvent(i);
            await Task.Delay(500);
        }
        report = "Read the feature.";
        break;
    case "map-reader":
        ReadEvent(1);
        Console.WriteLine("""{"type":"item.completed","item":{"id":"read-1","type":"mcp_tool_call","status":"completed"}}""");
        ReadEvent(2);
        Console.WriteLine("""{"type":"item.completed","item":{"type":"file_change","changes":[{"path":"docs/README.md"}]}}""");
        Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":88,"cached_input_tokens":50,"output_tokens":12}}""");
        report = "Mapped the greeting.";
        break;
    case "placement-agent":
        {
            var common = await new ProcessRunner().CaptureAsync("git", "rev-parse --path-format=absolute --git-common-dir",
                Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
            Require(common.Succeeded, common.Combined);
            File.WriteAllText(Path.Combine(visit, "placement.json"), JsonSerializer.Serialize(new { job, git = common.Output.Trim() }));
            goto case "handoff-agent";
        }
    case "handoff-agent":
        report = $"Read card: {title}. Completed {Path.GetFileName(visit)}.";
        break;
    case "worker" when title.StartsWith("{\"since\"", StringComparison.Ordinal):
        var sample = JsonSerializer.Deserialize<JsonElement>(title).GetProperty("cards")[0];
        Require(sample.GetProperty("totalTokens").GetInt64() == 100 && sample.GetProperty("verifiedDelivery").GetBoolean(), "Missing measured delivery");
        var observed = sample.GetProperty("latestAttempts")[0].GetProperty("observed");
        var repeated = observed.GetProperty("repeatedBeforeFirstWrite").GetInt32();
        report = $"Scripted example · {sample.GetProperty("board")} #{sample.GetProperty("number")}\n\nContext · {repeated} repeated project file before the first write.\n\nCheck whether the two reads cover different ranges. Compare similar cards before changing the instructions.";
        break;
    case "worker":
        report = $"Completed {title}.";
        break;
    case "first":
        Require(!File.Exists(output) && Argument("--model") == "inherited", "Unexpected first run or model");
        report = "First report.";
        break;
    case "second":
        Require(File.ReadAllText(Path.Combine(visit, "first.md")) == "First report." &&
            prompt.Contains("Earlier in this step") && prompt.Contains("first.md"), "Missing sequential handoff");
        if (Argument("--model") == "unavailable")
        {
            Console.WriteLine("unknown model");
            return 1;
        }
        Require(Argument("--model") == "available", "Unexpected fallback model");
        var attempt = Path.Combine(visit, "attempt");
        if (!File.Exists(attempt))
        {
            File.WriteAllText(attempt, "");
            return 1;
        }
        report = "Second report.";
        break;
    default:
        string[] reviewers = enterprise ? ["security", "code", "test", "observability", "health"] :
            ["security", "code", "test", "observability", "health", "accessibility"];
        Require(reviewers.Contains(role), $"Unexpected test agent {role}");
        File.WriteAllText(Path.Combine(visit, role + ".started"), "");
        await WaitUntilAsync(() => reviewers.All(r => File.Exists(Path.Combine(visit, r + ".started"))), 20);
        var correction = role == "code" && title == "Missing enterprise greeting" && !File.Exists("docs/review.md");
        var healthRepair = role == "health" && stagedReview && File.ReadAllText("greeting.txt").Trim() == $"Hello {title}";
        Outcome(correction || healthRepair ? "CHANGES" : "PASS");
        report = healthRepair ? "## Summary\n🟡 **Code Health 8.5/10** · Correct the greeting."
            : role == "health" ? "## Summary\n🟢 **Code Health 10.0/10** · No confirmed findings."
            : correction ? "Document the regression test." : "Reviewed.";
        break;
}
File.WriteAllText(output, report);
return 0;

void RequireCorrectedSpec() =>
    Require(File.ReadAllText(Path.Combine(job, "spec.md")).Contains("final character must be a period"), "Correction lost");

string? PreviousOutcome(string member)
{
    var current = int.Parse(Path.GetFileName(visit)["visit-".Length..], CultureInfo.InvariantCulture);
    for (var index = current - 1; index > 0; index--)
    {
        var folder = Path.Combine(job, $"visit-{index}");
        var file = Path.Combine(folder, member + ".receipt.json");
        if (!File.Exists(file)) continue;
        Require(prompt.Contains(folder.Replace('\\', '/')), $"Missing previous visit for {member}");
        using var receipt = JsonDocument.Parse(File.ReadAllText(file));
        Require(receipt.RootElement.GetProperty("Id").GetString() == member, $"Wrong receipt for {member}");
        return receipt.RootElement.GetProperty("Outcome").GetString();
    }
    return null;
}

static void ReadEvent(int offset) => Console.WriteLine(JsonSerializer.Serialize(new
{
    type = "item.started",
    item = new { id = "read-" + offset, type = "mcp_tool_call", server = "workspace", tool = "read", arguments = new { path = "feature.md", offset } }
}));

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static async Task<bool> CommitChangesAsync(string job)
{
    var runner = new ProcessRunner();
    var status = await runner.CaptureAsync("git", "status --porcelain", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
    Require(status.Succeeded, status.Combined);
    if (string.IsNullOrWhiteSpace(status.Output)) return false;
    var add = await runner.CaptureAsync("git", "add -A", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
    Require(add.Succeeded, add.Combined);
    var commit = await runner.CaptureAsync("git", $"commit -m \"workspace({Path.GetFileName(job)}): changes\"", Environment.CurrentDirectory, cancellationToken: CancellationToken.None);
    Require(commit.Succeeded, commit.Combined);
    return true;
}

static async Task WaitUntilAsync(Func<bool> ready, int seconds)
{
    var timer = Stopwatch.StartNew();
    while (!ready())
    {
        if (timer.Elapsed.TotalSeconds > seconds) throw new TimeoutException("Timed out waiting in the test agent");
        await Task.Delay(100);
    }
}

