using System.Net;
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
        var dialog = page.GetByRole(AriaRole.Dialog, new() { Name = "Star Shift" });
        await Expect(dialog.Locator("#star-jobs button")).ToHaveCountAsync(24);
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
        await Expect(page.Locator("#star-shift canvas")).ToBeFocusedAsync();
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
        await page.Locator("#star-play").TapAsync();
        await Expect(page.Locator("#star-pause")).ToBeVisibleAsync();
        await Expect(page.Locator("#star-sound")).ToBeDisabledAsync();
        await page.Locator("#star-pause").TapAsync();
        await Expect(page.Locator("#star-play")).ToHaveTextAsync("Resume");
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
}
