using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using Kugg.Infrastructure.Processes;

namespace Kugg.Cli.Features.Updates;

public enum KuggFeedFailure
{
    None,
    NotConfigured,
    SignInRequired,
    Unreachable,
    NotPublished,
}

public sealed record KuggLatestVersion(Version? Version, KuggFeedFailure Failure)
{
    public bool Ok => Version is not null;

    public static KuggLatestVersion Found(Version version) => new(version, KuggFeedFailure.None);
    public static KuggLatestVersion Failed(KuggFeedFailure failure) => new(null, failure);
}

/// <summary>
/// Checks GitHub Releases or a configured package source for the latest published <c>Kugg.Cli</c> version and performs
/// safe self-updates (including Windows locked-shim replacement).
/// </summary>
public sealed partial class KuggUpdater
{
    public const string PackageId = "Kugg.Cli";
    public const string CommandName = "kugg";
    private const int LookupTimeoutSeconds = 8;
    private const int LockTimeoutMinutes = 2;
    private const int LockRetryDelayMs = 250;

    private readonly ProcessRunner _runner;
    private readonly string _feed;
    private GitHubRelease? _release;
    private Uri? _packageBase;
    private readonly Func<HttpClient> _httpFactory;

    public KuggUpdater(
        ProcessRunner? runner = null,
        string? feed = null,
        Version? currentVersion = null,
        Func<HttpClient>? httpFactory = null)
    {
        _runner = runner ?? new ProcessRunner();
        var source = (feed ?? Environment.GetEnvironmentVariable("KUGG_NUGET_FEED") ?? "github").Trim();
        // Only a command-line override can resolve a relative path against the current checkout.
        _feed = source.ToLowerInvariant() switch
        {
            "github" or "https://jnormen.github.io/kugg/index.json" => GitHubRelease.Latest,
            "off" => "",
            _ when feed != null && Directory.Exists(source) => Path.GetFullPath(source),
            _ => source,
        };
        CurrentVersion = Normalize(currentVersion ?? Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));
        _httpFactory = httpFactory ?? (() => new HttpClient { Timeout = TimeSpan.FromMinutes(2) });
    }

    public Version CurrentVersion { get; }
    public string FeedUrl => _feed;

    public async Task<KuggLatestVersion> GetLatestStableAsync(CancellationToken cancellationToken)
    {
        if (_feed.Length == 0) return KuggLatestVersion.Failed(KuggFeedFailure.NotConfigured);
        try
        {
            if (Path.IsPathFullyQualified(_feed) && Directory.Exists(_feed))
            {
                var files = Directory.EnumerateFiles(_feed, $"{PackageId}.*.nupkg", new EnumerationOptions
                {
                    MatchCasing = MatchCasing.CaseInsensitive,
                });
                return Latest([.. files.Select(f => Path.GetFileNameWithoutExtension(f)[(PackageId.Length + 1)..])]);
            }

            using var http = _httpFactory();
            using var lookup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lookup.CancelAfter(TimeSpan.FromSeconds(LookupTimeoutSeconds));
            if (_feed == GitHubRelease.Latest)
            {
                _release = await GitHubRelease.ReadAsync(http, lookup.Token);
                return _release is null ? KuggLatestVersion.Failed(KuggFeedFailure.NotPublished)
                    : KuggLatestVersion.Found(_release.Version);
            }

            var service = new Uri(_feed, UriKind.Absolute);
            if (service.Scheme != Uri.UriSchemeHttps)
                return KuggLatestVersion.Failed(KuggFeedFailure.Unreachable);
            var index = await http.GetFromJsonAsync<ServiceIndex>(service, lookup.Token);
            var address = index?.Resources?.FirstOrDefault(r => r.Type == "PackageBaseAddress/3.0.0")?.Address;
            if (!Uri.TryCreate(address, UriKind.Absolute, out var packages) || packages.Scheme != Uri.UriSchemeHttps)
                return KuggLatestVersion.Failed(KuggFeedFailure.Unreachable);
            _packageBase = packages;
            var url = $"{packages.AbsoluteUri.TrimEnd('/')}/{PackageId.ToLowerInvariant()}/index.json";
            var versions = await http.GetFromJsonAsync<FlatContainerIndex>(url, lookup.Token);
            return Latest(versions?.Versions);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return KuggLatestVersion.Failed(KuggFeedFailure.SignInRequired);
        }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return KuggLatestVersion.Failed(KuggFeedFailure.NotPublished);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException
            or IOException or UnauthorizedAccessException or UriFormatException)
        {
            return KuggLatestVersion.Failed(KuggFeedFailure.Unreachable);
        }
    }

    private static KuggLatestVersion Latest(string[]? versions) =>
        ParseLatestStable(versions) is { } latest
            ? KuggLatestVersion.Found(latest)
            : KuggLatestVersion.Failed(KuggFeedFailure.NotPublished);

    public static string SkipReason(KuggFeedFailure failure) => failure switch
    {
        KuggFeedFailure.NotConfigured => "updates disabled, use --source github to check GitHub Releases",
        KuggFeedFailure.SignInRequired => "the feed requires authentication. Use dotnet tool update with your NuGet credentials",
        KuggFeedFailure.NotPublished => "no valid Kugg.Cli release was found",
        _ => "the update source was unreachable",
    };

    public async Task<ProcessResult> UpdateAsync(Version version, CancellationToken cancellationToken)
    {
        var toolsRoot = KuggLockedToolReplacer.GlobalToolsRoot;
        DirectoryInfo? download = null;
        try
        {
            Directory.CreateDirectory(toolsRoot);
            using var lease = await AcquireUpdateLockAsync(toolsRoot, cancellationToken);

            var installed = await FindInstalledVersionAsync(cancellationToken);
            var executable = OperatingSystem.IsWindows() ? $"{CommandName}.exe" : CommandName;
            var shim = Path.Combine(toolsRoot, executable);

            if (Version.TryParse(installed, out var current) && current >= version)
            {
                if (File.Exists(shim) && (await VerifyVersionAsync(shim, current, cancellationToken)).Succeeded)
                    return new ProcessResult(0, $"Already installed v{current}.", "");
                version = current;
            }

            download = Directory.CreateTempSubdirectory("kugg-release-");
            var sources = await PrepareSourceAsync(download.FullName, PackageId, version,
                Environment.GetEnvironmentVariable("KUGG_CLI_SHA256"), cancellationToken);
            var cache = PrivateCache(download.FullName);
            var package = $"{PackageId} --version {version}";
            if (!OperatingSystem.IsWindows() || installed is null)
            {
                var update = await _runner.CaptureAsync("dotnet", $"tool update -g {package}{sources}", cancellationToken: cancellationToken, environment: cache);
                return update.Succeeded ? await VerifyVersionAsync(shim, version, cancellationToken) : update;
            }

            return await ReplaceLockedWindowsToolAsync(toolsRoot, installed, version, package, sources, executable, shim, cache, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or HttpRequestException or OperationCanceledException
            or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new ProcessResult(1, "", ex.Message);
        }
        finally
        {
            try { download?.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static Version? ParseLatestStable(string[]? versions) =>
        versions?
            .Where(v => !v.Contains('-', StringComparison.Ordinal))
            .Select(v => Version.TryParse(v, out var parsed) ? Normalize(parsed) : null)
            .Where(v => v is not null)
            .Select(v => v!)
            .DefaultIfEmpty()
            .Max();

    private async Task<string?> FindInstalledVersionAsync(CancellationToken ct, string packageId = PackageId)
    {
        var list = await _runner.CaptureAsync("dotnet", "tool list -g", cancellationToken: ct);
        if (!list.Succeeded) return null;
        var row = list.Output.Split('\n')
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .FirstOrDefault(fields => fields.Length >= 2 && fields[0].Equals(packageId, StringComparison.OrdinalIgnoreCase));
        return row?[1].Trim();
    }

    private async Task<ProcessResult> ReplaceLockedWindowsToolAsync(
        string toolsRoot,
        string installed,
        Version version,
        string package,
        string sources,
        string executable,
        string shim,
        IReadOnlyDictionary<string, string> cache,
        CancellationToken ct)
    {
        var staging = Directory.CreateTempSubdirectory("kugg-update-");
        try
        {
            var staged = await _runner.CaptureAsync("dotnet", $"tool install --tool-path \"{staging.FullName}\" {package}{sources}", cancellationToken: ct, environment: cache);
            if (!staged.Succeeded) return staged;

            var nupkg = staging.EnumerateFiles($"kugg.cli.{version}.nupkg", SearchOption.AllDirectories).Single();
            var localConfig = Path.Combine(staging.FullName, "local.config");
            File.WriteAllText(localConfig, ConfigForSource(nupkg.DirectoryName!));

            var stagedCheck = await VerifyVersionAsync(Path.Combine(staging.FullName, executable), version, ct);
            if (!stagedCheck.Succeeded) return stagedCheck;

            ct.ThrowIfCancellationRequested();
            KuggLockedToolReplacer.CleanUp(toolsRoot);
            return await KuggLockedToolReplacer.ActivateAsync(toolsRoot, installed, async () =>
            {
                var install = await _runner.CaptureAsync("dotnet", $"tool install -g {package} --configfile \"{localConfig}\"", cancellationToken: ct, environment: cache);
                if (!install.Succeeded) return install;

                var check = await VerifyVersionAsync(shim, version, ct);
                if (!check.Succeeded) await _runner.CaptureAsync("dotnet", $"tool uninstall -g {PackageId}", cancellationToken: ct);
                return check;
            });
        }
        finally
        {
            try { staging.Delete(recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private async Task<ProcessResult> VerifyVersionAsync(string shim, Version version, CancellationToken ct)
    {
        try
        {
            var result = await _runner.CaptureAsync(shim, "--version", cancellationToken: ct);
            return result.Succeeded && result.Output.Trim() == version.ToString()
                ? result
                : new ProcessResult(1, result.Combined, $"The kugg command at {shim} did not report v{version}.");
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            return new ProcessResult(1, "", ex.Message);
        }
    }

    private static Dictionary<string, string> PrivateCache(string folder) =>
        new() { ["NUGET_PACKAGES"] = Path.Combine(folder, "cache") };

    // A pin comes from the operator, independently of the release or NuGet feed.
    // Only the verified copy is visible to the installer, even for an offline feed.
    internal async Task<string> PrepareSourceAsync(string folder, string id, Version version, string? pin, CancellationToken token)
    {
        if (pin != null && (pin.Length != 64 || !pin.All(Uri.IsHexDigit)))
            throw new InvalidDataException($"Invalid SHA-256 pin for {id}. Expected 64 hexadecimal digits.");
        var source = _feed;
        var name = $"{id}.{version}.nupkg";
        var file = Path.Combine(folder, name);
        if (_feed == GitHubRelease.Latest)
        {
            using var http = _httpFactory();
            if (id == "Kugg.Runner")
                await GitHubRelease.DownloadRunnerAsync(http, folder, version, token);
            else if (_release is { } release && release.Version == version)
                await release.DownloadAsync(http, folder, token);
            else
                throw new InvalidDataException("Check the GitHub release version before installing it.");
            source = folder;
        }
        else if (pin != null)
        {
            if (Path.IsPathFullyQualified(_feed) && Directory.Exists(_feed))
                File.Copy(Directory.EnumerateFiles(_feed, name, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).Single(), file);
            else if (_packageBase is { } packages)
            {
                using var http = _httpFactory();
                var url = $"{packages.AbsoluteUri.TrimEnd('/')}/{id.ToLowerInvariant()}/{version}/{name.ToLowerInvariant()}";
                await using var target = File.Create(file);
                await using var payload = await http.GetStreamAsync(url, token);
                await payload.CopyToAsync(target, token);
            }
            else throw new InvalidDataException($"No package source for {name}.");
            source = folder;
        }
        if (pin != null)
        {
            await using var package = File.OpenRead(file);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(package, token));
            if (!hash.Equals(pin, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"SHA-256 pin mismatch for {name}. Installation blocked.");
        }
        var path = Path.Combine(folder, "source.config");
        File.WriteAllText(path, ConfigForSource(source));
        return $" --configfile \"{path}\"";
    }

    private static string ConfigForSource(string source) => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <configuration>
          <packageSources>
            <clear />
            <add key="kugg" value="{SecurityElement.Escape(source)}" />
          </packageSources>
        </configuration>
        """;

    private static async Task<FileStream> AcquireUpdateLockAsync(string toolsRoot, CancellationToken ct)
    {
        var path = Path.Combine(toolsRoot, ".kugg-cli-update.lock");
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (elapsed.Elapsed < TimeSpan.FromMinutes(LockTimeoutMinutes))
            {
                await Task.Delay(LockRetryDelayMs, ct);
            }
        }
    }

    private sealed record ServiceIndex(FeedResource[]? Resources);
    private sealed record FeedResource(
        [property: JsonPropertyName("@type")] string Type,
        [property: JsonPropertyName("@id")] string Address);

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(0, version.Build));

    private sealed record FlatContainerIndex(string[]? Versions);
}
