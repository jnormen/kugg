using System.Net;
using Microsoft.Playwright;
using Xunit;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests.Infrastructure.Hosting;

public sealed class LiveSignalsTests(BrowserFixture browser)
{
    [Theory]
    [InlineData(390, false)]
    [InlineData(1440, true)]
    public async Task CardTypeYieldsToWaitStateAndSilentRunnersRecoverWithoutReload(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.GotoAsync("/demo#view-signals");
        var active = page.Locator(".signal-roster button");
        var waiting = page.Locator(".signal-alerts button");
        var status = page.Locator(".signal-controls [role=status]");
        await Expect(active.First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
                const board = data.repos[0]
                const fresh = new Date(now()).toISOString()
                const lease = {leaseId:'held', step:'build', lastContact:fresh, expires:new Date(now()+600000).toISOString()}
                const card = (id, fields={}, live=true) => ({live,job:{
                    id, title:id+' card', type:'story', stage:'build', steps:[], running:{}, events:[], ...fields
                }})
                const pr = {observationStep:'build', status:'active'}
                board.jobs = [
                    ...['task','story','issue','bug'].map(type=>card(type,{type})),
                    card('worker',{assignment:lease}),
                    card('queue',{assignment:{step:'build'}}),
                    card('claim',{awaitingTakeover:true},false),
                    card('answer',{stage:'needs-human',workflow:{pausedAt:'build'}},false),
                    card('review',{pullRequest:pr},false),
                    card('decision',{pullRequest:{...pr,requiresHuman:true}},false),
                    card('error',{stage:'failed',failedAt:'build'},false),
                    card('paused',{events:[{text:'Stopped by the owner'}]},false),
                    card('interrupted',{},false),
                    card('closed',{stage:'custom-end',ended:fresh}),
                    card('merged',{stage:'merged'}),card('done',{stage:'done'}),card('rejected',{stage:'rejected'})
                ]
                renderMonitor(visible())
            }
            """);
        await Expect(active).ToHaveCountAsync(5);
        await Expect(waiting).ToHaveCountAsync(8);
        await Expect(status).ToContainTextAsync("2 need you");
        await Expect(status).ToContainTextAsync("1 interrupted");
        await Expect(status).ToContainTextAsync("1 stopped");
        await Expect(status).ToContainTextAsync("1 waiting for PR");
        await Expect(page.Locator(".signal-card[data-job=closed]")).ToHaveCountAsync(0);
        async Task CheckTone(string id, string tone)
        {
            var button = page.Locator($".signal-card[data-job='{id}']");
            await Expect(button).ToBeVisibleAsync();
            Assert.Equal($"var(--{tone})", await button.EvaluateAsync<string>("el=>el.style.getPropertyValue('--signal-tone')"));
        }
        foreach (var type in new[] { "bug", "task", "issue", "story" }) await CheckTone(type, "t-" + type);
        await CheckTone("claim", "warn");
        await CheckTone("answer", "attn");
        await CheckTone("decision", "attn");
        var counter = status.Locator("span").Filter(new() { HasText = "2 need you" });
        Assert.Equal("var(--attn)", await counter.EvaluateAsync<string>("el=>el.style.getPropertyValue('--signal-tone')"));
        await CheckTone("error", "stop");
        await CheckTone("queue", "signal-runner");
        await CheckTone("worker", "t-story");

        // No incoming snapshot while the runner is silent. Advance the dashboard's clock.
        await page.EvaluateAsync("clockSkew -= 31000; tick()");
        await Expect(active).ToHaveCountAsync(4);
        await Expect(status).ToContainTextAsync("1 no contact");
        await CheckTone("worker", "signal-contact");
        await BrowserLayout.CheckAsync(page, "simultaneous Signals states");
        await page.EvaluateAsync("""
            () => {
                const job = data.repos[0].jobs.find(e=>e.job.id==='worker').job
                job.assignment.lastContact = new Date(now()).toISOString()
                job.type = 'task'
                renderMonitor(visible())
            }
            """);
        await Expect(status).Not.ToContainTextAsync("no contact");
        await CheckTone("worker", "t-task");
        await page.EvaluateAsync("""
            () => {
                for(const {job} of data.repos[0].jobs){
                    job.ended = new Date(now()).toISOString()
                    job.stage = 'done'
                }
                renderMonitor(visible())
            }
            """);
        await Expect(status).ToHaveTextAsync("No cards running");
        await Expect(page.Locator(".signal-card")).ToHaveCountAsync(0);
        await Expect(page.Locator(".signal-stage li").First).ToBeAttachedAsync();
    }

    [Theory]
    [InlineData(false, "Intake")]
    [InlineData(true, "orchard action")]
    public async Task UnclaimedCardsPulseToTheirEntryStepUntilTaken(bool reduced, string stepName)
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        var board = workspace.Source;
        if (reduced)
        {
            await workspace.TransferBoardAsync("orchard", "done", "Finish?");
            board = await workspace.BoardAsync("orchard");
        }
        foreach (var title in new[] { "Pick pears", "Pick apples" })
            Assert.Equal(HttpStatusCode.Accepted, (await workspace.StartAsync(board.Id, title, tool: null, model: null)).Status);

        await using var context = await browser.NewContextAsync(reduced ? 390 : 1440, dark: !reduced);
        var page = await context.NewPageAsync();
        await page.EmulateMediaAsync(new() { ReducedMotion = reduced ? ReducedMotion.Reduce : ReducedMotion.NoPreference });
        await page.GotoAsync(workspace.Url + "/?workspace=demo-workspace#view-signals");
        var status = page.Locator(".signal-controls [role=status]");
        await Expect(status).ToHaveTextAsync("2 waiting for CLI");
        await Expect(status).ToHaveAttributeAsync("data-alert", "warn");
        await Expect(status).ToHaveAttributeAsync("data-live", "false");
        await Expect(page.Locator(".signal-roster button, .signal-events li")).ToHaveCountAsync(0);
        var cards = page.Locator(".signal-alerts button");
        await Expect(cards).ToHaveCountAsync(2);
        await Expect(cards.First).ToContainTextAsync("Waiting for CLI · " + stepName);
        await Expect(page.Locator(".signal-stage li").Filter(new() { HasText = "Step · " + stepName }).First).ToBeAttachedAsync();
        await BrowserLayout.CheckAsync(page, "waiting for CLI in Signals");

        // Sample the two hops outside the overlap between the first tail and the second head.
        // A shared path has two warning segments and no return towards the board.
        var frames = await page.EvaluateAsync<int[][]>("""
            () => {
                const canvas = document.querySelector('.signal-stage'), ctx = canvas.getContext('2d')
                const fit = document.querySelector('.signal-camera [data-zoom=fit]')
                canvas.style.setProperty('--warn', '#b58621')
                const {stroke, fill, moveTo, beginPath} = ctx
                let line, wires, lights, time = performance.now() + 10000
                ctx.beginPath = function() { line=false; return beginPath.call(this) }
                ctx.moveTo = function(...args) { line=true; return moveTo.apply(this,args) }
                ctx.stroke = function(...args) {
                    if (line && this.lineWidth === 2 && this.strokeStyle === '#b58621') wires++
                    return stroke.apply(this,args)
                }
                ctx.fill = function(...args) {
                    if (this.shadowBlur > 0 && this.fillStyle === '#b58621') lights++
                    return fill.apply(this,args)
                }
                performance.now = () => time
                const sample = delta => { time+=delta; wires=lights=0; fit.click(); return [wires,lights] }
                try {
                    sample(0)
                    const first = sample(150), second = sample(800), quiet = sample(730)
                    renderMonitor(visible())
                    sample(2000)
                    const again = sample(150)
                    const entries = visible()
                    for (const {job} of entries) job.awaitingTakeover = false
                    renderMonitor(entries.map(e=>({...e,live:true})))
                    return [first,second,quiet,again,sample(50)]
                } finally {
                    Object.assign(ctx,{stroke,fill,moveTo,beginPath})
                    delete performance.now
                    canvas.style.removeProperty('--warn')
                    for (const {job} of visible()) job.awaitingTakeover = true
                    renderMonitor(visible())
                }
            }
            """);
        foreach (var index in new[] { 0, 1, 3 }) Assert.Equal(new[] { 2, reduced ? 0 : 1 }, frames[index]);
        Assert.Equal(new[] { 2, 0 }, frames[2]);
        Assert.Equal(new[] { 0, 0 }, frames[4]);
        await cards.Filter(new() { HasText = "Pick pears" }).ClickAsync();
        await Expect(page.Locator("#d-title")).ToContainTextAsync("Pick pears");
        await Expect(page.Locator("#d-doc [data-copy-cli]")).ToBeVisibleAsync();
    }

    [Fact]
    public async Task SignalsKeepCollidingCardAndMemberIdsDistinctAcrossLiveBoards()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        string[] boards = ["signal-east", "signal-west"];
        var hold = Path.Combine(workspace.Home, "hold-signals");
        File.WriteAllText(hold, "");
        try
        {
            foreach (var board in boards)
            {
                var folder = await workspace.TransferBoardAsync(board, "done", "Finish?");
                foreach (var skill in new[] { "signal-used", "signal-spare" })
                {
                    var path = Directory.CreateDirectory(Path.Combine(folder, "skills", skill)).FullName;
                    File.WriteAllText(Path.Combine(path, "SKILL.md"), $"# {skill}\n\n[Evidence](evidence.md)\n");
                    File.WriteAllText(Path.Combine(path, "evidence.md"), "Supporting notes.\n");
                }
                File.WriteAllText(Path.Combine(folder, "steps/act.yaml"), """
                    id: act
                    name: Read feature
                    agents:
                      - id: signal-reader
                        skill: code
                        skills: [signal-used]
                    routes:
                      - outcome: completed
                        to: done
                    """ + "\n");
                var id = (await workspace.BoardAsync(board)).Id;
                string[] titles = board == "signal-east" ? ["Signal check", "Second signal check"] : ["Signal check"];
                foreach (var title in titles)
                {
                    Assert.Equal(HttpStatusCode.Accepted, (await workspace.StartAsync(id, title)).Status);
                    await WorkflowWorkspace.UntilAsync(async () => (await workspace.BoardAsync(board)).Jobs
                        .Any(e => e.Live && e.Job.Title == title && e.Job.Steps.Count > 0));
                }
            }
            await workspace.CheckUiAsync(browser, "--signals");
        }
        finally { File.Delete(hold); }

        foreach (var board in boards)
            await WorkflowWorkspace.UntilAsync(async () => (await workspace.BoardAsync(board)).Jobs.All(entry => entry.Job.Stage == "done"));
    }
}
