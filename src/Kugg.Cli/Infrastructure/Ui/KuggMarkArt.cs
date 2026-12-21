using System.Text;
using Spectre.Console;

namespace Kugg.Cli.Infrastructure.Ui;

/// <summary>
/// Pixel-art Kugg factory mark (half-block glyphs, 14 columns × 8 terminal rows = 14×16 virtual pixels)
/// faithful to <c>docs/brand/kugg-logo.svg</c>: sawtooth factory roof rising to a chimney on the
/// right, with a 4-pointed AI sparkle star hovering above the chimney.
///
/// Rendered procedurally from pixel grids so the startup animation can smoothly grow the factory
/// silhouette, rise glowing chimney smoke/sparks, bloom the 4-pointed AI star, and pulse it.
/// </summary>
internal static class KuggMarkArt
{
    public const int Width = 14;
    public const int Rows = 8; // 16 pixel rows packed as 8 half-block terminal rows

    // 14x16 pixel grid for the sawtooth factory silhouette + chimney.
    // '#' = neon band pixel (horizontal purple -> violet -> sky -> cyan gradient),
    // '.' = dark interior window/hollow, ' ' = transparent.
    private static readonly string[] FactoryPixels =
    [
        "              ", // 0
        "              ", // 1
        "              ", // 2
        "              ", // 3
        "              ", // 4
        "              ", // 5
        "         ###  ", // 6  chimney top
        "         ###  ", // 7  chimney shaft
        "  ##  ## ###  ", // 8  sawtooth peaks + chimney
        " ############ ", // 9  roof ridge
        "##..##..##..##", // 10 factory bays (hollow like kugg-logo.svg)
        "##..........##", // 11
        "##..........##", // 12
        "##############", // 13 solid base
        " ############ ", // 14 rounded bottom
        "              ", // 15
    ];

    // Animation frames for the chimney smoke -> spark -> full 4-pointed AI star (pixel rows 0..5).
    // 's' = soft violet smoke/halo, 'S' = bright star core, 'W' = white-hot twinkle core.
    private static readonly string[][] SmokeToStarFrames =
    [
        [ // 0: nothing above chimney yet
            "              ",
            "              ",
            "              ",
            "              ",
            "              ",
            "              ",
        ],
        [ // 1: wisp rising right out of chimney
            "              ",
            "              ",
            "              ",
            "              ",
            "          s   ",
            "         sS   ",
        ],
        [ // 2: smoke/spark climbing higher
            "              ",
            "              ",
            "          s   ",
            "         sS   ",
            "          s   ",
            "              ",
        ],
        [ // 3: spark gathering into star center
            "              ",
            "          s   ",
            "         sSs  ",
            "          s   ",
            "              ",
            "              ",
        ],
        [ // 4: full 4-pointed AI star (resting state)
            "          s   ",
            "          S   ",
            "       sSSWSSs",
            "          S   ",
            "          s   ",
            "              ",
        ],
        [ // 5: star twinkle peak (brighter halo)
            "          S   ",
            "         sWs  ",
            "      sSSWWWSS",
            "         sWs  ",
            "          S   ",
            "              ",
        ],
    ];

    public const int RestingStarFrame = 4;
    public const int TwinkleStarFrame = 5;

    private static readonly Color StarHalo = new(0xa9, 0x8b, 0xff);
    private static readonly Color StarCore = new(0xe4, 0xd4, 0xff);
    private static readonly Color StarPeak = new(0xff, 0xff, 0xff);
    private static readonly Color Interior = new(0x15, 0x12, 0x40);

    /// <summary>Render the 8 terminal rows of the factory mark at a given build height (0..16 pixel rows visible from bottom)
    /// and smoke/star animation frame (0..5).</summary>
    public static string[] Render(int visibleFactoryPixels = 16, int starFrame = RestingStarFrame)
    {
        var star = SmokeToStarFrames[Math.Clamp(starFrame, 0, SmokeToStarFrames.Length - 1)];
        var minVisibleY = 16 - Math.Clamp(visibleFactoryPixels, 0, 16);
        var output = new string[Rows];

        for (var row = 0; row < Rows; row++)
        {
            var topY = row * 2;
            var botY = topY + 1;
            var sb = new StringBuilder(Width * 20);
            for (var col = 0; col < Width; col++)
            {
                var top = PixelColor(col, topY, minVisibleY, star);
                var bot = PixelColor(col, botY, minVisibleY, star);
                sb.Append(HalfBlock(top, bot));
            }
            output[row] = sb.ToString();
        }
        return output;
    }

    private static Color? PixelColor(int col, int row, int minVisibleY, string[] star)
    {
        if (row < star.Length)
        {
            var starCell = star[row][col];
            if (starCell == 's') return StarHalo;
            if (starCell == 'S') return StarCore;
            if (starCell == 'W') return StarPeak;
        }
        if (row < minVisibleY) return null;
        var factoryCell = FactoryPixels[row][col];
        return factoryCell switch
        {
            '#' => BandColor(col / (double)(Width - 1)),
            '.' => Interior,
            _ => null,
        };
    }

    /// <summary>Horizontal neon gradient from kugg-logo.svg (#d27cf6 -> #8f6dff -> #46b9ff -> #2af0f0).</summary>
    internal static Color BandColor(double progress)
    {
        progress = Math.Clamp(progress, 0, 1);
        if (progress < 0.42) return Lerp(KuggTheme.BrandPurple, KuggTheme.BrandViolet, progress / 0.42);
        if (progress < 0.78) return Lerp(KuggTheme.BrandViolet, KuggTheme.BrandSky, (progress - 0.42) / 0.36);
        return Lerp(KuggTheme.BrandSky, KuggTheme.BrandCyan, (progress - 0.78) / 0.22);
    }

    internal static Color Lerp(Color from, Color to, double progress)
    {
        var clamped = Math.Clamp(progress, 0, 1);
        byte Mix(byte start, byte end) => (byte)Math.Round(start + (end - start) * clamped);
        return new Color(Mix(from.R, to.R), Mix(from.G, to.G), Mix(from.B, to.B));
    }

    internal static string Hex(Color color) => $"#{color.R:x2}{color.G:x2}{color.B:x2}";

    private static string HalfBlock(Color? top, Color? bottom) => (top, bottom) switch
    {
        (null, null) => " ",
        ({ } topColor, null) => $"[{Hex(topColor)}]▀[/]",
        (null, { } bottomColor) => $"[{Hex(bottomColor)}]▄[/]",
        ({ } topColor, { } bottomColor) when topColor == bottomColor => $"[{Hex(topColor)}]█[/]",
        ({ } topColor, { } bottomColor) => $"[{Hex(topColor)} on {Hex(bottomColor)}]▀[/]",
    };
}
