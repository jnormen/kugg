using System.Reflection;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Kugg.Cli.Infrastructure.Ui;

/// <summary>
/// The Kugg startup banner: <c>KUGG</c> block wordmark in Kugg's purple-to-cyan neon gradient
/// beside the pixel-art factory mark (<see cref="KuggMarkArt"/>). On interactive ANSI consoles,
/// the factory rises up, chimney smoke climbs and blooms into the 4-pointed AI star, a diagonal
/// light glint sweeps across the wordmark, and the star twinkles twice. Degrades cleanly when
/// ANSI or Unicode is unavailable.
/// </summary>
public static class KuggBanner
{
    private static readonly string[] WordArt =
    [
        @"  ██╗  ██╗██╗   ██╗ ██████╗  ██████╗ ",
        @"  ██║ ██╔╝██║   ██║██╔════╝ ██╔════╝ ",
        @"  █████╔╝ ██║   ██║██║  ███╗██║  ███╗",
        @"  ██╔═██╗ ██║   ██║██║   ██║██║   ██║",
        @"  ██║  ██╗╚██████╔╝╚██████╔╝╚██████╔╝",
        @"  ╚═╝  ╚═╝ ╚═════╝  ╚═════╝  ╚═════╝ ",
    ];

    private static readonly Color Shadow = new(0x3a, 0x24, 0x6b);
    private static readonly Color Highlight = new(0xf4, 0xec, 0xff);
    private const string ShadowChars = "╗╔╚╝═║";
    private const string MarkGap = "   ";
    private const int Slant = 3;
    private const int GlintOff = -1000;

    public static string Version =>
        Assembly.GetExecutingAssembly().GetName().Version is { } version
            ? $"{version.Major}.{version.Minor}.{version.Build}"
            : "0.1.0";

    public static void Write(IAnsiConsole console, string? serverLabel = null)
    {
        var caps = console.Profile.Capabilities;
        if (!caps.Unicode || !caps.Ansi || !caps.Interactive)
        {
            WriteCompact(console, serverLabel);
            return;
        }

        console.WriteLine();
        var wordWidth = WordArt.Max(line => line.Length);
        console.Live(RenderFrame(new BannerFrame(GlintOff, 0, true, 2, 0)))
            .Start(ctx => AnimateBanner(ctx, wordWidth));

        WriteTagline(console, serverLabel);
    }

    /// <summary>Draw the resting Kugg banner immediately without animation (for direct one-shot commands).</summary>
    public static void WriteCompact(IAnsiConsole console, string? serverLabel = null)
    {
        console.WriteLine();
        var caps = console.Profile.Capabilities;
        if (!caps.Unicode)
        {
            console.Write(new Text("K U G G   A I   F A C T O R Y", new Style(KuggTheme.BrandViolet, decoration: Decoration.Bold)));
            WriteTagline(console, serverLabel);
            return;
        }
        console.Write(RenderFrame(new BannerFrame(GlintOff, int.MaxValue, caps.Ansi, 16, KuggMarkArt.RestingStarFrame)));
        WriteTagline(console, serverLabel);
    }

    internal readonly record struct BannerFrame(int GlintColumn, int RevealCols, bool WithMark, int FactoryPixels, int StarFrame);

    internal static IRenderable RenderFrame(BannerFrame frame)
    {
        var mark = frame.WithMark ? KuggMarkArt.Render(frame.FactoryPixels, frame.StarFrame) : [];
        var wordWidth = WordArt.Max(line => line.Length);
        var totalRows = Math.Max(WordArt.Length, mark.Length);
        var topPad = totalRows - WordArt.Length;

        var rows = new IRenderable[totalRows];
        for (var row = 0; row < totalRows; row++)
        {
            var sb = new StringBuilder();
            var wordRow = row - topPad;
            AppendWordRow(sb, wordRow, wordWidth, frame);
            if (frame.WithMark && row < mark.Length)
            {
                sb.Append(MarkGap);
                sb.Append(mark[row]);
            }
            rows[row] = new Markup(sb.ToString());
        }
        return new Rows(rows);
    }

