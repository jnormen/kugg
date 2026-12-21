using Kugg.Dashboard.Features.Skills;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.Actions;
using Kugg.Features.Skills;

namespace Kugg.UnitTests.Features.Skills;

public sealed class SkillQualityTests
{
    [Fact]
    public void ReferencesUseTheDisplayedCopyAndTheVisibleDependencyCatalog()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            void Write(string id, string content)
            {
                var dir = Directory.CreateDirectory(Path.Combine(root.FullName, id));
                File.WriteAllText(Path.Combine(dir.FullName, "SKILL.md"), content);
            }
            Write("blue/tea", "Tea.");
            Write("red/tea", "Other tea.");
            Write("cup", "---\r\nname: Cup\r\nskills: [tea, blue/tea, coffee]\r\n---\r\n\r\n[Read](notes.md) and [docs](https://example.com/)");
            var entries = SkillCatalog.ReadRoot(root.FullName, "workspace").ToDictionary(s => s.Id);
            var cup = entries["cup"];
            entries["cup"] = cup with { Scope = "board", Files = ["SKILL.md", "notes.md"] };
            var quality = SkillQuality.Check(cup, entries);
            Assert.Equal(3, quality.Errors.Count);
            Assert.Contains(quality.Errors, e => e.Contains("line 6") && e.Contains("notes.md"));
            Assert.Contains(quality.Errors, e => e.Contains("‘tea’"));
            Assert.Contains(quality.Errors, e => e.Contains("coffee"));
            Assert.Single(quality.Suggestions);
            Assert.Equal((cup.Profile.Body.Length + 3) / 4, quality.EstimatedTokens);
            Assert.DoesNotContain(SkillQuality.Check(entries["cup"], entries).Errors, e => e.Contains("notes.md"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task RunnerScansBindReportsToTheExactFolderAndRejectUnsafeInput()
    {
        var root = Directory.CreateTempSubdirectory();
        var copy = Directory.CreateTempSubdirectory();
        var token = TestContext.Current.CancellationToken;
        try
        {
            var main = Path.Combine(root.FullName, "SKILL.md");
            File.WriteAllText(main, "Bird");
            Directory.CreateDirectory(Path.Combine(root.FullName, "notes"));
            File.WriteAllText(Path.Combine(root.FullName, "notes", "guide.md"), "Bill");
            var fingerprint = SkillScanner.Snapshot(root.FullName, null, SkillScanner.Revision, token);
            Task<string> Report(string hash) => Task.FromResult(System.Text.Json.JsonSerializer.Serialize(
                new ScanReport("complete", hash, DateTimeOffset.UtcNow, 0, []), BoardJson.Options));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                SkillScanner.InspectAsync("", root.FullName, true, token, "pc", _ => Report("wrong")));
            var scan = await SkillScanner.InspectAsync("", root.FullName, true, token, "pc", bundle =>
            {
                ScanRunner.Unpack(copy.FullName, bundle);
                return Report(SkillScanner.Snapshot(copy.FullName, null, SkillScanner.Revision, token));
            });
            Assert.Equal(fingerprint, scan.Fingerprint);
            Assert.Equal("Bill", File.ReadAllText(Path.Combine(copy.FullName, "notes", "guide.md")));
            File.WriteAllText(main, "Changed");
            Assert.Equal("stale", (await SkillScanner.InspectAsync("", root.FullName, false, token, "pc")).State);
            Assert.Throws<InvalidDataException>(() => ScanRunner.Unpack(copy.FullName, """{"../escape":"","SKILL.md":""}"""));
        }
        finally { root.Delete(true); copy.Delete(true); }
    }

    [Fact]
    public void ScanIdentityIncludesCompanionBytesNamesAndScannerRevision()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            string Hash(string version) => SkillScanner.Snapshot(root.FullName, null, version, TestContext.Current.CancellationToken);
            File.WriteAllText(Path.Combine(root.FullName, "SKILL.md"), "Check this file.");
            var file = Path.Combine(root.FullName, "notes.txt");
            var initial = Hash("1");
            File.WriteAllText(file, "first");
            var before = Hash("1");
            Assert.NotEqual(initial, before);
            Assert.NotEqual(before, Hash("2"));
            File.WriteAllText(file, "other");
            var changed = Hash("1");
            Assert.NotEqual(before, changed);
            File.Move(file, file + ".md");
            Assert.NotEqual(changed, Hash("1"));
            if (!OperatingSystem.IsWindows())
            {
                Directory.CreateSymbolicLink(Path.Combine(root.FullName, "loop"), root.FullName);
                Assert.Throws<InvalidDataException>(() => Hash("1"));
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void OnlyCompletedStaticReportsFromThePinnedVersionCanShowNoFindings()
    {
        const string report = """
            {"metadata":{"skillspector_version":"2.13.0","llm_requested":false},
             "execution_successful":true,"analysis_completeness":{"is_complete":false},"issues":[]}
            """;
        Assert.Equal("partial", SkillScanner.Parse(report, "abc").State);
        Assert.Throws<InvalidDataException>(() => SkillScanner.Parse(report.Replace("2.13.0", "1.0"), "abc"));
        Assert.Throws<InvalidDataException>(() => SkillScanner.Parse(report.Replace("false", "true"), "abc"));
        Assert.Throws<InvalidDataException>(() => SkillScanner.Parse(report.Replace("true", "false"), "abc"));
    }
}
