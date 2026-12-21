using System.Security.Cryptography;
using System.Text;
using Kugg.Features.Actions;

namespace Kugg.Features.CardExecution;

// Sizes in UTF-16 code units. Template components precede card placeholder expansion.
// Fingerprint the actual skill source, so changing a checkout later cannot change a past measurement.
public sealed record IncludedSkill(string Id, string Version, int Chars);
// References actually offered to this member. Never include report text or absolute paths.
public sealed record PromptReference(int Visit, string Member, string? Result = null);
public sealed record PromptHandoff(bool Repository, bool Summary, int OwnerNotes, List<PromptReference> References);
public sealed record PromptUsage(int Chars, int Bytes, int Instructions, int Memory, int CardType, int Brief,
    IncludedSkill[] Included, PromptHandoff? Handoff = null)
{
    internal sealed class Builder
    {
        private readonly List<IncludedSkill> _included = [];

        internal void Include(string id, string source, string body) =>
            _included.Add(new(id, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)))[..16], body.Length));

        internal PromptUsage Measure(string prompt, int instructions, int memory, int cardType, int brief) =>
            new(prompt.Length, Encoding.UTF8.GetByteCount(prompt), instructions - _included.Sum(s => s.Chars),
                memory, cardType, brief, [.. _included]);
    }
}