    private static void AnimateBanner(LiveDisplayContext ctx, int wordWidth)
    {
        // Phase 1: Factory silhouette grows up + wordmark sweeps in left-to-right.
        const int buildSteps = 8;
        for (var step = 1; step <= buildSteps; step++)
        {
            var pixels = (int)Math.Round(step * 16.0 / buildSteps);
            var reveal = (int)Math.Round(step * (double)wordWidth / buildSteps);
            var smoke = step >= 6 ? step - 5 : 0;
            PushFrame(ctx, new BannerFrame(GlintOff, reveal, true, pixels, smoke), delayMs: 38);
        }

        // Phase 2: Chimney spark blooms into the 4-pointed AI star.
        for (var frame = 3; frame <= KuggMarkArt.RestingStarFrame; frame++)
            PushFrame(ctx, new BannerFrame(GlintOff, wordWidth, true, 16, frame), delayMs: 65);

        // Phase 3: Neon glint sweeps diagonally across KUGG.
        var start = -(WordArt.Length * Slant) - 4;
        for (var glint = start; glint <= wordWidth + 6; glint += 3)
            PushFrame(ctx, new BannerFrame(glint, wordWidth, true, 16, KuggMarkArt.RestingStarFrame), delayMs: 16);

        // Phase 4: AI star twinkles twice, then settles cleanly.
        for (var twinkle = 0; twinkle < 2; twinkle++)
        {
            PushFrame(ctx, new BannerFrame(GlintOff, wordWidth, true, 16, KuggMarkArt.TwinkleStarFrame), delayMs: 115);
            PushFrame(ctx, new BannerFrame(GlintOff, wordWidth, true, 16, KuggMarkArt.RestingStarFrame), delayMs: twinkle == 0 ? 140 : 0);
        }
    }

    private static void PushFrame(LiveDisplayContext ctx, BannerFrame frame, int delayMs)
    {
        ctx.UpdateTarget(RenderFrame(frame));
        ctx.Refresh();
        if (delayMs > 0) Thread.Sleep(delayMs);
    }

    private static void AppendWordRow(StringBuilder sb, int wordRow, int wordWidth, BannerFrame frame)
    {
        if (wordRow < 0 || wordRow >= WordArt.Length)
        {
            sb.Append(' ', wordWidth);
            return;
        }

        var line = WordArt[wordRow];
        var center = frame.GlintColumn - (wordRow * Slant);
        for (var col = 0; col < line.Length; col++)
        {
            var glyph = line[col];
            if (glyph == ' ' || col >= frame.RevealCols)
            {
                sb.Append(' ');
                continue;
            }
            var baseColor = ShadowChars.Contains(glyph) ? Shadow : KuggMarkArt.BandColor(col / (double)(wordWidth - 1));
            var color = KuggMarkArt.Lerp(baseColor, Highlight, GlintIntensity(col, center));
            sb.Append($"[{KuggMarkArt.Hex(color)}]{Markup.Escape(glyph.ToString())}[/]");
        }
        sb.Append(' ', wordWidth - line.Length);
    }

    private static double GlintIntensity(int column, double center)
    {
        static double Falloff(double distance, double width) => Math.Exp(-(distance * distance) / (2 * width * width));
        var core = Falloff(column - center, 1.7);
        var lead = 0.4 * Falloff(column - (center + 4), 1.3);
        var trail = 0.4 * Falloff(column - (center - 4), 1.3);
        return Math.Max(core, Math.Max(lead, trail));
    }

    private static void WriteTagline(IAnsiConsole console, string? serverLabel)
    {
        console.WriteLine();
        var server = string.IsNullOrWhiteSpace(serverLabel) ? "" : $"   [{KuggTheme.MutedHex}]server: {Markup.Escape(serverLabel)}[/]";
        console.MarkupLine($"[{KuggTheme.PurpleHex}]A I[/] [{KuggTheme.VioletHex}]F A C T O R Y[/]   [{KuggTheme.MutedHex}]v{Markup.Escape(Version)}[/]{server}");
        console.WriteLine();
    }
}
