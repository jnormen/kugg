using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Playwright;
using Kugg.Domain.Cards;
using static Microsoft.Playwright.Assertions;

namespace Kugg.Browser.Tests;

/// <summary>Exercises the packaged dashboard while its CLI test owns the board and any running agents.</summary>
internal sealed partial class LiveChecks(IPage page, HttpClient http)
{
    internal static async Task RunAsync(IPage page, string url, string mode, string? cardId, string home)
    {
        using var http = new HttpClient { BaseAddress = new Uri(url) };
        var live = new LiveChecks(page, http);
        // Skill edits, simulated cards and owner replies belong only to this fixture's factory.
        var instance = await http.GetFromJsonAsync<JsonElement>("/api/instance");
        var reportedHome = instance.GetProperty("homeDirectory").GetString();
        Assert.True(Directory.Exists(home) && Directory.Exists(reportedHome));
        // A temporary directory can have a short and long name on Windows.
        var marker = Path.GetRandomFileName();
        await File.WriteAllTextAsync(Path.Combine(home, marker), "");
        try { Assert.True(File.Exists(Path.Combine(reportedHome!, marker)), "Unexpected dashboard factory directory"); }
        finally { File.Delete(Path.Combine(home, marker)); }

        switch (mode)
        {
            case "--workspace-overview":
                await live.CheckWorkspaceSettingsAsync();
                await live.CheckJobsAndInsightsAsync();
                break;
            case "--rework": await live.RequestChangesAsync(cardId!); break;
            case "--handbook": await live.CheckHandbookAsync(); break;
            case "--board-editor": await live.CheckBoardEditorAsync(); break;
            case "--signals": await live.CheckSignalsAsync(); break;
            case "--interrupted": await live.ResumeWithInstructionsAsync(cardId!); break;
            case "--transfer-map": await live.CheckHandoffAsync(cardId!); break;
            default: throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown live dashboard scenario");
        }
    }

    private ILocator Find(string selector) => page.Locator(selector);
    private Task Click(string selector) => Find(selector).First.ClickAsync();
    private Task Go(string path) => page.GotoAsync(new Uri(http.BaseAddress!, path).AbsoluteUri);
    private Task Layout(string label) => BrowserLayout.CheckAsync(page, label, allSizes: true);

    // Poll in the page for composite DOM states. Named timeouts identify the missing behavior.
    private async Task Wait(string expression, string label, object? arg = null)
    {
        try
        {
            var handle = await page.WaitForFunctionAsync(
                "arg => { try { return (" + expression + ") } catch (error) { if (error instanceof TypeError) return false; throw error } }",
                arg, new() { Timeout = 30_000 });
            await handle.DisposeAsync();
        }
        catch (TimeoutException error) { throw new TimeoutException(label + ": " + expression, error); }
    }

    private async Task<HttpStatusCode> Post(string path, object payload, string? origin = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        await request.Content.LoadIntoBufferAsync();
        request.Headers.Add("Origin", origin ?? http.BaseAddress!.GetLeftPart(UriPartial.Authority));
        request.Headers.Add("X-Kugg-Dashboard", "workspace");
        using var response = await http.SendAsync(request);
        return response.StatusCode;
    }

