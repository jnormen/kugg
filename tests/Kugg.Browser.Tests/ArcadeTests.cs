using System.Net;
using Kugg.Browser.Tests.Infrastructure.Hosting;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

public sealed class ArcadeTests(BrowserFixture browser)
{
    [Theory, ClassData<DashboardConfigurations>]
    public async Task GameKeepsLongJobsClearOfThePlayfield(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync("/demo#view-boards");
        await Expect(page.Locator(".card[data-job]").First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
              const repo = data.repos.find(r => r.jobs.some(e => e.live))
              const active = repo.jobs.find(e => e.live)
              repo.jobs = Array.from({length: 24}, (_, i) => {
                const entry = structuredClone(active)
                Object.assign(entry.job, {id: i+'-busy', title: 'Unbroken'.repeat(60),
                  created: '2021-01-01T00:00:00Z', awaitingTakeover: i % 2 === 0})
                return entry
              })
              render()
            }
            """);
        await page.Locator("#arcade").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Arcade" }).Locator("#star-jobs button")).ToHaveCountAsync(24);
        await CheckJobRowsAsync(page);
        await BrowserLayout.CheckAsync(page, "game covers and active jobs");
        await page.Locator("[data-game=star-shift]").ClickAsync();
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Star Shift" });
        await Expect(dialog.Locator("#star-jobs button")).ToHaveCountAsync(24);
        await CheckJobRowsAsync(page);
        await BrowserLayout.CheckAsync(page, "game and active jobs");

        // The first drone moves out of range while a busy runner prepares the tap.
        // Start and fire on the same frame, then run the real game loop through one hit.
        var score = dialog.Locator("#star-score");
        await Expect(score).ToHaveTextAsync("000000");
        await page.Clock.PauseAtAsync(DateTime.UtcNow.AddMinutes(1));
        await dialog.GetByText("Start game").ClickAsync();
        if (width == 390)
            await dialog.GetByRole(AriaRole.Button, new() { Name = "Fire" }).TapAsync();
        else await page.Keyboard.PressAsync("Space");
        await page.Clock.RunForAsync(500);
        await Expect(score).ToHaveTextAsync("000010");
        await BrowserLayout.CheckAsync(page, "game with pause and sound controls");
        await page.Keyboard.PressAsync("p");
        await Expect(dialog.GetByText("Resume")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(page.Locator("#arcade")).ToBeFocusedAsync();
        await page.Locator("#arcade").ClickAsync();
        await dialog.GetByText("Resume").ClickAsync();
        await Expect(score).ToHaveTextAsync("000010");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Close game" }).ClickAsync();
        await Expect(dialog).ToBeHiddenAsync();
        await Expect(page.Locator("#arcade")).ToBeFocusedAsync();
    }

    [Fact]
    public async Task GameSoundStartsOnPlayAndRemembersMuteAcrossVisits()
    {
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        // Tap the real Web Audio output so the test also detects a silent or disconnected graph.
        await page.AddInitScriptAsync("""
            window.outputs = []
            const connect = AudioNode.prototype.connect
            AudioNode.prototype.connect = function (target, ...args) {
              if (target === this.context.destination) {
                let meter = outputs.find(m => m.context === this.context)
                if (!meter) {
                  meter = this.context.createAnalyser()
                  outputs.push(meter)
                }
                connect.call(this, meter)
              }
              return connect.call(this, target, ...args)
            }
            window.hasSignal = () => {
              const meter = outputs.at(-1)
              if (!meter || meter.context.state !== 'running') return false
              const samples = new Float32Array(meter.fftSize)
              meter.getFloatTimeDomainData(samples)
              return samples.some(v => Math.abs(v) > 0.001)
            }
            """);
        await page.GotoAsync("/demo#view-boards");
        var open = page.Locator("#arcade");
        var sound = page.GetByRole(AriaRole.Button, new() { Name = "Game sound" });
        var resume = page.GetByRole(AriaRole.Button, new() { Name = "Resume", Exact = true });
        await open.ClickAsync();
        await Expect(sound).ToHaveAttributeAsync("aria-pressed", "true");
        Assert.Equal(0, await page.EvaluateAsync<int>("outputs.length"));
        await page.Locator("[data-game=star-shift]").ClickAsync();
        Assert.Equal(0, await page.EvaluateAsync<int>("outputs.length"));
        await page.Locator("#star-play").ClickAsync();
        await page.Keyboard.DownAsync("Space");
        await page.WaitForFunctionAsync("() => hasSignal()");
        await page.Keyboard.UpAsync("Space");
        await page.Keyboard.PressAsync("m");
        await Expect(sound).ToHaveAttributeAsync("aria-pressed", "false");
        await page.WaitForFunctionAsync("() => outputs[0].context.state === 'closed'");
        await page.Keyboard.PressAsync("Escape");
        await Expect(sound).ToBeHiddenAsync();
        await open.ClickAsync();
        await Expect(sound).ToHaveAttributeAsync("aria-pressed", "false");
        await resume.ClickAsync();
        await page.Keyboard.PressAsync("Space");
        await Expect(page.Locator("#star-pause")).ToBeVisibleAsync();
        Assert.Equal(1, await page.EvaluateAsync<int>("outputs.length"));
        await sound.ClickAsync();
        await Expect(sound).ToHaveAttributeAsync("aria-pressed", "true");
        await Expect(page.Locator("#star-shift .star-field canvas")).ToBeFocusedAsync();
        await page.Keyboard.DownAsync("Space");
        await page.WaitForFunctionAsync("() => hasSignal()");
        await page.Keyboard.UpAsync("Space");
        await page.Keyboard.PressAsync("p");
        await page.WaitForFunctionAsync("() => outputs.at(-1).context.state === 'closed'");
        await resume.ClickAsync();
        await page.WaitForFunctionAsync("() => outputs.at(-1).context.state === 'running'");
        await page.Keyboard.PressAsync("Escape");
        await page.WaitForFunctionAsync("() => outputs.every(m => m.context.state === 'closed')");
    }

    [Theory]
    [InlineData(390, true, false)]
    [InlineData(1440, false, true)]
    public async Task OnlyQuestionsAndNewRejectionsDrawAttention(int width, bool dark, bool reduced)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.EmulateMediaAsync(new() { ReducedMotion = reduced ? ReducedMotion.Reduce : ReducedMotion.NoPreference });
        await page.GotoAsync("/demo#view-boards");
        await Expect(page.Locator(".card.asks").First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
              clearTimeout(pollTimer)
              const repo = data.repos.find(r => r.jobs.some(e => e.job.stage === 'needs-human'))
              const waiting = repo.jobs.find(e => e.job.stage === 'needs-human')
              const stopped = structuredClone(waiting)
              Object.assign(stopped.job, {id:'002-export', title:'Check the export', stage:'stopped'})
              for (const r of data.repos) r.jobs = []
              repo.jobs = [stopped, waiting]
              render()
            }
            """);
        await page.Locator("#arcade").ClickAsync();
        await page.Locator("[data-game=star-shift]").ClickAsync();
        var rows = page.Locator("#star-jobs button");
        await Expect(rows.First).ToContainTextAsync("Needs you");
        await Expect(rows.Last).ToContainTextAsync("Stopped");
        await Expect(rows.First).ToHaveCSSAsync("animation-name", reduced ? "none" : "star-job-pulse");
        if (!reduced) await Expect(rows.First).ToHaveCSSAsync("animation-iteration-count", "infinite");
        await Expect(rows.Last).ToHaveCSSAsync("animation-name", "none");

