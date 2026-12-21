using System.Globalization;

namespace Kugg.Domain.Cards;

internal static class TextPreview
{
    /// <summary>Limit a preview measured in UTF-16 code units without splitting a grapheme cluster.</summary>
    internal static string Prefix(string text, int limit)
    {
        if (text.Length <= limit) return text;
        var end = 0;
        while (end < limit)
        {
            var next = end + StringInfo.GetNextTextElementLength(text.AsSpan(end));
            if (next > limit) break;
            end = next;
        }
        return text[..end];
    }
}
