using System.Net.Http.Json;
using System.Security.Cryptography;

namespace Kugg.Cli.Tooling;

/// <summary>Only the version and checksum come from the manifest. Pin the download to that tag
/// even if a newer release becomes latest between the check and the download.</summary>
internal sealed record GitHubRelease(Version Version, string Sha256)
{
    internal const string Releases = "https://github.com/jnormen/kugg/releases";
    internal const string Latest = Releases + "/latest/download/kugg.json";

    private sealed record Manifest(string? Version, string? Sha256);

    internal static async Task<GitHubRelease?> ReadAsync(HttpClient http, CancellationToken token)
    {
        var manifest = await http.GetFromJsonAsync<Manifest>(Latest, token);
        if (!System.Version.TryParse(manifest?.Version, out var version) ||
            version.Build < 0 || version.Revision >= 0 || version.ToString() != manifest.Version ||
            manifest.Sha256 is not { Length: 64 } digest || !digest.All(Uri.IsHexDigit))
            return null;

        return new(version, digest);
    }

    internal async Task DownloadAsync(HttpClient http, string folder, CancellationToken token)
    {
        var name = $"Kugg.Cli.{Version}.nupkg";
        var url = $"{Releases}/download/v{Version}/{name}";
        var package = await http.GetByteArrayAsync(url, token);
        if (!Convert.ToHexString(SHA256.HashData(package)).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GitHub package checksum mismatch. The installed CLI was left unchanged.");

        await File.WriteAllBytesAsync(Path.Combine(folder, name), package, token);
    }
}
