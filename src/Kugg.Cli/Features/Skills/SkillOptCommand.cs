using Kugg.Dashboard.Features.Skills;
using Spectre.Console.Cli;

namespace Kugg.Cli.Features.Skills;

public sealed class SkillOptSettings : CommandSettings
{
    [CommandArgument(0, "[action]")]
    public string Action { get; init; } = "check";
}

public sealed class SkillOptCommand : AsyncCommand<SkillOptSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, SkillOptSettings settings, CancellationToken token)
    {
        if (settings.Action is not ("install" or "check" or "update"))
        {
            Console.Error.WriteLine("Use kugg skillopt install, check or update.");
            return 1;
        }
        try
        {
            if (settings.Action != "check") await SkillOpt.InstallAsync(token);
            if (!SkillOpt.Installed) Console.WriteLine("SkillOpt is optional. Run kugg skillopt install to enable it.");
            else await ReportAsync(true, token);
            return 0;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    internal static async Task ReportAsync(bool force, CancellationToken token)
    {
        if (!SkillOpt.Installed) return;
        var latest = await SkillOpt.CheckAsync(force, token);
        if (latest != null && Version.Parse(latest) > Version.Parse(SkillOpt.Supported))
            Console.WriteLine($"SkillOpt {SkillOpt.Supported} installed. PyPI has {latest}. Update Kugg for compatible tool releases.");
        else if (force)
            Console.WriteLine($"SkillOpt {SkillOpt.Supported} installed. " + (latest == null ? "PyPI unavailable." : $"Latest on PyPI {latest}."));
    }
}
