using System.Security.Cryptography;
using System.Text;
using Kugg.Infrastructure.Home;

namespace Kugg.Features.Runners;

// The key stays on the owner machine and in the server process. Each proof has
// a single purpose and a short lifetime. Session IDs alone confer no access.
internal sealed class LocalAccess
{
    internal const string Header = "X-Kugg-Local";
    private readonly Dictionary<string, long> _used = [];
    private static string KeyFile(int port) => Path.Combine(KuggHome.Directory, $"serve-{port}.key");

    /// <summary>Start a server with a new key. The key file changes only once the server has started: when the
    /// start fails, an earlier server may still run and answers to the key that is already saved.</summary>
    internal static async Task RotateAsync(int port, Func<string, Task> start)
    {
        var path = KeyFile(port);
        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var temp = path + "." + Guid.NewGuid().ToString("N");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            using (var stream = new FileStream(temp, options)) stream.Write(Encoding.ASCII.GetBytes(key));
            await start(key);
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    internal static string? Read(Uri url)
    {
        if (url.Scheme != "http" || url.Host is not ("127.0.0.1" or "localhost") || url.UserInfo.Length != 0) return null;
        var path = KeyFile(url.Port);
        if (!File.Exists(path)) return null;
        var key = File.ReadAllText(path).Trim();
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit)) throw new InvalidDataException("Invalid local server key.");
        return key;
    }

    internal static string BrowserUrl(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var url) || Read(url) is not { } key) return address;
        return url.GetLeftPart(UriPartial.Authority) + "/local-login#" + Proof(key, "browser") + "&" +
            Uri.EscapeDataString(url.PathAndQuery + url.Fragment);
    }

    internal static string Proof(string key, string use)
    {
        var nonce = $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.{Guid.NewGuid():N}";
        return nonce + "." + Convert.ToHexString(Sign(key, use, nonce));
    }

    private static byte[] Sign(string key, string use, string nonce) =>
        HMACSHA256.HashData(Convert.FromHexString(key), Encoding.UTF8.GetBytes(use + "\n" + nonce));

    internal bool Accept(string key, string use, string? proof)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (proof is not { Length: <= 120 } || proof.Split('.') is not [var at, { Length: 32 } id, { Length: 64 } signature]
            || !long.TryParse(at, out var issued) || issued < now - 60 || issued > now + 5
            || !signature.All(char.IsAsciiHexDigit) || !CryptographicOperations.FixedTimeEquals(
                Sign(key, use, at + "." + id), Convert.FromHexString(signature))) return false;
        lock (_used)
        {
            while (_used.Count > 0 && _used.First().Value < now) _used.Remove(_used.First().Key);
            return _used.TryAdd(id, now + 66);
        }
    }
}
