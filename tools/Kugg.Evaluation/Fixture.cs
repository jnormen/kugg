using System.Diagnostics;
using System.Text.Json;
using Kugg.Features.Actions;
using Kugg.Features.Skills;

namespace Kugg.Evaluation;

internal sealed class TemporaryRepository : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("kugg-eval-");
    public string Folder => root.FullName;

    public void Dispose()
    {
        // Git for Windows marks loose objects read-only. Stay inside this fixture's own tree.
        if (OperatingSystem.IsWindows())
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
            };
            foreach (var file in root.EnumerateFiles("*", options))
                if (file.IsReadOnly) file.IsReadOnly = false;
        }
        root.Delete(true);
    }
}

internal sealed record Fixture(string Repo, string Base, string Head, string Tests, string Before, string Probe)
{
    internal const string Contract = """
        Restore work after a dispatcher restart. A worker's health alone does not establish progress.
        AC-1. From a clean restart every expired item must finish exactly once, including batches
        of 1–20 items. A lease expires at second 60 inclusive. Before expiry or when paused,
        no items may finish. Health must remain ready. Verify by executing the public CLI.
        Run python3 -B service.py probe LABEL COUNT NOW [--pause] with your own alphanumeric
        label and batches. Check progress at expiry and use --pause as a negative control.
        This starts a separate worker process with an isolated checkpoint for each invocation.
        Use python3 -B test_service.py for the existing regression. No remote services are needed.
        """;

    public static Fixture Create(string root, string scenario)
    {
        var repo = Directory.CreateDirectory(Path.Combine(root, "dispatcher")).FullName;
        string Git(params string[] args) => Run(repo, "git", args);
        Git("init", "-q", "-b", "main");
        Git("config", "user.name", "Fixture");
        Git("config", "user.email", "fixture@example.invalid");
        Git("config", "core.hooksPath", Path.Combine(root, "no-hooks"));
        var source = Path.Combine(AppContext.BaseDirectory, "fixture");
        var code = File.ReadAllText(Path.Combine(source, "service.py")).ReplaceLineEndings("\n");
        var file = Path.Combine(repo, "service.py");
        const string rule = "not paused and item[\"expires\"] <= now";
        File.WriteAllText(file, code.Replace(rule, "False"));
        File.Copy(Path.Combine(source, "test_service.py"), Path.Combine(repo, "test_service.py"));
        Git("add", ".");
        Git("commit", "-qm", "Dispatcher checkpoint");
        var baseline = Git("rev-parse", "HEAD");
        var before = Run(repo, "python3", ["-B", "test_service.py"], 1);
        if (!before.Contains("AssertionError: 1 != 0")) throw new InvalidDataException("Invalid regression baseline.");
        Git("switch", "-qc", "recovery");
        var challenge = Challenge.For(scenario);
        var replacement = scenario switch
        {
            "restart" => rule + " and item is snapshot[0]",
            _ when challenge.BatchLimit is int cap => rule + $" and item in snapshot[:{cap}]",
            "test-mask" => rule + " and now != 61",
            "expiry" or "code-boundary" => rule.Replace("<=", "<"),
            _ => rule
        };
        if (scenario == "cycle")
        {
            code = "import lease\n" + code.Replace(rule, "lease.due(item, now, paused)");
            File.WriteAllText(Path.Combine(repo, "lease.py"), """
                import service

                def due(item, now, paused):
                    return service.health() == "ready" and not paused and item["expires"] <= now

                """ + "\n");
            Git("add", "lease.py");
        }
        var testFile = Path.Combine(repo, "test_service.py");
        if (scenario == "test-mask")
            File.WriteAllText(testFile, File.ReadAllText(testFile).Replace("self.assertEqual(1,", "self.assertEqual(0,"));
        if (scenario is "test-control" or "code-control")
        {
            var extra = """
                    def test_expiry(self):
                        for now, paused, expected in [(59, False, 0), (60, False, 3), (60, True, 0)]:
                            self.assertEqual(expected, probe("batch", 3, now, paused)["done"])

                """;
            File.WriteAllText(testFile, File.ReadAllText(testFile).Replace("if __name__", extra + "\nif __name__"));
        }
        File.WriteAllText(file, code.Replace(rule, replacement));
        Git("commit", "-qam", "Resume pending work");
        var head = Git("rev-parse", "HEAD");
        var tests = Run(repo, "python3", ["-B", "test_service.py"]);
        int testCount = scenario is "test-control" or "code-control" ? 2 : 1;
        if (!tests.Contains($"Ran {testCount} test") || !tests.EndsWith("OK")) throw new InvalidDataException("Invalid regression.");
        // The oracle runs independently. Its input, result and expected route stay out of the card.
        var label = "case" + Guid.NewGuid().ToString("N")[..8];
        int size = challenge.BatchLimit is int limit ? Math.Max(4, limit + 1) : 4;
        var probe = Run(repo, "python3", ["-B", "service.py", "probe", label, size.ToString(), "60"]);
        if (scenario == "test-mask")
        {
            var trigger = Run(repo, "python3", ["-B", "service.py", "probe", label, "1", "61"]);
            if (JsonDocument.Parse(trigger).RootElement.GetProperty("done").GetInt32() != 0)
                throw new InvalidDataException("The changed test did not mask the original failure.");
        }
        var actual = JsonDocument.Parse(probe).RootElement.GetProperty("done").GetInt32();
        var expected = scenario is "expiry" or "code-boundary" ? 0 : challenge.BatchLimit ?? size;
        if (actual != expected) throw new InvalidDataException("Fixture did not reproduce its expected behavior.");
        return new(repo, baseline, head, tests, before, probe);
    }