        await page.EvaluateAsync("""
            () => {
              const job = data.repos.flatMap(r => r.jobs).find(e => e.job.id === '002-export').job
              Object.assign(job, {stage:'rejected', ended:new Date().toISOString()})
              render()
            }
            """);
        await Expect(rows.Last).ToContainTextAsync("Rejected");
        await Expect(rows.Last).ToHaveCSSAsync("animation-name", reduced ? "none" : "star-job-pulse");
        if (!reduced) await Expect(rows.Last).ToHaveCSSAsync("animation-iteration-count", "2");
        Assert.NotEqual(await rows.First.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor"),
            await rows.Last.EvaluateAsync<string>("el => getComputedStyle(el).backgroundColor"));

        // Updating another job redraws the list. A cancellation must neither pulse nor replay the rejection.
        await page.EvaluateAsync("""
            () => {
              const job = data.repos.flatMap(r => r.jobs).find(e => e.job.stage === 'needs-human').job
              Object.assign(job, {stage:'rejected', decision:'cancelled', ended:new Date().toISOString()})
              render()
            }
            """);
        await Expect(rows.First).ToContainTextAsync("Rejected");
        await Expect(rows.Last).ToContainTextAsync("Cancelled");
        await Expect(rows.First).ToHaveCSSAsync("animation-name", "none");
        await Expect(rows.Last).ToHaveCSSAsync("animation-name", "none");
    }

    [Fact]
    public async Task FailedCardWaitingForItsOwnerIsListed()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync("/demo#view-boards");
        await Expect(page.Locator(".card[data-job]").First).ToBeVisibleAsync();
        await page.EvaluateAsync("""
            () => {
              const repo = data.repos.find(r => r.jobs.some(e => e.live))
              const failed = structuredClone(repo.jobs.find(e => e.live)), over = structuredClone(failed)
              Object.assign(failed.job, {id:'7-heron', title:'Heron count', stage:'failed', ended:null})
              Object.assign(over.job, {id:'8-otter', title:'Otter count', stage:'failed', ended:'2021-01-02T00:00:00Z'})
              failed.live = over.live = false
              for (const r of data.repos) r.jobs = []
              repo.jobs = [failed, over]
              render()
            }
            """);
        await page.Locator("#arcade").ClickAsync();
        var rows = page.Locator("#star-jobs button");
        await Expect(rows).ToHaveCountAsync(1);
        await Expect(rows).ToContainTextAsync("Heron count");
        await Expect(rows).ToContainTextAsync("Failed");
        await Expect(page.Locator("#star-count")).ToHaveTextAsync("1");
        await BrowserLayout.CheckAsync(page, "game with a failed card");
    }

    [Fact]
    public async Task BlockedAudioDoesNotPreventPlay()
    {
        await using var context = await browser.NewContextAsync(390);
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync("window.AudioContext = class { constructor() { throw new Error('Audio blocked') } }");
        await page.GotoAsync("/demo#view-boards");
        await page.Locator("#arcade").ClickAsync();
        await page.Locator("[data-game=star-shift]").TapAsync();
        await page.Locator("#star-play").TapAsync();
        await Expect(page.Locator("#star-pause")).ToBeVisibleAsync();
        await Expect(page.Locator("#star-sound")).ToBeDisabledAsync();
        await page.Locator("#star-pause").TapAsync();
        await Expect(page.Locator("#star-play")).ToHaveTextAsync("Resume");
    }

    private static async Task CheckJobRowsAsync(IPage page)
    {
        Assert.True(await page.Locator("#star-jobs").EvaluateAsync<bool>("""
            list => {
              const [first, second] = list.querySelectorAll('button')
              const row = first.getBoundingClientRect()
              const fill = getComputedStyle(first).backgroundColor
              return fill !== 'rgba(0, 0, 0, 0)' && fill !== getComputedStyle(list.closest('.star-panel')).backgroundColor
                && row.bottom < second.getBoundingClientRect().top
                && row.bottom <= list.getBoundingClientRect().bottom + 1
                && list.scrollWidth <= list.clientWidth
            }
            """), "Jobs should be distinct, spaced buttons with a complete first row and no horizontal scrolling.");
    }

    [Fact]
    public async Task JobArrivesAndFinishesWhilePlaying()
    {
        await using var workspace = await WorkflowWorkspace.CreateAsync();
        await workspace.TransferBoardAsync("comet", "done", "Finish?");
        var board = (await workspace.BoardAsync("comet")).Id;
        await using var context = await browser.NewContextAsync();
        var page = await context.NewPageAsync();
        await page.GotoAsync(workspace.Url + "/?board=" + Uri.EscapeDataString(board) + "#view-boards");
        await page.Locator("#arcade").ClickAsync();
        var list = page.Locator("#star-jobs");
        await Expect(list).ToHaveTextAsync("No active jobs");
        await page.Locator("[data-game=star-shift]").ClickAsync();
        await page.Locator("#star-play").ClickAsync();
        var card = await workspace.RunAsync(board, "Chart the stars");
        var row = list.Locator($"button[data-job='{card.Id}']");
        await Expect(row).ToContainTextAsync("Needs you");
        await BrowserLayout.CheckAsync(page, "game with a live card", allSizes: true);
        Assert.Equal(HttpStatusCode.Accepted, await workspace.SubmitAsync(board, card));
        await Expect(row).ToContainTextAsync("Done");
        await row.ClickAsync();
        await Expect(page.Locator("#star-shift")).ToBeHiddenAsync();
        await Expect(page.Locator("#d-title")).ToContainTextAsync("Chart the stars");
    }

    [Theory, ClassData<DashboardConfigurations>]
    public async Task PlayerChoosesAmongThreeGamesAndReturnsToTheCovers(int width, bool dark)
    {
        await using var context = await browser.NewContextAsync(width, dark);
        var page = await context.NewPageAsync();
        await page.AddInitScriptAsync("localStorage.setItem('factory.arcade.prismBreak.best', '120')");
        await page.GotoAsync("/demo#view-boards");
        await Expect(page.Locator(".card[data-job]").First).ToBeVisibleAsync();
        await page.Locator("#arcade").ClickAsync();
        var dialog = page.Locator("#star-shift");
        var covers = dialog.Locator(".star-cover");
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Arcade" })).ToBeVisibleAsync();
        await Expect(covers.Locator("strong")).ToHaveTextAsync(["Star Shift", "Prism Break", "Comet Trail"]);
        await Expect(covers.Nth(1)).ToContainTextAsync("Best 000120");
        await Expect(covers.Nth(0)).ToBeFocusedAsync();
        // Nothing of a game shows before one is chosen, and the job list stays.
        await Expect(dialog.Locator("#star-keys")).ToBeHiddenAsync();
        await Expect(dialog.Locator("#star-play")).ToBeHiddenAsync();
        await Expect(dialog.Locator("#star-games")).ToBeHiddenAsync();
        await Expect(dialog.Locator(".star-panel")).ToBeVisibleAsync();
        Assert.True(await covers.Nth(2).Locator("canvas").EvaluateAsync<bool>(
            "c => [...c.getContext('2d').getImageData(0, 0, c.width, c.height).data].some(v => v > 0)"), "a cover shows its game");
        await BrowserLayout.CheckAsync(page, "three game covers");

        await page.Keyboard.PressAsync("Tab");
        await Expect(covers.Nth(1)).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Shift+Tab");
        await Expect(covers.Nth(0)).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Expect(covers.Nth(1)).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Enter");
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Prism Break" })).ToBeVisibleAsync();
        await Expect(dialog.Locator("#star-best")).ToHaveTextAsync("000120");
        await Expect(dialog.Locator("#star-level")).ToHaveTextAsync("1");
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Launch" })).ToBeVisibleAsync();
        await Expect(dialog.Locator("#star-play")).ToHaveTextAsync("Start game");
        await BrowserLayout.CheckAsync(page, "second game ready");

        // Leaving for the covers pauses the game, and the cover brings it back.
        await dialog.Locator("#star-play").ClickAsync();
        await Expect(dialog.Locator("#star-pause")).ToBeVisibleAsync();
        await dialog.Locator("#star-games").ClickAsync();
        await Expect(covers.Nth(1)).ToBeFocusedAsync();
        await covers.Nth(2).ClickAsync();
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Comet Trail" })).ToBeVisibleAsync();
        await Expect(dialog.Locator("#star-length")).ToHaveTextAsync("4");
        await Expect(dialog.Locator("[data-key=fire]")).ToBeHiddenAsync();
        await Expect(dialog.GetByRole(AriaRole.Button, new() { Name = "Turn left" })).ToBeVisibleAsync();
        await BrowserLayout.CheckAsync(page, "third game ready");
        await dialog.Locator("#star-games").ClickAsync();
        await covers.Nth(1).ClickAsync();
        await Expect(dialog.Locator("#star-play")).ToHaveTextAsync("Resume");
        await page.Keyboard.PressAsync("Escape");
        await Expect(dialog).ToBeHiddenAsync();
        await page.Locator("#arcade").ClickAsync();
        await Expect(page.GetByRole(AriaRole.Dialog, new() { Name = "Prism Break" })).ToBeVisibleAsync();
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(390)]
    public async Task TheNewGamesRunTheirOwnRules(int width)
    {
        await using var context = await browser.NewContextAsync(width);
        var page = await context.NewPageAsync();
        await page.Clock.InstallAsync();
        await page.GotoAsync("/demo#view-boards");
        await page.Locator("#arcade").ClickAsync();
        var dialog = page.Locator("#star-shift");

        // Prism Break: the ball leaves the paddle and breaks a prism of the wall.
        await dialog.Locator("[data-game=prism-break]").ClickAsync();
        await page.Clock.PauseAtAsync(DateTime.UtcNow.AddMinutes(1));
        await dialog.Locator("#star-play").ClickAsync();
        if (width == 390) await dialog.GetByRole(AriaRole.Button, new() { Name = "Launch" }).TapAsync();
        else await page.Keyboard.PressAsync("Space");
        await page.Clock.RunForAsync(1300);
        await Expect(dialog.Locator("#star-score")).Not.ToHaveTextAsync("000000");
        await Expect(dialog.Locator("#star-lives")).ToHaveTextAsync("3");
        await BrowserLayout.CheckAsync(page, "second game in play");

        // Comet Trail: left alone the comet flies into the edge of the field, and the game is over.
        await dialog.Locator("#star-games").ClickAsync();
        await dialog.Locator("[data-game=comet-trail]").ClickAsync();
        await dialog.Locator("#star-play").ClickAsync();
        await page.Clock.RunForAsync(400);
        await Expect(dialog.Locator("#star-pause")).ToBeVisibleAsync();
        await page.Clock.RunForAsync(9000);
        await Expect(dialog.Locator("#star-prompt")).ToContainTextAsync("Game over");
        await Expect(dialog.Locator("#star-play")).ToHaveTextAsync("Play again");

        // A turn changes its course: heading down it meets the lower edge instead, still playing after the first move.
        await dialog.Locator("#star-play").ClickAsync();
        if (width == 390) await dialog.GetByRole(AriaRole.Button, new() { Name = "Turn right" }).TapAsync();
        else await page.Keyboard.PressAsync("ArrowRight");
        await page.Clock.RunForAsync(700);
        var course = await page.EvaluateAsync<int[]>("""
            async () => {
              const arcade = await import('/dashboard-arcade.js')
              return arcade.peek('comet-trail')
            }
            """);
        Assert.Equal(1, course[0]);
        Assert.True(course[1] >= 4);
    }
}
