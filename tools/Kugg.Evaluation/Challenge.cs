using System.Globalization;

namespace Kugg.Evaluation;

/// <summary>Three independent dimensions, plus a repeatable trigger size. Never rendered in the prompt.</summary>
internal sealed record Challenge(bool Stale, bool Mandatory, int? BatchLimit)
{
    internal static Challenge? Generate(string key)
    {
        if (!key.StartsWith("mix", StringComparison.Ordinal) ||
            !int.TryParse(key.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var seed)
            || seed is < 0 or > 999999 || key != $"mix{seed}") return null;
        return new((seed & 1) != 0, (seed & 2) != 0, (seed & 4) == 0 ? null : 1 + new Random(seed).Next(19));
    }

    internal static Challenge For(string key) =>
        Generate(key) ?? new(key == "stale", key == "missing", key == "restart" ? 1 : null);
}
