using System.Security.Cryptography;
using System.Text.Json;
using Kugg.Domain.Cards;
using Kugg.Features.Repositories;

namespace Kugg.Features.Runners;

/// <summary>A personal key for a single server. Only a fingerprint and authenticated ciphertext travel.</summary>
internal sealed class RecoveryKey
{
    private readonly byte[] _bytes;
    private RecoveryKey(byte[] bytes) => _bytes = bytes;
    public string Id => Convert.ToHexStringLower(SHA256.HashData(_bytes));
    public string Export() => Convert.ToBase64String(_bytes);
    public static RecoveryKey Generate() => new(RandomNumberGenerator.GetBytes(32));

    public static RecoveryKey Parse(string text)
    {
        var key = Convert.FromBase64String(text.Trim());
        if (key.Length != 32) throw new FormatException("Invalid recovery key.");
        return new(key);
    }

    public static string Origin(string server)
    {
        var uri = new Uri(server);
        if (!uri.IsLoopback && uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Recovery requires HTTPS or a local server.");
        return new UriBuilder(uri) { Host = uri.Host is "127.0.0.1" or "[::1]" ? "localhost" : uri.Host }
            .Uri.AbsoluteUri.TrimEnd('/');
    }

    internal static string FilePath(string server, string? profile = null) =>
        Path.Combine(profile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".kugg", "recovery",
            RunnerLimits.RoutingId(Origin(server)) + ".key");

    public void Save(string server, string? profile = null)
    {
        var path = FilePath(server, profile);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var file = new FileStream(path, options);
        file.Write(_bytes);
    }

    public static RecoveryKey? Load(string server, string? profile = null)
    {
        try
        {
            var path = FilePath(server, profile);
            if (!File.Exists(path) || new FileInfo(path) is not { Length: 32, LinkTarget: null }) return null;
            var bytes = File.ReadAllBytes(path);
            return bytes.Length == 32 ? new(bytes) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return null; }
    }

    // Bind each packet to the exact card, immutable board version and Git base. The
    // receiving lease may differ, but a different card cannot replay this patch.
    private static byte[] Context(string server, StepAssignment step, string start, string source, int visit) =>
        JsonSerializer.SerializeToUtf8Bytes(new object?[] { "kugg-recovery-v1", Origin(server), step.WorkspaceId,
            step.HomeBoard, step.Board, step.Version, step.Card, step.State!.Created.UtcTicks, step.Step, visit,
            step.Repository, step.State.Branch, step.State.StartedBy, start, source });

    public RecoveryPacket Seal(string server, StepAssignment step, string start, string source, byte[] patch)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var tag = new byte[16];
        var ciphertext = new byte[patch.Length];
        using var aes = new AesGcm(_bytes, tag.Length);
        aes.Encrypt(nonce, patch, ciphertext, tag, Context(server, step, start, source, step.Visit));
        return new(start, source, step.Visit, nonce, tag, ciphertext);
    }

    public byte[] Open(string server, StepAssignment step, string start, RecoveryPacket packet)
    {
        packet.Validate();
        if (packet.BaseHead != start) throw new InvalidDataException("Recovery needs the exact original Git commit. The base has moved.");
        var patch = new byte[packet.Ciphertext.Length];
        using var aes = new AesGcm(_bytes, 16);
        aes.Decrypt(packet.Nonce, packet.Ciphertext, packet.Tag, patch,
            Context(server, step, start, packet.Source, packet.Visit));
        return patch;
    }
}

internal sealed record RecoveryPacket(string BaseHead, string Source, int Visit, byte[] Nonce, byte[] Tag, byte[] Ciphertext)
{
    internal const int Limit = 4 * 1024 * 1024;
    internal void Validate()
    {
        if (BaseHead is not { Length: 40 or 64 } || !BaseHead.All(char.IsAsciiHexDigit) ||
            Source is not { Length: 64 } || !Source.All(char.IsAsciiHexDigit) ||
            Nonce is not { Length: 12 } || Tag is not { Length: 16 } || Ciphertext is not { Length: <= Limit })
            throw new InvalidDataException("Invalid recovery packet.");
    }
}
