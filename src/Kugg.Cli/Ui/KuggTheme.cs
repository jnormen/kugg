using Kugg.Engine;
using Spectre.Console;

namespace Kugg.Cli.Ui;

/// <summary>Kugg's brand palette (from kugg-logo.svg: neon purple → violet → sky blue → cyan) and consistent console helpers.</summary>
public static class KuggTheme
{
    public const string PurpleHex = "#d27cf6";
    public const string VioletHex = "#8f6dff";
    public const string SkyHex = "#46b9ff";
    public const string CyanHex = "#2af0f0";
    public const string StarHex = "#e4d4ff";
    public const string MutedHex = "grey62";
    public const string GoodHex = "#4ade80";
    public const string WarnHex = "#fbbf24";
    public const string BadHex = "#f87171";

    private const int SecondsPerMinute = 60;
    private const int MinutesPerHour = 60;
    private const long Million = 1_000_000;
    private const long Thousand = 1_000;
    private const decimal SmallCostThreshold = 0.01m;

    public static readonly Color BrandPurple = new(0xd2, 0x7c, 0xf6);
    public static readonly Color BrandViolet = new(0x8f, 0x6d, 0xff);
    public static readonly Color BrandSky = new(0x46, 0xb9, 0xff);
    public static readonly Color BrandCyan = new(0x2a, 0xf0, 0xf0);

    public static bool InShell { get; internal set; }
    public static bool RestartRequired { get; internal set; }

    public static string Arrow(IAnsiConsole console) => console.Profile.Capabilities.Unicode ? "❯" : ">";

    public static void Info(IAnsiConsole console, string markup) =>
        console.MarkupLine($"[{SkyHex}]ℹ[/] {markup}");

    public static void Success(IAnsiConsole console, string markup) =>
        console.MarkupLine($"[{GoodHex}]✓[/] {markup}");

    public static void Warn(IAnsiConsole console, string markup) =>
        console.MarkupLine($"[{WarnHex}]![/] {markup}");

    public static void Error(IAnsiConsole console, string markup) =>
        console.MarkupLine($"[{BadHex}]✗[/] {markup}");

    public static void DrainInput()
    {
        if (Console.IsInputRedirected) return;
        try
        {
            while (Console.KeyAvailable) Console.ReadKey(intercept: true);
        }
        catch (InvalidOperationException)
        {
            // Console input stream is unavailable in non-interactive hosts.
        }
    }

    /// <summary>Pick the badge color for a card's current state without assuming custom board stage names.</summary>
    public static string StageColor(Card job)
    {
        if (string.Equals(job.Stage, Stage.Rejected, StringComparison.OrdinalIgnoreCase)
            || string.Equals(job.Stage, StepStatus.Stopped, StringComparison.OrdinalIgnoreCase))
            return MutedHex;
        if (string.Equals(job.Stage, Stage.Failed, StringComparison.OrdinalIgnoreCase))
            return BadHex;
        if (string.Equals(job.Stage, Stage.NeedsHuman, StringComparison.OrdinalIgnoreCase))
            return WarnHex;
        if (job.Ended is not null || string.Equals(job.Stage, Stage.Merged, StringComparison.OrdinalIgnoreCase))
            return GoodHex;
        return SkyHex;
    }

    public static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed.TotalSeconds < SecondsPerMinute) return $"{Math.Max(0, (int)elapsed.TotalSeconds)}s";
        if (elapsed.TotalMinutes < MinutesPerHour) return $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds:D2}s";
        return $"{(int)elapsed.TotalHours}h {elapsed.Minutes:D2}m";
    }

    public static string FormatTokens(long tokens) => tokens switch
    {
        >= Million => $"{tokens / (double)Million:0.0}M",
        >= Thousand => $"{tokens / (double)Thousand:0.1}k",
        _ => tokens.ToString(),
    };

    public static string FormatCost(decimal costUsd)
    {
        if (costUsd <= 0) return "";
        if (costUsd < SmallCostThreshold) return $"${costUsd:0.000}";
        return $"${costUsd:0.00}";
    }
}