    // Make the initial board response arrive between pointer down and pointer up.
    internal static async Task ClickDuringBoardLoadAsync(IPage page, ILocator button, Func<Task> navigate, ILocator loaded)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await page.RouteAsync("**/api/boards*", async route =>
        {
            await release.Task;
            await route.ContinueAsync();
        });
        try
        {
            await navigate();
            await button.HoverAsync();
            await page.Mouse.DownAsync();
        }
        finally { release.TrySetResult(); }
        await Expect(loaded).ToBeVisibleAsync();
        await page.Mouse.UpAsync();
    }

    internal static async Task ConfirmDialogAsync(IPage page)
    {
        var confirm = page.Locator("dialog[open] [value=yes]");
        await Expect(confirm).ToBeVisibleAsync();
        await confirm.ClickAsync();
        await Expect(confirm).ToHaveCountAsync(0);
    }

    // A refused action keeps its dialog open and says why.
    internal static async Task RefusedDialogAsync(IPage page, string reason)
    {
        var dialog = page.Locator("dialog.confirm[open]");
        await dialog.Locator("[value=yes]").ClickAsync();
        await Expect(dialog.Locator("[role=alert]")).ToContainTextAsync(reason);
        await dialog.Locator("[value=no]").ClickAsync();
        await Expect(dialog).ToHaveCountAsync(0);
    }

    private async Task CheckWorkspaceSettingsAsync()
    {
        await Go("/#view-boards");
        await Click(".card .open-btn");
        await Wait("['details','conversation'].includes(open?.tab) && !document.querySelector('#drawer [data-tab=signals], #drawer .signal-stage')",
            "The paused card opens with details or conversation");
        await Click("#drawer [data-close]");

        await Go("/#view-skills");
        await Find("[data-skill-new]").ClickAsync();
        var dialog = Find(".lib-editor");
        await dialog.Locator("input[name=name]").FillAsync("browser-check");
        await dialog.Locator("textarea[name=body]").FillAsync("First version");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save skill" }).ClickAsync();
        var row = Find("[data-skill-scope=workspace][data-skill-id=browser-check][aria-current=true]");
        await Expect(Find(".lib-content .md")).ToHaveTextAsync("First version");
        await Find("[data-edit]").ClickAsync();
        await dialog.Locator("textarea[name=body]").FillAsync("Second version");
        await dialog.GetByRole(AriaRole.Button, new() { Name = "Save skill" }).ClickAsync();
        await Expect(Find(".lib-content .md")).ToHaveTextAsync("Second version");
        var wsId = await row.GetAttributeAsync("data-skill-ws");
        Task<HttpStatusCode> Save(string id, string? original, string? origin = null) =>
            Post("/api/skills/save", new { scope = "workspace", workspace = wsId, id, content = "Stale draft", original }, origin);
        Assert.Equal(HttpStatusCode.Conflict, await Save("browser-check", "First version"));
        Assert.Equal(HttpStatusCode.Conflict, await Save("browser-check", null));
        Assert.Equal(HttpStatusCode.BadRequest, await Save("../board", null));
        Assert.Equal(HttpStatusCode.Forbidden, await Save("browser-check", "Second version", "https://elsewhere.invalid"));
        await Layout("skills");

        await Go("/#view-memory");
        await Expect(Find("[data-create]")).ToHaveTextAsync("New decision", new() { Timeout = 30_000 });
        await Layout("memory");
        await Go("/#view-editor");
        await Wait("document.querySelectorAll('#be-canvas .be-step').length >= 7", "Template steps are loaded");
        await Click("[data-add-step]");
        await Expect(Find("#be-check")).ToContainTextAsync("has no work", new() { Timeout = 30_000 });
        await Expect(Find("[data-be=publish]")).ToBeDisabledAsync();
        await Expect(Find("[data-be=discard]")).ToBeVisibleAsync();
        var id = await Find("[data-open-board][aria-current=true]").GetAttributeAsync("data-open-board");
        Assert.Equal(HttpStatusCode.Forbidden, await Post("/api/board-editor/save", new { id, @base = "x", model = (object?)null }, "https://elsewhere.invalid"));
        await Click("[data-be=discard]");
        await ConfirmDialogAsync(page);
        await Expect(Find("[data-be=discard]")).ToBeHiddenAsync();
        await Expect(Find("#be-check")).ToHaveTextAsync("");
    }

    private async Task RequestChangesAsync(string cardId)
    {
        await Go("/#view-boards");
        var replyButton = Find($".card[data-job='{cardId}'] [data-reply]");
        await replyButton.ClickAsync();
        await Expect(Find("#d-doc [data-reply-slot] #reply-form")).ToBeVisibleAsync();
        await Expect(Find("#d-doc .cv-card.open > .md")).ToContainTextAsync("specification", new() { IgnoreCase = true });
        await Click(".d-tab[data-tab=details]");
        await Expect(Find(".card-fields")).ToContainTextAsync("Write a greeting.");
        await Expect(Find(".card-fields .cv-card .pill").First).ToHaveTextAsync("Unverified");
        await Click(".d-tab[data-tab=conversation]");
        await Expect(Find("#d-doc [data-reply-slot] #reply-form")).ToBeVisibleAsync();
        await Find("#reply-text").FillAsync("Please clarify.");
        await SubmitAnswerAsync("rework");
        await Expect(Find("#d-doc #reply-form")).ToHaveCountAsync(0);
        await Wait("[...document.querySelectorAll('#d-doc .cv-reply')].some(r => /requested changes/.test(r.querySelector('.cv-who').textContent) && r.textContent.includes('Please clarify.'))",
            "The answer appears under its question");
    }

    private async Task ResumeWithInstructionsAsync(string cardId)
    {
        await Go("/#view-boards");
        var reply = Find($".card[data-job='{cardId}'] [data-reply]");
        await Expect(reply).ToContainTextAsync("Resume");
        await reply.ClickAsync();
        await Expect(Find("#reply-form [value=resume]")).ToBeVisibleAsync();
        await Expect(Find("#reply-form [value=rework]")).ToHaveCountAsync(0);
        await Click("#reply-form [value=instructions]");
        await Expect(Find("#reply-error")).ToContainTextAsync("instructions first");
        await Expect(Find("#d-doc #reply-form")).ToBeVisibleAsync();
        await Find("#reply-text").FillAsync("Use the revised scope");
        await SubmitAnswerAsync("instructions");
        await Expect(Find("#d-doc #reply-form")).ToHaveCountAsync(0);
    }

    private async Task SubmitAnswerAsync(string action)
    {
        var endpoint = new Uri(http.BaseAddress!, "/api/workspace/answer").AbsoluteUri;
        var response = await page.RunAndWaitForResponseAsync(
            () => Click($"#reply-form [value={action}]"),
            reply => reply.Request.Method == "POST" && reply.Url == endpoint);
        Assert.Equal((int)HttpStatusCode.Accepted, response.Status);
    }
}

