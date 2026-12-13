using System.Text.Json;

namespace Kugg.Browser.Tests;

internal sealed partial class ParityChecks(IPage page)
{
    internal static async Task RunAsync(IPage page, string url)
    {
        var checks = new ParityChecks(page);
        await page.SetViewportSizeAsync(1440, 1000);
        string[] areas = ["packaged", "fixture", "jobs", "reports", "insights", "board"];
        var selected = Environment.GetEnvironmentVariable("PARITY_ONLY")?.Split(',', StringSplitOptions.TrimEntries) ?? areas;
        Assert.All(selected, area => Assert.Contains(area, areas));
        var motion = Environment.GetEnvironmentVariable("PARITY_MOTION");
        Assert.True(motion is null or "reduce" or "no-preference", $"Unknown PARITY_MOTION '{motion}'");
        if (selected.Contains("packaged"))
        {
            await page.GotoAsync(url.TrimEnd('/') + "/demo#view-boards");
            await checks.CheckConversationAsync();
        }
        foreach (var reduced in new[] { false, true })
        {
            if (motion != null && (motion == "reduce") != reduced) continue;
            await page.EmulateMediaAsync(new() { ReducedMotion = reduced ? ReducedMotion.Reduce : ReducedMotion.NoPreference });
            if (selected.Contains("fixture")) await new ParityFixture(page, reduced).RunAsync(url);
            if (!selected.Any(area => area is "jobs" or "reports" or "insights" or "board")) continue;
            // The Jobs checks deliberately stall a runner. A hash-only navigation would
            // reuse that mutated demo when running just Jobs with both motion preferences.
            await page.GotoAsync("about:blank");
            await page.GotoAsync(url.TrimEnd('/') + "/demo#view-jobs");
            await WaitAsync(page, "typeof firstPoll === 'object' && document.querySelectorAll('.job-row').length > 1", "demo jobs list");
            await page.EvaluateAsync("firstPoll.then(() => clearTimeout(pollTimer))");
            var running = await checks.PrepareJobsAsync();
            if (selected.Contains("jobs"))
            {
                await checks.CheckJobsAsync(running, reduced);
                await checks.CheckSignalsAsync(reduced);
            }
            if (selected.Contains("reports")) await checks.CheckReportsAsync();
            if (selected.Contains("insights")) await checks.CheckInsightsAsync();
            if (selected.Contains("board")) await checks.CheckBoardAsync(reduced);
        }
    }

    internal static async Task WaitAsync(IPage page, string expression, string label)
    {
        await using var result = await WaitHandleAsync(page, expression, label);
    }

    private static async Task<IJSHandle> WaitHandleAsync(IPage page, string expression, string label)
    {
        try
        {
            // A view in the middle of a redraw may still lack the element being measured.
            return await page.WaitForFunctionAsync("() => {try {return (" + expression + ")} catch {return false}}",
                options: new() { Timeout = 30_000, PollingInterval = 75 });
        }
        catch (TimeoutException error)
        {
            throw new TimeoutException($"Timed out waiting for {label}.", error);
        }
    }

    private Task WaitAsync(string expression, string label) => WaitAsync(page, expression, label);

    private async Task<JsonElement> ReadWhenAsync(string expression, string label)
    {
        await using var result = await WaitHandleAsync(page, expression, label);
        // Preserve the browser's property names and omit Playwright's reference-tracking metadata.
        return JsonSerializer.Deserialize<JsonElement>(await result.EvaluateAsync<string>("value => JSON.stringify(value)"));
    }

    private Task LayoutAsync(string label) => BrowserLayout.CheckAsync(page, label, allSizes: true);

    private static string Text(JsonElement data, string key) => data.GetProperty(key).GetString()!;
    private static bool Flag(JsonElement data, string key) => data.GetProperty(key).GetBoolean();
    private static double Number(JsonElement data, string key) => data.GetProperty(key).GetDouble();
    private static string[] Strings(JsonElement data) => data.EnumerateArray().Select(v => v.GetString()!).ToArray();
}

