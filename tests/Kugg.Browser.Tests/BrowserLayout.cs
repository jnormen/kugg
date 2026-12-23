namespace Kugg.Browser.Tests;

internal static class BrowserLayout
{
    private static readonly string Problems = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "layout-problems.js"));
    private const string WideFont = """
        wide => {
          document.getElementById('layout-wide-font')?.remove()
          if (wide) document.head.append(Object.assign(document.createElement('style'), {
            id: 'layout-wide-font', textContent: '* { font-family: Verdana, "DejaVu Sans", sans-serif !important }'
          }))
        }
        """;

    public static async Task CheckAsync(IPage page, string label, bool allSizes = false)
    {
        var original = page.ViewportSize!;
        var sizes = allSizes ? new[] { (1440, 900), (390, 800) } : [(original.Width, original.Height)];
        try
        {
            foreach (var wide in new[] { false, true })
            {
                await page.EvaluateAsync(WideFont, wide);
                foreach (var (width, height) in sizes)
                {
                    if (allSizes) await page.SetViewportSizeAsync(width, height);
                    try
                    {
                        await using var result = await page.WaitForFunctionAsync(
                            "() => (" + Problems + ").length === 0", options: new() { Timeout = 10_000 });
                    }
                    catch (TimeoutException ex)
                    {
                        var problems = await page.EvaluateAsync<string[]>(Problems);
                        throw new InvalidOperationException($"{label} at {width}px (wide font: {wide}): {string.Join(" | ", problems)}", ex);
                    }
                }
            }
        }
        finally
        {
            await page.EvaluateAsync(WideFont, false);
            if (allSizes) await page.SetViewportSizeAsync(original.Width, original.Height);
        }
    }

    /// <summary>Save a picture for a person to look at, when KUGG_REPO_SHOTS names a folder.</summary>
    internal static async Task ShotAsync(IPage page, string name)
    {
        if (Environment.GetEnvironmentVariable("KUGG_REPO_SHOTS") is not { Length: > 0 } folder) return;
        await page.WaitForTimeoutAsync(400);
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png"), FullPage = true });
    }
}
