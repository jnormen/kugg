using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Features.Jobs;

/// <summary>What a row or search result says about why a card waits and which item is which.</summary>
public sealed class JobAttentionTests(BrowserFixture browser)
{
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
        await page.Keyboard.PressAsync("Control+k");
        await page.Locator("#quick-query").FillAsync(name);
        await Expect(page.Locator("#quick-list [role=option] small").Filter(new() { HasText = "twin-board" })).ToHaveCountAsync(1);
        var sut = await page.EvaluateAsync<string[]>("""
            name => [...document.querySelectorAll('#quick-list [role=option]')]
              .filter(row => row.querySelector('strong')?.textContent === name)
              .map(row => row.querySelector('small')?.textContent || '')
            """, name);

        // Assert
        Assert.Equal(2, sut.Length);
        Assert.Equal(2, sut.Distinct().Count());
    }

    [Fact]
    public async Task InboxRow_CountsFromTheQuestion_When_APostMergeCheckFailedAndLaterEventsUpdatedTheCard()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-inbox");
        await Expect(page.Locator("#monitor-body .job-row").First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
              const entry=structuredClone(data.repos[0].jobs.find(e => e.job.id === '009-consult-running'))
              const minutesAgo=m => new Date(now()-m*60000).toISOString()
              Object.assign(entry.job, {id:'010-merged-checks-failed', title:'Checks failed on the merged revision', mergeCommit:'d0637b33d8a',
                note:'CI failed after merge. Should the factory open a fix?', updated:minutesAgo(1), running:{},
                events:[{at:minutesAgo(45), text:'Waiting for a response: CI failed after merge. Should the factory open a fix?'},
                        {at:minutesAgo(1), text:'Asked Architect for advice'}]})
              data.repos[0].jobs.push(entry)
              render()
            }
            """);

        // Act
        var sut = page.Locator("#monitor-body .job-row").Filter(new() { HasText = "Checks failed on the merged revision" });

        // Assert
        await Expect(sut.Locator(".jr-when")).ToHaveTextAsync("waiting 45m ago");
        await Expect(sut.GetByRole(Microsoft.Playwright.AriaRole.Button, new() { Name = "Respond" })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task NextAction_NamesTheDecision_When_ARouteDelaysTheCard()
    {
        // Arrange
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-jobs");
        await Expect(page.Locator(".job-list").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string>("""
            () => nextAction({job:{stage:'review', workflow:{notBefore:new Date(now()+300000)},
              events:[{text:'Build: PASS', outcome:'PASS'}, {text:'Review: WAITING', outcome:'WAITING', stepId:'review'}, {text:'Entered review'}]},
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
        await Expect(page.Locator(".job-list").First).ToBeVisibleAsync();

        // Act
        var sut = await page.EvaluateAsync<string>("""
            () => {
              const started=new Date(now()-600000).toISOString(), heard=new Date(now()-120000).toISOString()
              const html=runsTable({id:'001', events:[], steps:[{step:'builder', status:'running', started, lastEventAt:heard}]}, 900)
              const cell=new DOMParser().parseFromString('<table>'+html.slice(html.indexOf('<tbody>'), html.indexOf('</tbody>')+8)+'</table>','text/html').querySelector('[data-title-since]')
              return cell ? cell.dataset.before + cell.dataset.titleSince + cell.dataset.after : ''
            }
            """);

        // Assert
        Assert.StartsWith("active ", sut);
        Assert.EndsWith(" ago", sut);
        Assert.Contains(await page.EvaluateAsync<string>("() => new Date(now()-120000).toISOString().slice(0,15)"), sut);
    }
}
