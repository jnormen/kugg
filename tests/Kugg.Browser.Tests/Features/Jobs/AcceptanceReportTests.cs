using System.Text.Json;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

public sealed class AcceptanceReportTests(BrowserFixture browser)
{
    [Fact]
    public async Task CurrentReviewUsesDeclaredEvidenceAndNeverCarriesGreenAcrossRework()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await Expect(page.Locator(".card[data-job]").First).ToBeVisibleAsync();
        var states = await page.EvaluateAsync<string[]>("""
            () => {
              const sha = 'a'.repeat(40)
              const job = { publishedHead:sha, cardFields:[{visit:1,scenarios:[{id:'AC-1'},{id:'AC-2'}]}] }
              const files = {'visit-2/paint.md':'## Build evidence '+sha+'\n| AC-1 | pass | seen |',
                'visit-3/check.md':'## Review evidence '+sha+'\n| AC-1 | pass | checked |'}
              const summary = () => coverageSummary(reportCoverage(job, files))
              const partial = summary()
              files['visit-3/check.md'] += '\n| AC-2 | pass | sound |'
              const complete = summary()
              job.steps = [{step:'paint',workspaceRun:{visit:2,resultName:'Build notes'}},
                {step:'check',workspaceRun:{visit:3,resultName:'Check notes'}},
                {step:'check',workspaceRun:{visit:4,resultName:'Check notes'}}]
              const interrupted = summary()
              files['visit-4/paint.md'] = files['visit-2/paint.md']
              const rework = summary()
              job.publishedHead = 'b'.repeat(40)
              return [partial,complete,rework,summary(),interrupted]
            }
            """);
        Assert.StartsWith("1 of 2", states[0]);
        Assert.StartsWith("2 of 2", states[1]);
        Assert.StartsWith("0 of 2", states[2]);
        Assert.StartsWith("0 of 2", states[3]);
        Assert.StartsWith("0 of 2", states[4]);
    }

    [Fact]
    public async Task CriteriaAreReadFromTheResultColumnWhereverTheReportPutsIt()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-boards");
        await Expect(page.Locator(".card[data-job]").First).ToBeVisibleAsync();

        // The table the acceptance skill asks for: how each criterion was verified comes before its result.
        var read = await page.EvaluateAsync<JsonElement>("""
            () => {
              const skill = acceptanceCoverage([
                '## Verdict: PASS', '',
                '| AC | Verified by | Result | Notes |', '| --- | --- | --- | --- |',
                '| AC-1 | `grep -c heron pond.md | wc -l` | pass | One match. |',
                '| AC-2 | Inspection of `pond.md` | fail | The heading is missing. |',
                '| **AC-3** | `otter.test` | **passed** | |'].join('\n'))
              const short = acceptanceCoverage('| AC | Result | Evidence |\n| --- | --- | --- |\n| AC-1 | verified | Seen. |\n| AC-2 | not covered | No test. |')
              const bare = acceptanceCoverage('| AC-1 | met | Seen. |')
              const flat = o => Object.entries(o.criteria).map(([id, c]) => [id, c.covered, c.evidence])
              return { skill: flat(skill), complete: skill.complete, short: flat(short), bare: flat(bare), none: acceptanceCoverage('No table here.') }
            }
            """);
        var plain = new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        string Text(string name) => JsonSerializer.Serialize(read.GetProperty(name), plain);
        Assert.Equal("""[["AC-1",true,"`grep -c heron pond.md | wc -l` — One match."],["AC-2",false,"Inspection of `pond.md` — The heading is missing."],["AC-3",true,"`otter.test`"]]""",
            Text("skill"));
        Assert.False(read.GetProperty("complete").GetBoolean());
        Assert.Equal("""[["AC-1",true,"Seen."],["AC-2",false,"No test."]]""", Text("short"));
        Assert.Equal("""[["AC-1",true,"Seen."]]""", Text("bare"));
        Assert.Equal(JsonValueKind.Null, read.GetProperty("none").ValueKind);
    }
}
