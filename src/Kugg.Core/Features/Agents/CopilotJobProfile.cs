using System.Text;
using System.Text.Json;
using Kugg.Infrastructure.Processes;

namespace Kugg.Features.Agents;

/// <summary>Copilot stores skill exclusions in its profile. Keep them private to one process tree.</summary>
internal sealed class CopilotJobProfile : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("kugg-copilot-");

    public void Dispose() => _root.Delete(recursive: true);

    public static async Task<CopilotJobProfile> CreateAsync(ProcessRunner runner, string workingDirectory,
        Dictionary<string, string> environment, CancellationToken token)
    {
        var profile = new CopilotJobProfile();
        try
        {
            var home = profile._root.CreateSubdirectory("home").FullName;
            var source = environment.GetValueOrDefault("COPILOT_HOME") ?? Environment.GetEnvironmentVariable("COPILOT_HOME");
            if (string.IsNullOrWhiteSpace(source))
                source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".copilot");
            // config.json holds signed-in account state. Never share settings, installed
            // plugins, skill folders or a writable link to the user's profile.
            CopyAccountState(source, home);
            environment["COPILOT_HOME"] = home;
            environment["COPILOT_AUTO_UPDATE"] = "false";
            environment["COPILOT_SKILLS_DIRS"] = "";
            environment["COPILOT_PLUGIN_DIR_ONLY"] = "true";
            environment["COPILOT_ALLOW_ALL"] = "false";
            var settings = Path.Combine(home, "settings.json");
            var ignored = IgnoredLocations(workingDirectory).ToArray();
            void Save(string[] names) => File.WriteAllText(settings, JsonSerializer.Serialize(new
            {
                ignoredSkillsLocations = ignored, disabledSkills = names
            }));

            async Task<string[]> EnabledAsync()
            {
                var result = await runner.CaptureAsync("copilot", "skill list --json", workingDirectory, token,
                    environment, maxCharsPerStream: 1024 * 1024, outputEncoding: Encoding.UTF8, unset: AgentCli.PrivateVariables());
                if (!result.Succeeded) throw Unavailable();
                return Enabled(result.Output);
            }

            Save([]);
            // Built-in names vary across releases. '*' is a literal skill name.
            var enabled = await EnabledAsync();
            if (enabled.Length > 0)
            {
                Save(enabled);
                if ((await EnabledAsync()).Length != 0) throw Unavailable();
            }
            return profile;
        }
        catch
        {
            profile.Dispose();
            throw;
        }
    }

    private static void CopyAccountState(string source, string home)
    {
        var state = Path.Combine(source, "config.json");
        if (!File.Exists(state)) return;
        using var document = JsonDocument.Parse(File.ReadAllText(state), new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true
        });
        // Copilot has used both snake_case and camelCase for profile fields.
        var account = document.RootElement.EnumerateObject()
            .Where(p => p.Name is "loggedInUsers" or "lastLoggedInUser" or "copilotTokens"
                or "logged_in_users" or "last_logged_in_user" or "copilot_tokens")
            .ToDictionary(p => p.Name, p => p.Value);
        if (account.Count > 0) File.WriteAllText(Path.Combine(home, "config.json"), JsonSerializer.Serialize(account));
    }

    private static IEnumerable<string> IgnoredLocations(string workingDirectory)
    {
        for (var dir = new DirectoryInfo(workingDirectory); dir != null; dir = dir.Parent)
            foreach (var category in new[] { ".github", ".agents", ".claude", ".copilot" })
                yield return Path.Combine(dir.FullName, category, "skills");
    }

    internal static string[] Enabled(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) throw Unavailable();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var skill in document.RootElement.EnumerateArray())
            {
                if (skill.ValueKind != JsonValueKind.Object || !skill.TryGetProperty("enabled", out var enabled)
                    || enabled.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                    || !skill.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(name.GetString())) throw Unavailable();
                if (enabled.GetBoolean()) names.Add(name.GetString()!);
            }
            return [.. names];
        }
        catch (JsonException) { throw Unavailable(); }
    }

    private static InvalidOperationException Unavailable() =>
        new("Cannot verify Copilot skill isolation. Check that the CLI supports 'copilot skill list --json' and disabledSkills.");
}
