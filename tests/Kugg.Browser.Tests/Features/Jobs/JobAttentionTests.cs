using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

/// <summary>What a row or search result says about why a card waits and which item is which.</summary>
public sealed class JobAttentionTests(BrowserFixture browser)
{
    [Fact]
    public async Task RunsKeepRequestsSeparateFromModelAndEffortReports()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row:not(.sk-row)").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string[]>("""
            () => {
              const step = {step:'audit', started:'2026-01-02T10:00:00Z', ended:'2026-01-02T10:01:00Z', status:'done', tool:'codex', modelSource:'step', requestedModel:'automatic', requestedEffort:'high'}
              const host = document.createElement('div')
              host.innerHTML = runsTable({id:'001',created:step.started,events:[],steps:[
                {...step,models:['example'],reportedEffort:'high'}, step,
                {...step,models:['example'],reportedEffort:'medium'},
                {...step,modelSource:'member',requestedEffort:null,reportedEffort:'high'}
              ]}, 900)
              return [...host.querySelectorAll('table.runs tbody tr:not(.total)')].map(tr=>tr.cells[1].textContent)
            }
            """);

        // Assert
        Assert.Contains("example", sut[0]);
        Assert.Contains("Automatic from step", sut[0]);
        Assert.Contains("High · confirmed", sut[0]);
        Assert.Contains("Model not reported", sut[1]);
        Assert.Contains("requested High", sut[1]);
        Assert.DoesNotContain("confirmed", sut[1]);
        Assert.Contains("Medium · requested High", sut[2]);
        Assert.Contains("Automatic from agent", sut[3]);
        Assert.Contains("High · inherited", sut[3]);
    }

    [Fact]
    public async Task QuickAccess_TellsBoardsApart_When_TwoBoardsShareAName()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/?workspace=demo-workspace#view-overview");
        await Expect(page.Locator("#composer")).ToBeVisibleAsync();
        await page.WaitForFunctionAsync("() => data.repos.some(r => r.workspaceId)");
        var name = await page.EvaluateAsync<string>("""
            () => {
              const board=data.repos.find(r => r.workspaceId)
              const twin={...board, id:board.id+'-twin', workspaceId:'twin-board', jobs:[]}
              data.repos.push(twin)
              render()
              return twin.workspaceName || twin.name
            }
            """);

        // Act
        await page.Locator("#quick-open").ClickAsync();
        await page.Locator("#quick-query").FillAsync(name);
        await Expect(page.Locator("#quick-list [role=option] small").Filter(new() { HasText = "twin-board" })).ToHaveCountAsync(1);
        var sut = await page.EvaluateAsync<string[]>("""
            name => [...document.querySelectorAll('#quick-list [role=option]')]
              .filter(row => row.querySelector('strong')?.textContent === name)
              .map(row => row.querySelector('small')?.textContent || '')
            """, name);
        var original = await page.EvaluateAsync<string>("() => data.repos.find(r => r.workspaceId).workspaceId");

        // Assert
        Assert.Equal(2, sut.Length);
        Assert.Contains(sut, detail => detail.Contains(original));
        Assert.Contains(sut, detail => detail.Contains("twin-board"));
    }

    [Fact]
    public async Task InboxRow_CountsFromTheQuestion_When_APostMergeCheckFailedAndLaterEventsUpdatedTheCard()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-inbox");
        await Expect(page.Locator("#monitor-body .job-row:not(.sk-row)").First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
              const entry=structuredClone(data.repos[0].jobs.find(e => e.job.id === '009-consult-running'))
              const minutesAgo=m => new Date(now()-m*60000).toISOString()
              Object.assign(entry.job, {id:'010-merged-checks-failed', title:'Checks failed on the merged revision', mergeCommit:'d0637b33d8a',
                note:'CI failed after merge. Should the factory open a fix?', updated:minutesAgo(1), running:{},
                events:[{at:minutesAgo(45), asksOwner:true, text:'Waiting for a response: CI failed after merge. Should the factory open a fix?'},
                        {at:minutesAgo(1), text:'Asked Architect for advice'}]})
              data.repos[0].jobs.push(entry)
              render()
            }
            """);

        // Act
        var sut = page.Locator("#monitor-body .job-row").Filter(new() { HasText = "Checks failed on the merged revision" });

        // Assert
        await Expect(sut.Locator(".jr-when")).ToHaveTextAsync("asked 45m ago");
        await Expect(sut.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Respond" })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task NextAction_NamesTheDecision_When_ARouteDelaysTheCard()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row:not(.sk-row)").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string>("""
            () => nextAction({job:{stage:'review', workflow:{notBefore:new Date(now()+300000)},
              events:[{text:'Build: PASS', outcome:'PASS'}, {text:'Review: WAITING', outcome:'WAITING', stepId:'review'}, {text:'Entered review', delayed:true}, {text:'Architect: ADVICE', outcome:'ADVICE'}]},
              repo:{}, live:true})
            """);

        // Assert
        Assert.StartsWith("Scheduled for ", sut);
        Assert.EndsWith(" after Review: WAITING", sut);
    }

    [Fact]
    public async Task RunsTable_ShowsTheLastAgentEvent_When_ARunIsStillGoing()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row:not(.sk-row)").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string[]>("""
            () => {
              const started=new Date(now()-600000).toISOString(), heard=new Date(now()-120000).toISOString()
              const cell=RunningCell({step:'builder', status:'running', started, lastEventAt:heard})
              return [heard, cell?.dataset.titleSince ?? '', cell?.dataset.before ?? '']
            }
            """.Replace("RunningCell", RunningCell));

        // Assert
        Assert.Equal(sut[0], sut[1]);
        Assert.Equal("active ", sut[2]);
    }

    [Fact]
    public async Task RunsTable_SaysNoActivityYet_When_ARunningAgentHasNotReported()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-row:not(.sk-row)").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string>("""
            () => {
              const cell=RunningCell({step:'builder', status:'running', started:new Date(now()-600000).toISOString()})
              return cell?.hasAttribute('data-title-since') ? 'claims activity' : cell?.title ?? ''
            }
            """.Replace("RunningCell", RunningCell));

        // Assert
        Assert.Equal("No agent activity yet", sut);
    }

    private const string RunningCell = """
        (step => {
          const html=runsTable({id:'001', events:[], steps:[step]}, 900)
          const body=html.slice(html.indexOf('<tbody>'), html.indexOf('</tbody>')+8)
          const row=new DOMParser().parseFromString('<table>'+body+'</table>','text/html').querySelector('tbody tr')
          return [...row.cells].find(c => c.hasAttribute('data-title-since') || c.title === 'No agent activity yet')
        })
        """;
}
