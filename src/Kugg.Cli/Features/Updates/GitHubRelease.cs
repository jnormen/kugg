using System.Net.Http.Json;
using System.Security.Cryptography;
using Kugg.Features.Boards.Definitions;

namespace Kugg.Cli.Features.Updates;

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

    private sealed record ReleaseAsset(string Name, string? Digest);
    private sealed record ReleaseAssets(ReleaseAsset[]? Assets);

    internal static async Task DownloadRunnerAsync(HttpClient http, string folder, Version version, CancellationToken token)
    {
        var name = $"Kugg.Runner.{version}.nupkg";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/jnormen/kugg/releases/tags/v{version}");
        request.Headers.UserAgent.ParseAdd($"Kugg/{version}");
        using var response = await http.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        var release = await response.Content.ReadFromJsonAsync<ReleaseAssets>(token);
        var digest = release?.Assets?.SingleOrDefault(asset => asset.Name == name)?.Digest;
        if (digest is not { Length: 71 } || !digest.StartsWith("sha256:", StringComparison.Ordinal))
            throw new InvalidDataException($"No SHA-256 for {name} in the GitHub release.");
        await new GitHubRelease(version, digest[7..]).DownloadPackageAsync(http, folder, name, token);
    }

    internal Task DownloadAsync(HttpClient http, string folder, CancellationToken token) =>
        DownloadPackageAsync(http, folder, $"Kugg.Cli.{Version}.nupkg", token);

    private async Task DownloadPackageAsync(HttpClient http, string folder, string name, CancellationToken token)
    {
        var url = $"{Releases}/download/v{Version}/{name}";
        var package = await http.GetByteArrayAsync(url, token);
        if (!Convert.ToHexString(SHA256.HashData(package)).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("GitHub package checksum mismatch. The installed tool was left unchanged.");

        await File.WriteAllBytesAsync(Path.Combine(folder, name), package, token);
    }
}
