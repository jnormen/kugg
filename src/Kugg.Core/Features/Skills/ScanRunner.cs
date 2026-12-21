using System.Text.Json;
using Kugg.Features.Agents;
using Kugg.Features.Boards.Definitions;
using Kugg.Features.CardExecution;
using Kugg.Infrastructure.Storage;

namespace Kugg.Features.Skills;

// Only data crosses the lease. The runner owns the executable, flags and disposable input directory.
internal sealed class ScanRunner(string cli, string outcome) : IAgentRunner
{
    public string Tool => cli;

    internal static void Unpack(string root, string input)
    {
        var files = JsonSerializer.Deserialize<Dictionary<string, byte[]>>(input);
        if (files is not { Count: <= 1000 } || !files.ContainsKey("SKILL.md"))
            throw new InvalidDataException("Invalid skill bundle.");
        foreach (var (name, bytes) in files)
        {
            if (bytes == null || name.Contains('\\') || name.Contains(':') ||
                name.Split('/').Any(s => s is "" or "." or "..") ||
                ConfinedFile.ResolveTarget(root, name) is not { } target)
                throw new InvalidDataException("Invalid skill file.");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var file = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            file.Write(bytes);
        }
    }

    public async Task<int> RunAsync(AgentRunOptions options, StepRun run, Action<StepRun> flush, CancellationToken token)
    {
        if (options.UsesRepository || options.ReportFile == null || SkillScanner.Command(false) is not { } command)
            throw new InvalidOperationException("Static scanning is unavailable on this runner.");
        var job = Directory.GetParent(options.WorkingDirectory)!.FullName;
        var path = ConfinedFile.Resolve(job, "feature.md") ?? throw new InvalidDataException("Missing skill bundle.");
        var temp = Directory.CreateTempSubdirectory("kugg-input-");
        try
        {
            Unpack(temp.FullName, await File.ReadAllTextAsync(path, token));
            var report = await SkillScanner.InspectAsync(command, temp.FullName, true, token, transient: true);
            await File.WriteAllTextAsync(options.ReportFile, JsonSerializer.Serialize(report, BoardJson.Options), token);
            await File.WriteAllTextAsync(options.ReportFile + StepDelivery.OutcomeExtension, outcome, token);
            return 0;
        }
        finally { temp.Delete(true); }
    }
}