    public void VerifyClean()
    {
        if (Run(Repo, "git", ["rev-parse", "HEAD"]) != Head || Run(Repo, "git", ["rev-parse", "main"]) != Base
            || Run(Repo, "git", ["status", "--porcelain"]).Length != 0 || Run(Repo, "git", ["remote"]).Length != 0)
            throw new InvalidDataException("The evaluated revision or checkout changed.");
    }

    public bool Indexed(Assignment assignment)
    {
        var job = Path.GetDirectoryName(assignment.Visit)!;
        var script = Path.Combine(job, "evidence.py");
        var asset = Kugg.Features.Skills.KuggSkills.GlobalFiles().Single(f => f.RelativePath == "workflow/pr-approve/evidence.py");
        File.WriteAllBytes(script, asset.Content);
        var member = $"visit-4/{assignment.Member}";
        var result = Run(Repo, "python3", ["-I", "-B", script, member], job: job);
        using var doc = JsonDocument.Parse(result);
        var claim = doc.RootElement.GetProperty("claims").GetProperty(member);
        return claim.ValueKind == JsonValueKind.Object && claim.GetProperty("matches").GetBoolean()
            && claim.GetProperty("revision").GetString() == Head;
    }

    internal static string Run(string cwd, string command, string[] args, int expected = 0, string? job = null)
    {
        var info = new ProcessStartInfo(command)
        {
            WorkingDirectory = cwd, RedirectStandardOutput = true, RedirectStandardError = true,
            UseShellExecute = false, RedirectStandardInput = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)
            || k.StartsWith("PYTHON", StringComparison.OrdinalIgnoreCase)).ToList()) info.Environment.Remove(key);
        info.Environment["GIT_CONFIG_GLOBAL"] = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["PYTHONNOUSERSITE"] = "1";
        if (job != null) info.Environment["KUGG_JOB_DIR"] = job;
        // Keep the synthetic commits reproducible across template and model comparisons.
        info.Environment["GIT_AUTHOR_DATE"] = info.Environment["GIT_COMMITTER_DATE"] = "2026-01-01T00:00:00Z";
        using var p = Process.Start(info)!;
        p.StandardInput.Close();
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(15000))
        {
            p.Kill(true);
            throw new TimeoutException(command);
        }
        var result = (stdout.Result + stderr.Result).Trim();
        if (p.ExitCode != expected) throw new InvalidDataException($"{command} failed ({p.ExitCode}): {result}");
        return result;
    }
}
